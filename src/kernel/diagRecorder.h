#ifndef KERNEL_DIAGRECORDER_H_
#define KERNEL_DIAGRECORDER_H_

#include <dirent.h>
#include <fcntl.h>
#include <signal.h>
#include <sys/syscall.h>
#include <ucontext.h>
#include <unistd.h>

#include <algorithm>
#include <atomic>
#include <cstdint>
#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <ctime>
#include <deque>
#include <map>
#include <mutex>
#include <unordered_map>
#include <set>
#include <unordered_set>
#include <cctype>
#include <string>
#include <sys/stat.h>
#include <thread>
#include <vector>

#include "kernel/longWait.h"

namespace Libs::LibKernel::Diag {

// KYTY_DIAG=1: a flight recorder for hangs, hitches, popping and flicker. Once a second it logs one "diag" line from
// what the process and the kernel report (nothing in the game is touched):
//   sub/flip     DCB submissions and video-out flips per second (a game that stops drawing keeps flipping)
//   gap_max      the longest gap between two DCB submissions that second, in ms
//   cpu          the process's CPU use in percent of one core; top = its three busiest threads
//   avail, swap  MemAvailable and swap in use, MiB
//   psi_mem/io   the kernel's pressure-stall figures (share of time threads waited for memory / disk, last 10 s):
//                "some" (any thread) / "full" (all of them)
//   majflt, read page faults that went to disk and bytes read from disk, per second
//   gtt, vram, gpu   amdgpu's GTT / VRAM use in MiB and GPU busy in percent (when the driver reports them)
// A DCB-submission stall of KYTY_DIAG_STALL_S seconds (default 6) logs a full report ("diag STALL"): every thread with its
// state, CPU use and current syscall, the waits still blocked with the signals their objects received since they began
// (LongWait), the busiest wait sites, memory and pressure figures. It logs again every 30 s and says when it ends.
// Creating the file $HOME/kyty-mark (touch it) logs the same report on demand, to line a symptom up with the timeline.
// Also in the "diag" line: ft = frame time of the flips that second (avg/p99/max ms; a flip is a presented frame), dr = draws
// translated per flip, rd = guest file reads that second (count/longest ms), sclk/temp/pwr = GPU clock, temperature and power
// where amdgpu reports them, cpu_mhz = lowest-highest CPU core clock, fgpause = frame generation paused for memory.
// "diag HITCH" lines name each frame that took over 2.5x the typical frame time (and over 60 ms) with the draws it had; "diag SLOWREAD"
// names a guest file read over 50 ms; "diag PERF DROP" is a full report when the flip rate stays under 60% of its recent median for
// 3 s. "diag EXIT" sums the run up when the process ends normally. The draw census lists the shaders that come and go between flips.
// KYTY_DIAG turns on the LongWait lists too (long waits from 2 s unless KYTY_LONG_WAITS says otherwise).
inline bool Enabled() {
	static const bool on = [] {
		const char* v = std::getenv("KYTY_DIAG");
		return v != nullptr && v[0] != '\0' && std::strcmp(v, "0") != 0;
	}();
	return on;
}

// KYTY_COUNT_HLE=all with KYTY_DIAG: the HLE calls of each second, most frequent first ("diag hle"), to see what a spinning thread
// is calling. The counter is set where the HLE tables live (agc.cpp). An empty list while a thread burns CPU means it runs
// guest code only.
inline void (*&HleDump())(std::FILE*) {
	static void (*fn)(std::FILE*) = nullptr;
	return fn;
}

// Set by the native shadow: copies guest memory through the GPU backing's alias (readable whatever the guest's own
// protection; the plain CPU view of memory Kyty keeps protected is not). Returns the bytes copied, 0 when unavailable.
inline uint64_t (*&ReadProbe())(uint64_t, void*, uint64_t) {
	static uint64_t (*fn)(uint64_t, void*, uint64_t) = nullptr;
	return fn;
}

// Set by the native shadow like ReadProbe: writes guest memory through the GPU backing's alias without waiting for its lock.
// Returns the bytes written, 0 when unavailable. Used by the live texture pin only.
inline uint64_t (*&WriteProbe())(uint64_t, const void*, uint64_t) {
	static uint64_t (*fn)(uint64_t, const void*, uint64_t) = nullptr;
	return fn;
}

// What the first 256 bytes at `addr` hold: zero dwords << 24 | source << 23 | 23-bit hash. Source 1 = read through the GPU
// backing's alias, 0 = read from the CPU view (`cpu`, which gets (address, destination, dwords) and returns the dwords copied).
// The alias covers views of the backing, the CPU view covers external (userptr) ranges and anything else the CPU can read;
// when neither can read all 64 dwords the result is 255 << 24 (unreadable).
template <typename CpuRead>
inline uint32_t Fingerprint(uint64_t addr, CpuRead&& cpu) {
	uint32_t d[64] = {};
	uint32_t src   = 1;
	const auto probe = ReadProbe();
	if (probe == nullptr || probe(addr, d, sizeof(d)) != sizeof(d)) {
		src = 0;
		if (cpu(addr, d, 64) != 64) {
			return 255u << 24u;
		}
	}
	uint32_t zeros = 0, h = 2166136261u;
	for (const uint32_t w: d) {
		zeros += w == 0 ? 1u : 0u;
		h = (h ^ w) * 16777619u;
	}
	return (zeros << 24u) | (src << 23u) | (h & 0x7fffffu);
}

// Set by the native shadow: true when an address is mapped into the GPU VM. An address that is not reads zeros (the PRT net).
inline bool (*&MappedProbe())(uint64_t) {
	static bool (*fn)(uint64_t) = nullptr;
	return fn;
}

// Set by the upscaler: true while frame generation is paused for memory (the finished-frame tracker then stands still).
inline bool (*&PausedProbe())() {
	static bool (*fn)() = nullptr;
	return fn;
}

namespace Detail {

inline double Now() {
	struct timespec ts {};
	clock_gettime(CLOCK_MONOTONIC, &ts);
	return static_cast<double>(ts.tv_sec) + static_cast<double>(ts.tv_nsec) * 1e-9;
}

struct Counters {
	std::atomic<uint64_t> submits {0};
	std::atomic<uint64_t> flips {0};
	std::atomic<double>   last_submit {0.0};
	std::atomic<uint64_t> gap_max_us {0};
	std::atomic<uint64_t> boundary {0}; // newest frame the GPU finished (native upscaler tracker), 0 when not tracked
};
inline Counters& Count() {
	static Counters c;
	return c;
}

inline bool ReadFile(const std::string& path, std::string& out) {
	FILE* f = std::fopen(path.c_str(), "r");
	if (f == nullptr) {
		return false;
	}
	out.clear();
	char buf[4096];
	size_t n;
	while ((n = std::fread(buf, 1, sizeof(buf), f)) > 0) {
		out.append(buf, n);
	}
	std::fclose(f);
	return true;
}

inline bool ReadInt(const std::string& path, long long& v) {
	std::string s;
	if (!ReadFile(path, s)) {
		return false;
	}
	v = std::atoll(s.c_str());
	return true;
}

// "key: value kB" lines of /proc/meminfo and /proc/self/status, in kB (-1 when absent).
inline long long KbOf(const std::string& text, const char* key) {
	const std::string k = std::string(key) + ":";
	size_t            at = 0;
	while ((at = text.find(k, at)) != std::string::npos) {
		if (at == 0 || text[at - 1] == '\n') {
			return std::atoll(text.c_str() + at + k.size());
		}
		at += k.size();
	}
	return -1;
}

// avg10 of the "some" and "full" lines of /proc/pressure/<name> (-1 when the kernel has no pressure files).
inline void Psi(const char* name, double& some, double& full) {
	some = full = -1.0;
	std::string s;
	if (!ReadFile(std::string("/proc/pressure/") + name, s)) {
		return;
	}
	size_t pos = 0;
	while (pos < s.size()) {
		const size_t end  = s.find('\n', pos);
		const std::string line = s.substr(pos, end == std::string::npos ? std::string::npos : end - pos);
		double       a10  = -1.0;
		if (const size_t at = line.find("avg10="); at != std::string::npos) {
			a10 = std::atof(line.c_str() + at + 6);
		}
		if (line.compare(0, 4, "some") == 0) {
			some = a10;
		} else if (line.compare(0, 4, "full") == 0) {
			full = a10;
		}
		if (end == std::string::npos) {
			break;
		}
		pos = end + 1;
	}
}

struct Thread {
	int         tid = 0;
	std::string name;
	char        state = '?';
	uint64_t    ticks = 0;
	long long   syscall = -2; // -1: running in user space, -2: not readable
};

inline bool ReadThread(int tid, Thread& t) {
	char path[96];
	std::string s;
	std::snprintf(path, sizeof(path), "/proc/self/task/%d/stat", tid);
	if (!ReadFile(path, s)) {
		return false;
	}
	// pid (comm) state ... utime stime: the comm may hold spaces and parentheses, so it ends at the last ")".
	const size_t close = s.rfind(')');
	const size_t open  = s.find('(');
	if (close == std::string::npos || open == std::string::npos || close + 2 >= s.size()) {
		return false;
	}
	t.tid   = tid;
	t.name  = s.substr(open + 1, close - open - 1);
	t.state = s[close + 2];
	// After the state: ppid pgrp session tty tpgid flags minflt cminflt majflt cmajflt utime stime
	unsigned long long utime = 0, stime = 0;
	int                skip  = 0;
	const char*        p     = s.c_str() + close + 4;
	for (; skip < 10 && *p != '\0'; p++) {
		if (*p == ' ') {
			skip++;
		}
	}
	std::sscanf(p, "%llu %llu", &utime, &stime);
	t.ticks = utime + stime;
	std::snprintf(path, sizeof(path), "/proc/self/task/%d/syscall", tid);
	if (ReadFile(path, s)) {
		t.syscall = std::strncmp(s.c_str(), "running", 7) == 0 ? -1 : std::atoll(s.c_str());
	}
	return true;
}

inline std::vector<Thread> Threads() {
	std::vector<Thread> out;
	if (DIR* d = opendir("/proc/self/task")) {
		while (const dirent* e = readdir(d)) {
			if (e->d_name[0] < '0' || e->d_name[0] > '9') {
				continue;
			}
			Thread t;
			if (ReadThread(std::atoi(e->d_name), t)) {
				std::string comm;
				char        path[320];
				std::snprintf(path, sizeof(path), "/proc/self/task/%s/comm", e->d_name);
				if (ReadFile(path, comm)) {
					while (!comm.empty() && (comm.back() == '\n' || comm.back() == '\r')) {
						comm.pop_back();
					}
					t.name = comm; // full 15 characters, the stat field is the same but this one is not truncated by the parser
				}
				out.push_back(t);
			}
		}
		closedir(d);
	}
	return out;
}

// amdgpu's own counters, from the first DRM card that reports them.
struct Gpu {
	long long gtt_mib  = -1;
	long long vram_mib = -1;
	long long busy     = -1;
	long long sclk_mhz = -1;
	long long temp_c   = -1;
	long long power_w  = -1;
};
inline Gpu ReadGpu() {
	static int card = -2;
	Gpu        g;
	long long  v = 0;
	if (card == -2) {
		card = -1;
		for (int i = 0; i < 8 && card < 0; i++) {
			char path[96];
			std::snprintf(path, sizeof(path), "/sys/class/drm/card%d/device/mem_info_gtt_used", i);
			if (ReadInt(path, v)) {
				card = i;
			}
		}
	}
	if (card < 0) {
		return g;
	}
	char path[96];
	std::snprintf(path, sizeof(path), "/sys/class/drm/card%d/device/mem_info_gtt_used", card);
	if (ReadInt(path, v)) {
		g.gtt_mib = v >> 20;
	}
	std::snprintf(path, sizeof(path), "/sys/class/drm/card%d/device/mem_info_vram_used", card);
	if (ReadInt(path, v)) {
		g.vram_mib = v >> 20;
	}
	std::snprintf(path, sizeof(path), "/sys/class/drm/card%d/device/gpu_busy_percent", card);
	if (ReadInt(path, v)) {
		g.busy = v;
	}
	static std::string hw = [] {
		char dir[96];
		std::snprintf(dir, sizeof(dir), "/sys/class/drm/card%d/device/hwmon", card);
		std::string found;
		if (DIR* d = opendir(dir)) {
			while (const dirent* e = readdir(d)) {
				if (std::strncmp(e->d_name, "hwmon", 5) == 0) {
					found = std::string(dir) + "/" + e->d_name + "/";
					break;
				}
			}
			closedir(d);
		}
		return found;
	}();
	if (!hw.empty()) {
		if (ReadInt(hw + "freq1_input", v)) {
			g.sclk_mhz = v / 1000000;
		}
		if (ReadInt(hw + "temp1_input", v)) {
			g.temp_c = v / 1000;
		}
		if (ReadInt(hw + "power1_average", v) || ReadInt(hw + "power1_input", v)) {
			g.power_w = v / 1000000;
		}
	}
	if (g.sclk_mhz < 0) {
		std::snprintf(path, sizeof(path), "/sys/class/drm/card%d/device/pp_dpm_sclk", card);
		std::string text;
		if (ReadFile(path, text)) {
			size_t at = 0;
			while (at < text.size()) {
				size_t end = text.find('\n', at);
				if (end == std::string::npos) {
					end = text.size();
				}
				const std::string line = text.substr(at, end - at);
				long long         mhz  = 0;
				if (line.find('*') != std::string::npos && std::sscanf(line.c_str(), "%*d: %lldM", &mhz) == 1) {
					g.sclk_mhz = mhz;
				}
				at = end + 1;
			}
		}
	}
	return g;
}

struct Sample {
	double   t = 0;
	uint64_t submits = 0, boundary = 0, flips = 0, ticks = 0, majflt = 0, read_bytes = 0;
	std::map<int, uint64_t> thread_ticks;
};

inline void ReadProcess(uint64_t& ticks, uint64_t& majflt, uint64_t& read_bytes) {
	std::string s;
	if (ReadFile("/proc/self/stat", s)) {
		const size_t close = s.rfind(')');
		if (close != std::string::npos) {
			// after ")": state ppid pgrp session tty tpgid flags minflt cminflt majflt cmajflt utime stime
			unsigned long long mj = 0, ut = 0, st = 0;
			int                skip = 0;
			const char*        p    = s.c_str() + close + 4;
			for (; skip < 8 && *p != '\0'; p++) {
				if (*p == ' ') {
					skip++;
				}
			}
			std::sscanf(p, "%llu %*u %llu %llu", &mj, &ut, &st);
			majflt = mj;
			ticks  = ut + st;
		}
	}
	if (ReadFile("/proc/self/io", s)) {
		if (const size_t at = s.find("read_bytes:"); at != std::string::npos) {
			read_bytes = std::strtoull(s.c_str() + at + 11, nullptr, 10);
		}
	}
}

inline std::string HomeFile(const char* name) {
	const char* home = std::getenv("HOME");
	return std::string(home != nullptr ? home : ".") + "/" + name;
}

inline long long MarkTime() {
	struct stat st {};
	return ::stat(HomeFile("kyty-mark").c_str(), &st) == 0 ? static_cast<long long>(st.st_mtim.tv_sec) * 1000000000ll + st.st_mtim.tv_nsec : 0;
}

// Pixel shaders to leave out of the draw, read from $HOME/kyty-skip-ps while the game runs (addresses as 0x..., separated by
// whitespace or commas, # starts a comment). The recorder re-reads the file when it changes and logs every change and, once a
// second, how many draws the list removed, so a test shows whether it took effect. The translator asks LiveSkipPs per draw.
struct LiveSkip {
	std::atomic<bool>             any {false};
	std::atomic<uint64_t>         skipped {0};
	std::mutex                    mu;
	std::unordered_set<uint64_t>  set;
};
inline LiveSkip& LiveSkipState() {
	static LiveSkip l;
	return l;
}
inline size_t ParseAddressList(const std::string& text, std::vector<uint64_t>& out) {
	size_t i = 0;
	while (i < text.size()) {
		if (text[i] == '#') {
			while (i < text.size() && text[i] != '\n') {
				i++;
			}
			continue;
		}
		if (std::isxdigit(static_cast<unsigned char>(text[i])) != 0) {
			char*          end = nullptr;
			const uint64_t v   = std::strtoull(text.c_str() + i, &end, 0);
			if (end != nullptr && end > text.c_str() + i) {
				out.push_back(v);
				i = static_cast<size_t>(end - text.c_str());
				continue;
			}
		}
		i++;
	}
	return out.size();
}
// Re-reads the skip file when its modification time changed. Returns true when the list changed.
inline bool LiveSkipPoll(long long& seen, size_t& count) {
	struct stat st {};
	const long long m = ::stat(HomeFile("kyty-skip-ps").c_str(), &st) == 0 ? static_cast<long long>(st.st_mtim.tv_sec) * 1000000000ll + st.st_mtim.tv_nsec : 0;
	if (m == seen) {
		return false;
	}
	seen = m;
	std::vector<uint64_t> list;
	if (m != 0) {
		if (FILE* f = std::fopen(HomeFile("kyty-skip-ps").c_str(), "r")) {
			std::string text;
			char        buf[4096];
			size_t      n;
			while ((n = std::fread(buf, 1, sizeof(buf), f)) > 0 && text.size() < (4u << 20u)) {
				text.append(buf, n);
			}
			std::fclose(f);
			ParseAddressList(text, list);
		}
	}
	LiveSkip& l = LiveSkipState();
	{
		std::lock_guard<std::mutex> g(l.mu);
		l.set.clear();
		l.set.insert(list.begin(), list.end());
		count = l.set.size();
		l.any.store(!l.set.empty(), std::memory_order_release);
	}
	return true;
}


// Live sync test: $HOME/kyty-sync holds one number while the game runs. 0 is off. 1: the GPU finishes and flushes after every
// compute dispatch of the gfx ring. 2: also before every draw. 3: also before every dispatch (everything one at a time).
// If a flicker stops at some level, it is an ordering bug between those passes. The recorder logs how many barriers it added.
struct LiveSync {
	std::atomic<int>      mode {0};
	std::atomic<uint64_t> added {0};
};
inline LiveSync& LiveSyncState() {
	static LiveSync l;
	return l;
}
inline bool LiveSyncPoll(long long& seen, int& mode) {
	struct stat st {};
	const long long m = ::stat(HomeFile("kyty-sync").c_str(), &st) == 0 ? static_cast<long long>(st.st_mtim.tv_sec) * 1000000000ll + st.st_mtim.tv_nsec : 0;
	if (m == seen) {
		return false;
	}
	seen = m;
	int v = 0;
	if (m != 0) {
		if (FILE* f = std::fopen(HomeFile("kyty-sync").c_str(), "r")) {
			int x = 0;
			if (std::fscanf(f, "%d", &x) == 1) {
				v = x < 0 ? 0 : (x > 3 ? 3 : x);
			}
			std::fclose(f);
		}
	}
	LiveSyncState().mode.store(v, std::memory_order_release);
	mode = v;
	return true;
}

// Live texture pin: $HOME/kyty-pin-tex holds pairs "FROM TO" of texture base addresses (hex, whitespace or commas, # comments).
// For every draw and dispatch the translator finds image descriptors (T#) whose base is FROM in the descriptor tables the
// shaders read and rewrites the base to TO, so a ping-pong pair can be made to read one member on every frame. Changes are
// logged, and once a second how many descriptors were rewritten.
struct LivePin {
	std::atomic<bool>                        any {false};
	std::atomic<uint64_t>                    rewritten {0};
	std::atomic<uint64_t>                    scans {0};   // draws and dispatches scanned
	std::atomic<uint64_t>                    seen {0};    // image descriptors found whose base is on the pin list
	std::atomic<uint64_t>                    unwritable {0}; // of those, held in user data registers (cannot be rewritten)
	std::atomic<uint64_t>                    failed {0};  // of those, the write into the descriptor table did not happen
	std::mutex                               mu;
	std::unordered_map<uint64_t, uint64_t>   map;
};
// $HOME/kyty-pin-probe holds one pixel shader address. For the next 8 draws of that shader the pin scan says what it sees
// (user data, table reads, descriptor checks) in the log. Writing the file again re-arms it, no restart needed.
struct LiveProbe {
	std::atomic<uint64_t> ps {0};
	std::atomic<int>      left {0};
};
inline LiveProbe& LiveProbeState() {
	static LiveProbe l;
	return l;
}
inline bool LiveProbePoll(long long& seen, uint64_t& ps) {
	struct stat st {};
	const long long m = ::stat(HomeFile("kyty-pin-probe").c_str(), &st) == 0 ? static_cast<long long>(st.st_mtim.tv_sec) * 1000000000ll + st.st_mtim.tv_nsec : 0;
	if (m == seen) {
		return false;
	}
	seen = m;
	std::vector<uint64_t> list;
	if (m != 0) {
		if (FILE* f = std::fopen(HomeFile("kyty-pin-probe").c_str(), "r")) {
			char   buf[256] = {};
			size_t n        = std::fread(buf, 1, sizeof(buf) - 1, f);
			std::fclose(f);
			ParseAddressList(std::string(buf, n), list);
		}
	}
	ps = list.empty() ? 0 : list[0] & 0xffffffffffffull;
	LiveProbe& l = LiveProbeState();
	l.ps.store(ps, std::memory_order_relaxed);
	l.left.store(ps != 0 ? 8 : 0, std::memory_order_release);
	return true;
}
inline LivePin& LivePinState() {
	static LivePin l;
	return l;
}
// The two dwords of an image descriptor that hold its base address (bits 0..31 of base>>8, then bits 32..39 in the low byte
// of the second dword) with the base set to `to`; the rest of the second dword is kept.
inline void PinRewrite(const uint32_t* t, uint64_t to, uint32_t* out) {
	out[0] = static_cast<uint32_t>((to >> 8u) & 0xffffffffu);
	out[1] = (t[1] & ~0xffu) | static_cast<uint32_t>((to >> 40u) & 0xffu);
}
inline bool LivePinPoll(long long& seen, size_t& count) {
	struct stat st {};
	const long long m = ::stat(HomeFile("kyty-pin-tex").c_str(), &st) == 0 ? static_cast<long long>(st.st_mtim.tv_sec) * 1000000000ll + st.st_mtim.tv_nsec : 0;
	if (m == seen) {
		return false;
	}
	seen = m;
	std::vector<uint64_t> list;
	if (m != 0) {
		if (FILE* f = std::fopen(HomeFile("kyty-pin-tex").c_str(), "r")) {
			std::string text;
			char        buf[4096];
			size_t      n;
			while ((n = std::fread(buf, 1, sizeof(buf), f)) > 0 && text.size() < (1u << 20u)) {
				text.append(buf, n);
			}
			std::fclose(f);
			ParseAddressList(text, list);
		}
	}
	LivePin& l = LivePinState();
	{
		std::lock_guard<std::mutex> g(l.mu);
		l.map.clear();
		for (size_t i = 0; i + 1 < list.size(); i += 2) {
			if (list[i] != list[i + 1]) {
				l.map[list[i]] = list[i + 1];
			}
		}
		count = l.map.size();
		l.any.store(!l.map.empty(), std::memory_order_release);
	}
	return true;
}

// Where the busiest threads are executing: a report sends a real-time signal to each of the three busiest threads about 20
// times over a second and the handler stores the interrupted instruction pointer and the words at the top of the stack. The
// most frequent addresses are printed as guest code (the game, addresses under 1 GiB), as an offset in a loaded file
// ("kyty_emulator_native+0x..." resolves with `addr2line -f -C -e <binary> 0x...`), or as unknown.
struct PcSample {
	std::atomic<int> ready {0};
	uint64_t         rip = 0;
	uint64_t         rsp = 0;
	uint64_t         stack[24] = {};
	uint64_t         regs[17] = {}; // r8-r15, rdi, rsi, rbp, rbx, rdx, rax, rcx, rsp, rip
};
inline PcSample& Slot() {
	static PcSample s;
	return s;
}
inline int ProfSignal() {
	return SIGRTMAX - 1;
}
inline void ProfHandler(int, siginfo_t*, void* ctx) {
	PcSample& s  = Slot();
	auto*     uc = static_cast<ucontext_t*>(ctx);
	s.rip        = static_cast<uint64_t>(uc->uc_mcontext.gregs[REG_RIP]);
	s.rsp        = static_cast<uint64_t>(uc->uc_mcontext.gregs[REG_RSP]);
	const auto* sp = reinterpret_cast<const uint64_t*>(s.rsp);
	for (int i = 0; i < 24; i++) {
		s.stack[i] = sp[i];
	}
	static const int kRegs[17] = {REG_R8, REG_R9, REG_R10, REG_R11, REG_R12, REG_R13, REG_R14, REG_R15, REG_RDI,
	                              REG_RSI, REG_RBP, REG_RBX, REG_RDX, REG_RAX, REG_RCX, REG_RSP, REG_RIP};
	for (int i = 0; i < 17; i++) {
		s.regs[i] = static_cast<uint64_t>(uc->uc_mcontext.gregs[kRegs[i]]);
	}
	s.ready.store(1, std::memory_order_release);
}

// Reads `n` bytes of this process's memory at `addr` (false when unmapped); no fault, so any value can be tried.
inline bool PeekMem(uint64_t addr, void* out, size_t n) {
	static const int fd = ::open("/proc/self/mem", O_RDONLY);
	return fd >= 0 && ::pread(fd, out, n, static_cast<off_t>(addr)) == static_cast<ssize_t>(n);
}
inline std::string Hex(const unsigned char* p, size_t n) {
	std::string out;
	char        b[4];
	for (size_t i = 0; i < n; i++) {
		std::snprintf(b, sizeof(b), "%02x", p[i]);
		out += b;
		if (i + 1 < n) {
			out += ' ';
		}
	}
	return out;
}

struct Mapping {
	uint64_t    start = 0, end = 0, offset = 0, base = 0;
	std::string path;
};
inline std::vector<Mapping> Maps() {
	std::vector<Mapping> out;
	std::string          s;
	if (!ReadFile("/proc/self/maps", s)) {
		return out;
	}
	size_t pos = 0;
	while (pos < s.size()) {
		const size_t end  = s.find('\n', pos);
		const std::string line = s.substr(pos, end == std::string::npos ? std::string::npos : end - pos);
		unsigned long long a = 0, b = 0, off = 0;
		char               perms[8] = {};
		char               path[512] = {};
		if (std::sscanf(line.c_str(), "%llx-%llx %7s %llx %*s %*s %511[^\n]", &a, &b, perms, &off, path) >= 4 && std::strchr(perms, 'x') != nullptr) {
			Mapping m;
			m.start = a, m.end = b, m.offset = off, m.path = path;
			out.push_back(m);
		}
		if (end == std::string::npos) {
			break;
		}
		pos = end + 1;
	}
	// A file's base is its lowest mapping, the same offset the crash report prints.
	std::string all;
	if (ReadFile("/proc/self/maps", all)) {
		for (Mapping& m : out) {
			unsigned long long low = m.start;
			size_t             at  = 0;
			while ((at = all.find(m.path, at)) != std::string::npos && !m.path.empty()) {
				const size_t ls = all.rfind('\n', at);
				unsigned long long a = 0;
				std::sscanf(all.c_str() + (ls == std::string::npos ? 0 : ls + 1), "%llx", &a);
				if (a < low) {
					low = a;
				}
				at += m.path.size();
			}
			m.base = low;
		}
	}
	return out;
}
inline std::string Where(uint64_t addr, const std::vector<Mapping>& maps) {
	char buf[640];
	if (addr < 0x40000000ull) {
		std::snprintf(buf, sizeof(buf), "guest 0x%llx", static_cast<unsigned long long>(addr));
		return buf;
	}
	for (const Mapping& m : maps) {
		if (addr >= m.start && addr < m.end && !m.path.empty() && m.path[0] == '/') {
			const size_t slash = m.path.rfind('/');
			std::snprintf(buf, sizeof(buf), "%s+0x%llx", m.path.c_str() + (slash == std::string::npos ? 0 : slash + 1),
			              static_cast<unsigned long long>(addr - m.base));
			return buf;
		}
	}
	std::snprintf(buf, sizeof(buf), "0x%llx", static_cast<unsigned long long>(addr));
	return buf;
}

inline void Profile(const char* why, const std::vector<std::pair<double, int>>& busy) {
	static bool installed = false;
	if (!installed) {
		struct sigaction sa {};
		sa.sa_sigaction = ProfHandler;
		sa.sa_flags     = SA_SIGINFO | SA_RESTART;
		sigemptyset(&sa.sa_mask);
		sigaction(ProfSignal(), &sa, nullptr);
		installed = true;
	}
	const std::vector<Mapping> maps = Maps();
	const size_t               n    = busy.size() < 3 ? busy.size() : 3;
	std::vector<std::map<uint64_t, int>> tally(n);
	std::vector<uint64_t>                last_stack[3];
	std::vector<std::map<uint64_t, std::vector<uint64_t>>> regs_at(n);
	std::vector<int>                     got(n, 0);
	for (int round = 0; round < 20; round++) {
		for (size_t i = 0; i < n; i++) {
			if (busy[i].first < 20.0) {
				continue;
			}
			PcSample& s = Slot();
			s.ready.store(0, std::memory_order_relaxed);
			if (syscall(SYS_tgkill, getpid(), busy[i].second, ProfSignal()) != 0) {
				continue;
			}
			for (int w = 0; w < 40 && s.ready.load(std::memory_order_acquire) == 0; w++) {
				struct timespec ts {0, 500000};
				nanosleep(&ts, nullptr);
			}
			if (s.ready.load(std::memory_order_acquire) != 0) {
				tally[i][s.rip]++;
				got[i]++;
				last_stack[i].assign(s.stack, s.stack + 24);
				regs_at[i][s.rip].assign(s.regs, s.regs + 17);
			}
		}
		struct timespec ts {0, 35000000};
		nanosleep(&ts, nullptr);
	}
	for (size_t i = 0; i < n; i++) {
		if (got[i] == 0) {
			continue;
		}
		std::vector<std::pair<int, uint64_t>> top;
		for (const auto& [rip, c] : tally[i]) {
			top.emplace_back(c, rip);
		}
		std::sort(top.rbegin(), top.rend());
		std::string line;
		for (size_t k = 0; k < top.size() && k < 5; k++) {
			char item[700];
			std::snprintf(item, sizeof(item), "%s%d/%d %s", k == 0 ? "" : "; ", top[k].first, got[i], Where(top[k].second, maps).c_str());
			line += item;
		}
		std::fprintf(stderr, "diag %s: pc samples thread %d (%.0f%% CPU): %s\n", why, busy[i].second, busy[i].first, line.c_str());
		std::string chain;
		int         shown = 0;
		for (uint64_t w : last_stack[i]) {
			if (shown >= 8) {
				break;
			}
			const std::string where = Where(w, maps);
			if (where.compare(0, 2, "0x") != 0 && w >= 0x1000) {
				chain += (shown == 0 ? "" : " <- ") + where;
				shown++;
			}
		}
		// The code around the most frequent address and the registers of a sample there, with what the registers point to: enough to
		// read a spin loop's instructions and the memory it waits on (guest memory is mapped in this process at its own addresses).
		if (i < 2 && !top.empty()) {
			const uint64_t rip = top[0].second;
			unsigned char  code[160] = {};
			if (PeekMem(rip - 64, code, sizeof(code))) {
				std::fprintf(stderr, "diag %s: code thread %d from 0x%llx (the sampled address is 64 bytes in): %s\n", why, busy[i].second,
				             static_cast<unsigned long long>(rip - 64), Hex(code, sizeof(code)).c_str());
			}
			const auto it = regs_at[i].find(rip);
			if (it != regs_at[i].end()) {
				static const char* names[17] = {"r8", "r9", "r10", "r11", "r12", "r13", "r14", "r15", "rdi", "rsi", "rbp", "rbx", "rdx", "rax", "rcx", "rsp", "rip"};
				std::string        r;
				char               item[48];
				for (int k = 0; k < 17; k++) {
					std::snprintf(item, sizeof(item), "%s=0x%llx ", names[k], static_cast<unsigned long long>(it->second[k]));
					r += item;
				}
				std::fprintf(stderr, "diag %s: regs thread %d: %s\n", why, busy[i].second, r.c_str());
				int shown = 0;
				for (int k = 0; k < 15 && shown < 8; k++) {
					const uint64_t v = it->second[k];
					unsigned char  mem[64] = {};
					if (v >= 0x10000 && v < 0x7fffffffffffull && PeekMem(v, mem, sizeof(mem))) {
						std::fprintf(stderr, "diag %s: memory at %s=0x%llx: %s\n", why, names[k], static_cast<unsigned long long>(v), Hex(mem, sizeof(mem)).c_str());
						shown++;
					}
				}
			}
		}
		std::fprintf(stderr, "diag %s: stack words thread %d (code addresses near the top of the stack, last sample): %s\n", why, busy[i].second, chain.c_str());
	}
}

// Draw census: per video-out flip, how many draws (and vertices or indices) each pixel shader / compute shader had. The
// report ("draw census", in every STALL and MARK report) lists the shaders that come and go between flips, which is what a
// flickering or popping object looks like from the GPU's side. Draws are counted when the translator sees them, so a
// "flip window" is the draws translated between two flips.
struct DrawStat {
	uint32_t              draws = 0;
	uint64_t              count = 0;
	std::vector<uint64_t> res; // textures and buffers the first draw of this shader in the flip reads: kind<<56 | address
	std::vector<uint32_t> fp;  // for each, what its first 256 bytes held when the draw was translated: zero dwords << 24 | 24-bit hash
};
using DrawMap = std::unordered_map<uint64_t, DrawStat>;
struct Frame {
	double   t     = 0; // when the flip happened
	uint32_t total = 0; // draws and dispatches translated since the previous flip
	DrawMap  map;
};
struct Census {
	std::mutex        mu;
	DrawMap           cur;
	std::deque<Frame> frames;
};
inline Census& CensusState() {
	static Census c;
	return c;
}
constexpr size_t kCensusFrames = 240;
// True when no draw of this shader has been seen yet in the current flip window.
inline bool CensusFirst(uint64_t key) {
	Census&                     c = CensusState();
	std::lock_guard<std::mutex> g(c.mu);
	return c.cur.find(key) == c.cur.end();
}
inline void CensusAdd(uint64_t key, uint32_t count, const uint64_t* res, uint32_t nres, const uint32_t* fp) {
	Census&                     c = CensusState();
	std::lock_guard<std::mutex> g(c.mu);
	DrawStat&                   d = c.cur[key];
	if (d.draws == 0 && res != nullptr && nres != 0) {
		d.res.assign(res, res + nres);
		if (fp != nullptr) {
			d.fp.assign(fp, fp + nres);
		}
	}
	d.draws++;
	d.count += count;
}
inline void CensusFlip() {
	Census&                     c = CensusState();
	std::lock_guard<std::mutex> g(c.mu);
	Frame                       f;
	f.t = Now();
	for (const auto& kv : c.cur) {
		f.total += kv.second.draws;
	}
	f.map = std::move(c.cur);
	c.cur.clear();
	c.frames.push_back(std::move(f));
	while (c.frames.size() > kCensusFrames) {
		c.frames.pop_front();
	}
}
// What a shader that comes and goes reads, flip by flip. Each address is a texture (T#) or buffer (V#-like) found in the
// draw's user data or in a descriptor table it points to. Over the last flips the shader was present in, an address
// shows as a string of 1 (read in that flip) and 0. A double-buffered resource is two addresses with opposite strings
// (1010... and 0101...), an address that is read in every flip is stable, and one that is read in only one flip is
// per-frame allocation. The line of digits above is the flip number modulo 2, to line the strings up with the frame
// parity.
// How many addresses of this shader's last 12 flips alternate strictly (read in every other flip).
inline size_t ResourceAlternating(uint64_t key, const std::vector<DrawMap>& f) {
	std::vector<const DrawStat*> seen;
	for (size_t i = f.size(); i-- > 0 && seen.size() < 12;) {
		const auto it = f[i].find(key);
		if (it != f[i].end()) {
			seen.push_back(&it->second);
		}
	}
	const size_t m = seen.size();
	if (m < 6) {
		return 0;
	}
	std::map<uint64_t, std::string> pat;
	for (size_t j = 0; j < m; j++) {
		for (uint64_t a: seen[j]->res) {
			std::string& s = pat[a];
			s.resize(m, '0');
			s[j] = '1';
		}
	}
	size_t alt = 0;
	for (const auto& kv: pat) {
		bool strict = true;
		for (size_t j = 1; j < m; j++) {
			strict = strict && kv.second[j] != kv.second[j - 1];
		}
		alt += strict ? 1 : 0;
	}
	return alt;
}
inline void ResourceReport(const char* why, uint64_t key, const std::vector<DrawMap>& f) {
	std::vector<size_t> idx;
	for (size_t i = f.size(); i-- > 0 && idx.size() < 12;) {
		const auto it = f[i].find(key);
		if (it != f[i].end()) {
			idx.push_back(i);
		}
	}
	std::reverse(idx.begin(), idx.end());
	const size_t m = idx.size();
	if (m < 4) {
		return;
	}
	std::map<uint64_t, std::string> pat;
	std::map<uint64_t, std::string> fps; // per address: "zero dwords of 64 / hash" for each flip it was read in
	size_t                          have = 0;
	for (size_t j = 0; j < m; j++) {
		const DrawStat& d = f[idx[j]].find(key)->second;
		have += d.res.empty() ? 0 : 1;
		for (size_t r = 0; r < d.res.size(); r++) {
			const uint64_t a = d.res[r];
			std::string&   s = pat[a];
			s.resize(m, '0');
			s[j] = '1';
			if (r < d.fp.size()) {
				char b[24];
				if ((d.fp[r] >> 24u) == 255u) {
					std::snprintf(b, sizeof(b), " unreadable");
				} else {
					std::snprintf(b, sizeof(b), " %u/%06x:%c", d.fp[r] >> 24u, d.fp[r] & 0x7fffffu, ((d.fp[r] >> 23u) & 1u) != 0 ? 'a' : 'c');
				}
				fps[a] += b;
			}
		}
	}
	if (have == 0) {
		std::fprintf(stderr, "diag %s:   resources: none found in the user data of this shader\n", why);
		return;
	}
	size_t stable = 0, once = 0, alt = 0, unmapped = 0;
	std::vector<std::pair<std::string, uint64_t>> var;
	for (const auto& kv : pat) {
		unmapped += (kv.first >> 56u) >= 3 ? 1 : 0;
		size_t ones = 0, same = 0;
		for (size_t j = 0; j < m; j++) {
			ones += kv.second[j] == '1' ? 1 : 0;
			same += j > 0 && kv.second[j] == kv.second[j - 1] ? 1 : 0;
		}
		if (ones == m) {
			stable++;
		} else if (ones == 1) {
			once++;
		} else {
			alt += same == 0 ? 1 : 0;
			var.emplace_back(kv.second, kv.first);
		}
	}
	std::string par;
	for (size_t j = 0; j < m; j++) {
		par += static_cast<char>('0' + (idx[j] & 1u));
	}
	std::fprintf(stderr, "diag %s:   resources over its last %zu flips: %zu stable, %zu read in one flip only, %zu changing (%zu strictly alternating), %zu not mapped for the GPU; flip parity %s\n", why, m,
	             stable, once, var.size(), alt, unmapped, par.c_str());
	std::sort(var.begin(), var.end());
	size_t shown = 0;
	for (const auto& v: var) {
		if (shown++ >= 8) {
			break;
		}
		const uint64_t kind = v.second >> 56u;
		std::fprintf(stderr, "diag %s:     %s 0x%llx %s%s\n", why, (kind == 1 || kind == 3) ? "texture" : "buffer ", static_cast<unsigned long long>(v.second & 0xffffffffffffull),
		             v.first.c_str(), kind >= 3 ? "  NOT MAPPED for the GPU (reads zeros)" : "");
		if (const auto it = fps.find(v.second); it != fps.end() && kind == 2) {
			std::fprintf(stderr, "diag %s:       first 256 bytes when translated (zero dwords of 64 / hash, a = read through the GPU alias, c = CPU view), per flip read:%s\n", why, it->second.c_str());
		}
	}
}
inline void CensusReport(const char* why) {
	std::vector<DrawMap> f;
	std::vector<double>  ft;
	{
		Census&                     c = CensusState();
		std::lock_guard<std::mutex> g(c.mu);
		for (const Frame& fr : c.frames) {
			f.push_back(fr.map);
			ft.push_back(fr.t);
		}
	}
	const size_t n = f.size();
	if (n < 20) {
		std::fprintf(stderr, "diag %s: draw census: only %zu flips seen (needs 20)\n", why, n);
		return;
	}
	std::vector<uint32_t> total(n, 0);
	std::map<uint64_t, int> keys;
	for (size_t i = 0; i < n; i++) {
		for (const auto& kv : f[i]) {
			total[i] += kv.second.draws;
			keys[kv.first] = 0;
		}
	}
	std::vector<uint32_t> sorted = total;
	std::sort(sorted.begin(), sorted.end());
	const uint32_t median = sorted[n / 2];
	size_t         empty = 0, sparse = 0;
	for (size_t i = 0; i < n; i++) {
		empty += total[i] == 0 ? 1 : 0;
		sparse += total[i] != 0 && static_cast<double>(total[i]) < 0.7 * static_cast<double>(median) ? 1 : 0;
	}
	std::fprintf(stderr, "diag %s: draw census: last %zu flips, median %u draws per flip, %zu flips with none, %zu with under 70%% of the median, %zu distinct shaders\n",
	             why, n, median, empty, sparse, keys.size());
	struct Row {
		uint64_t key;
		uint32_t present, trans;
		double   draws, count;
	};
	std::vector<Row> rows;
	for (const auto& k : keys) {
		Row r {k.first, 0, 0, 0, 0};
		bool prev = false;
		for (size_t i = 0; i < n; i++) {
			const auto it = f[i].find(k.first);
			const bool p  = it != f[i].end();
			if (p) {
				r.present++;
				r.draws += it->second.draws;
				r.count += static_cast<double>(it->second.count);
			}
			if (i > 0 && p != prev) {
				r.trans++;
			}
			prev = p;
		}
		if (r.present != 0) {
			r.draws /= r.present;
			r.count /= r.present;
		}
		if (r.trans >= 2 && r.present < n) {
			rows.push_back(r);
		}
	}
	std::sort(rows.begin(), rows.end(), [](const Row& a, const Row& b) { return a.trans > b.trans; });
	// Pixel and compute shaders are ranked separately, so the many compute passes cannot hide a draw.
	for (const bool compute : {false, true}) {
		size_t listed = 0, total_kind = 0;
		for (const Row& r : rows) {
			if (((r.key & 1u) != 0) != compute) {
				continue;
			}
			total_kind++;
			if (listed < 25) {
				listed++;
				std::fprintf(stderr, "diag %s: draw census: %s shader 0x%llx present in %u of %zu flips, %u appear/disappear changes, %.1f draws and %.0f vertices-or-indices per flip when present\n",
				             why, compute ? "compute" : "pixel", static_cast<unsigned long long>(r.key & ~1ull), r.present, n, r.trans, r.draws, r.count);
				ResourceReport(why, r.key, f);
			}
		}
		std::fprintf(stderr, "diag %s: draw census: %zu %s shaders came and went (%zu listed)\n", why, total_kind, compute ? "compute" : "pixel", listed);
	}
	// Every pixel shader that came and went in this window, for bisecting with the live skip list: copy the file, put a half of
	// it in $HOME/kyty-skip-ps, and see whether the problem is in that half.
	{
		std::vector<uint64_t> cands;
		for (const Row& r: rows) {
			if ((r.key & 1u) == 0) {
				cands.push_back(r.key & ~1ull);
			}
		}
		std::sort(cands.begin(), cands.end());
		if (FILE* cf = std::fopen(HomeFile("kyty-candidates.txt").c_str(), "w")) {
			for (const uint64_t a: cands) {
				std::fprintf(cf, "0x%llx\n", static_cast<unsigned long long>(a));
			}
			std::fclose(cf);
			std::fprintf(stderr, "diag %s: draw census: %zu pixel shaders that came and went written to %s\n", why, cands.size(), HomeFile("kyty-candidates.txt").c_str());
		}
		// The compute shaders that came and went, for the same bisecting (a compute address goes in kyty-skip-ps too).
		std::vector<uint64_t> ccands;
		for (const Row& r: rows) {
			if ((r.key & 1u) != 0) {
				ccands.push_back(r.key & ~1ull);
			}
		}
		std::sort(ccands.begin(), ccands.end());
		if (FILE* cf = std::fopen(HomeFile("kyty-candidates-cs.txt").c_str(), "w")) {
			for (const uint64_t a: ccands) {
				std::fprintf(cf, "0x%llx\n", static_cast<unsigned long long>(a));
			}
			std::fclose(cf);
			std::fprintf(stderr, "diag %s: draw census: %zu compute shaders that came and went written to %s\n", why, ccands.size(), HomeFile("kyty-candidates-cs.txt").c_str());
		}
		// The pixel shaders that draw in nearly every flip (90% or more) and are not in the list above: a pass that is always
		// there never "comes and goes", so the first list cannot find it.
		{
			std::vector<uint64_t> always;
			for (const auto& k: keys) {
				if ((k.first & 1u) != 0 || std::binary_search(cands.begin(), cands.end(), k.first & ~1ull)) {
					continue;
				}
				size_t present = 0;
				for (size_t i = 0; i < n; i++) {
					present += f[i].count(k.first) != 0 ? 1 : 0;
				}
				if (present * 10u >= n * 9u) {
					always.push_back(k.first & ~1ull);
				}
			}
			std::sort(always.begin(), always.end());
			if (FILE* cf = std::fopen(HomeFile("kyty-candidates-always.txt").c_str(), "w")) {
				for (const uint64_t a: always) {
					std::fprintf(cf, "0x%llx\n", static_cast<unsigned long long>(a));
				}
				std::fclose(cf);
				std::fprintf(stderr, "diag %s: draw census: %zu pixel shaders present in nearly every flip written to %s\n", why, always.size(), HomeFile("kyty-candidates-always.txt").c_str());
			}
		}
	}
	// Shaders that draw in nearly every flip but read a different resource every other flip: a double-buffered resource.
	{
		size_t listed = 0, total_kind = 0;
		for (const auto& k: keys) {
			uint32_t present = 0;
			for (size_t i = 0; i < n; i++) {
				present += f[i].count(k.first) != 0 ? 1 : 0;
			}
			if (present * 10u < n * 9u || ResourceAlternating(k.first, f) == 0) {
				continue;
			}
			total_kind++;
			if (listed < 20) {
				listed++;
				std::fprintf(stderr, "diag %s: draw census: %s shader 0x%llx draws in %u of %zu flips and reads alternating resources\n", why,
				             (k.first & 1u) != 0 ? "compute" : "pixel", static_cast<unsigned long long>(k.first & ~1ull), present, n);
				ResourceReport(why, k.first, f);
			}
		}
		std::fprintf(stderr, "diag %s: draw census: %zu shaders present in nearly every flip read alternating resources (%zu listed)\n", why, total_kind, listed);
	}
	// Shaders that draw in nearly every flip but with a different number of draws or vertices every other flip: the same pass
	// drawing different geometry on alternate frames (a different mesh, level of detail or object set).
	{
		size_t listed = 0, total_kind = 0;
		for (const auto& k: keys) {
			std::vector<std::pair<uint32_t, uint64_t>> seq; // (draws, vertices or indices) in the last 12 flips it was present in
			uint32_t                                   present = 0;
			for (size_t i = 0; i < n; i++) {
				present += f[i].count(k.first) != 0 ? 1 : 0;
			}
			if (present * 10u < n * 9u) {
				continue;
			}
			for (size_t i = n; i-- > 0 && seq.size() < 12;) {
				if (const auto it = f[i].find(k.first); it != f[i].end()) {
					seq.emplace_back(it->second.draws, it->second.count);
				}
			}
			if (seq.size() < 8) {
				continue;
			}
			std::reverse(seq.begin(), seq.end());
			bool draws_alt = true, count_alt = true;
			for (size_t j = 1; j < seq.size(); j++) {
				draws_alt = draws_alt && seq[j].first != seq[j - 1].first;
				count_alt = count_alt && seq[j].second != seq[j - 1].second;
			}
			// Strict alternation between exactly two values, so a count that merely changes every flip does not qualify.
			auto two_valued = [&](bool draws) {
				std::set<uint64_t> v;
				for (const auto& e: seq) {
					v.insert(draws ? e.first : e.second);
				}
				return v.size() == 2;
			};
			const bool d = draws_alt && two_valued(true), c = count_alt && two_valued(false);
			if (!d && !c) {
				continue;
			}
			total_kind++;
			if (listed < 20) {
				listed++;
				std::string line;
				for (const auto& e: seq) {
					char b[48];
					std::snprintf(b, sizeof(b), "%s%u/%llu", line.empty() ? "" : " ", e.first, static_cast<unsigned long long>(e.second));
					line += b;
				}
				std::fprintf(stderr, "diag %s: draw census: %s shader 0x%llx alternates its %s every flip; draws/vertices-or-indices over its last %zu flips: %s\n", why,
				             (k.first & 1u) != 0 ? "compute" : "pixel", static_cast<unsigned long long>(k.first & ~1ull),
				             d && c ? "draw count and vertex count" : (d ? "draw count" : "vertex count"), seq.size(), line.c_str());
			}
		}
		std::fprintf(stderr, "diag %s: draw census: %zu shaders present in nearly every flip alternate their draw or vertex count between two values (%zu listed)\n", why, total_kind, listed);
	}
	// The last 40 flips, oldest first: time since the previous flip in ms / draws translated for it.
	std::string line;
	for (size_t i = n > 40 ? n - 40 : 1; i < n; i++) {
		char item[40];
		std::snprintf(item, sizeof(item), "%s%.1f/%u", line.empty() ? "" : " ", (ft[i] - ft[i - 1]) * 1e3, total[i]);
		line += item;
	}
	std::fprintf(stderr, "diag %s: frame timeline (ms/draws, oldest first): %s\n", why, line.c_str());
}

// Lowest and highest CPU core clock in MHz (-1 when the kernel does not report it).
inline void ReadCpuMhz(long long& lo, long long& hi) {
	lo = hi = -1;
	for (int i = 0; i < 64; i++) {
		char      path[96];
		long long v = 0;
		std::snprintf(path, sizeof(path), "/sys/devices/system/cpu/cpu%d/cpufreq/scaling_cur_freq", i);
		if (!ReadInt(path, v)) {
			if (i == 0) {
				return;
			}
			break;
		}
		v /= 1000;
		lo = lo < 0 ? v : std::min(lo, v);
		hi = std::max(hi, v);
	}
}

// Guest file reads (kernel read/pread/preadv and the AMPR archive reader), counted per second.
struct Reads {
	std::atomic<uint64_t>    n {0}, bytes {0}, total_us {0}, max_us {0};
	std::mutex               mu;
	std::vector<std::string> slow;
};
inline Reads& ReadsState() {
	static Reads r;
	return r;
}
inline void ReadDone(uint64_t bytes, double sec) {
	Reads&         r  = ReadsState();
	const uint64_t us = static_cast<uint64_t>(sec * 1e6);
	r.n.fetch_add(1, std::memory_order_relaxed);
	r.bytes.fetch_add(bytes, std::memory_order_relaxed);
	r.total_us.fetch_add(us, std::memory_order_relaxed);
	uint64_t cur = r.max_us.load(std::memory_order_relaxed);
	while (us > cur && !r.max_us.compare_exchange_weak(cur, us, std::memory_order_relaxed)) {
	}
	if (sec >= 0.05) {
		std::lock_guard<std::mutex> g(r.mu);
		if (r.slow.size() < 64) {
			char b[120];
			std::snprintf(b, sizeof(b), "thread %ld waited %.0f ms for a read of %llu bytes", static_cast<long>(syscall(SYS_gettid)), sec * 1e3,
			              static_cast<unsigned long long>(bytes));
			r.slow.push_back(b);
		}
	}
}

// The flips of one second: frame times, draws per flip and the frames that hitched.
struct Hitch {
	double t, ms, draws;
};
struct FrameScan {
	size_t             n = 0;
	double             avg = 0, p99 = 0, max = 0, draws_avg = 0, med_ms = 0;
	uint32_t           med_draws = 0;
	std::vector<Hitch> hitches;
};
inline FrameScan ScanFrames(double since) {
	FrameScan r;
	std::vector<double>   t;
	std::vector<uint32_t> tot;
	{
		Census&                     c = CensusState();
		std::lock_guard<std::mutex> g(c.mu);
		for (const Frame& fr : c.frames) {
			t.push_back(fr.t);
			tot.push_back(fr.total);
		}
	}
	if (t.size() < 2) {
		return r;
	}
	std::vector<double> iv;
	for (size_t i = 1; i < t.size(); i++) {
		iv.push_back((t[i] - t[i - 1]) * 1e3);
	}
	std::vector<double> sorted = iv;
	std::sort(sorted.begin(), sorted.end());
	r.med_ms = sorted[sorted.size() / 2];
	std::vector<uint32_t> st = tot;
	std::sort(st.begin(), st.end());
	r.med_draws = st[st.size() / 2];
	std::vector<double> cur;
	for (size_t i = 1; i < t.size(); i++) {
		if (t[i] > since) {
			cur.push_back(iv[i - 1]);
			r.draws_avg += tot[i];
			if (sorted.size() >= 30 && iv[i - 1] > std::max(60.0, 2.5 * r.med_ms)) {
				r.hitches.push_back({t[i], iv[i - 1], static_cast<double>(tot[i])});
			}
		}
	}
	r.n = cur.size();
	if (r.n != 0) {
		for (double v : cur) {
			r.avg += v;
		}
		r.avg /= static_cast<double>(r.n);
		r.draws_avg /= static_cast<double>(r.n);
		std::sort(cur.begin(), cur.end());
		r.p99 = cur[std::min(r.n - 1, static_cast<size_t>(static_cast<double>(r.n) * 0.99))];
		r.max = cur.back();
	}
	return r;
}
struct Totals {
	std::atomic<uint64_t> hitches {0}, slow_reads {0}, perf_drops {0}, stalls {0};
	std::atomic<double>   worst_ms {0.0};
};
inline Totals& Sum() {
	static Totals t;
	return t;
}

inline void Report(const char* why, const Sample& prev, double dt, const std::vector<Thread>& threads) {
	const long   hz = sysconf(_SC_CLK_TCK);
	std::fprintf(stderr, "diag %s: report begins (submits %llu, flips %llu)\n", why, static_cast<unsigned long long>(Count().submits.load()),
	             static_cast<unsigned long long>(Count().flips.load()));
	for (const Thread& t : threads) {
		const auto it  = prev.thread_ticks.find(t.tid);
		const double c = it == prev.thread_ticks.end() || dt <= 0 ? 0.0 : static_cast<double>(t.ticks - it->second) / static_cast<double>(hz) / dt * 100.0;
		std::fprintf(stderr, "diag %s: thread %d %s state %c cpu %.1f%% syscall %lld\n", why, t.tid, t.name.c_str(), t.state, c, t.syscall);
	}
	{
		std::vector<std::pair<double, int>> busy;
		for (const Thread& t : threads) {
			const auto it = prev.thread_ticks.find(t.tid);
			if (it != prev.thread_ticks.end() && dt > 0) {
				busy.emplace_back(static_cast<double>(t.ticks - it->second) / static_cast<double>(hz) / dt * 100.0, t.tid);
			}
		}
		std::sort(busy.rbegin(), busy.rend());
		Profile(why, busy);
	}
	std::string mem;
	if (ReadFile("/proc/meminfo", mem)) {
		std::fprintf(stderr, "diag %s: MemAvailable %lld MiB, Dirty %lld MiB, Writeback %lld MiB, Cached %lld MiB, SwapFree %lld of %lld MiB\n", why,
		             KbOf(mem, "MemAvailable") >> 10, KbOf(mem, "Dirty") >> 10, KbOf(mem, "Writeback") >> 10, KbOf(mem, "Cached") >> 10,
		             KbOf(mem, "SwapFree") >> 10, KbOf(mem, "SwapTotal") >> 10);
	}
	double ms = 0, mf = 0, is = 0, ifull = 0;
	Psi("memory", ms, mf);
	Psi("io", is, ifull);
	std::fprintf(stderr, "diag %s: pressure avg10 memory some %.2f full %.2f, io some %.2f full %.2f (percent of time)\n", why, ms, mf, is, ifull);
	CensusReport(why);
	LongWait::Report();
	std::fprintf(stderr, "diag %s: report ends\n", why);
}

inline void Loop() {
	const double stall_s = [] {
		const char* v = std::getenv("KYTY_DIAG_STALL_S");
		return v != nullptr && std::atof(v) > 0.0 ? std::atof(v) : 6.0;
	}();
	const long hz     = sysconf(_SC_CLK_TCK);
	Sample     prev;
	prev.t = Now();
	ReadProcess(prev.ticks, prev.majflt, prev.read_bytes);
	for (const Thread& t : Threads()) {
		prev.thread_ticks[t.tid] = t.ticks;
	}
	const double start        = prev.t;
	long long    mark_seen    = MarkTime();
	uint64_t     last_submits = 0;
	double       progress_at  = prev.t;
	double       reported_at  = 0.0;
	bool         stalled      = false;
	// A full report every KYTY_DIAG_AUTO_S seconds (25 by default, 0 turns it off; at most 12 per run) while frames are flowing,
	// so a symptom is in the log even when nobody touched the mark file.
	const double auto_every = [] {
		const char* v = std::getenv("KYTY_DIAG_AUTO_S");
		return v != nullptr ? std::atof(v) : 25.0;
	}();
	double       auto_at = prev.t;
	int          auto_n  = 0;
	long long    skip_seen     = -1;
	bool         skip_reported = false;
	long long    sync_seen     = -1;
	bool         sync_reported = false;
	long long    pin_seen      = -1;
	long long    probe_seen    = -1;
	bool         pin_reported  = false;
	std::deque<double> fps_hist;
	int                low_run = 0;
	double             perf_at = -1e9;
	for (;;) {
		struct timespec ts {1, 0};
		nanosleep(&ts, nullptr);
		Sample cur;
		cur.t       = Now();
		cur.submits = Count().submits.load(std::memory_order_relaxed);
		cur.flips   = Count().flips.load(std::memory_order_relaxed);
		cur.boundary = Count().boundary.load(std::memory_order_relaxed);
		ReadProcess(cur.ticks, cur.majflt, cur.read_bytes);
		const std::vector<Thread> threads = Threads();
		for (const Thread& t : threads) {
			cur.thread_ticks[t.tid] = t.ticks;
		}
		const double dt = cur.t - prev.t;
		// The three busiest threads of the second.
		std::vector<std::pair<double, const Thread*>> busy;
		for (const Thread& t : threads) {
			const auto it = prev.thread_ticks.find(t.tid);
			if (it != prev.thread_ticks.end() && dt > 0) {
				busy.emplace_back(static_cast<double>(t.ticks - it->second) / static_cast<double>(hz) / dt * 100.0, &t);
			}
		}
		std::sort(busy.begin(), busy.end(), [](const auto& a, const auto& b) { return a.first > b.first; });
		std::string top;
		for (size_t i = 0; i < busy.size() && i < 3; i++) {
			char item[80];
			std::snprintf(item, sizeof(item), "%s%s:%.0f%%", i == 0 ? "" : " ", busy[i].second->name.c_str(), busy[i].first);
			top += item;
		}
		std::string mem;
		ReadFile("/proc/meminfo", mem);
		double ms = 0, mf = 0, is = 0, ifull = 0;
		Psi("memory", ms, mf);
		Psi("io", is, ifull);
		const Gpu    gpu     = ReadGpu();
		const uint64_t gap_us = Count().gap_max_us.exchange(0, std::memory_order_relaxed);
		const FrameScan fs    = ScanFrames(prev.t);
		Reads&          rs    = ReadsState();
		const uint64_t  rd_n  = rs.n.exchange(0, std::memory_order_relaxed);
		const uint64_t  rd_us = rs.max_us.exchange(0, std::memory_order_relaxed);
		rs.bytes.store(0, std::memory_order_relaxed);
		rs.total_us.store(0, std::memory_order_relaxed);
		long long cpu_lo = -1, cpu_hi = -1;
		ReadCpuMhz(cpu_lo, cpu_hi);
		const bool fg_paused = PausedProbe() != nullptr && PausedProbe()();
		char       extra[320];
		{
			// temp / cpu_mhz only when the kernel reports a real value; the BC-250's power reading is not meaningful, so it is left out.
			char t[24] = "", c[40] = "";
			if (gpu.temp_c > 0) {
				std::snprintf(t, sizeof(t), " temp=%lld", gpu.temp_c);
			}
			if (cpu_hi >= 0) {
				std::snprintf(c, sizeof(c), " cpu_mhz=%lld-%lld", cpu_lo, cpu_hi);
			}
			std::snprintf(extra, sizeof(extra), " ft=%.1f/%.1f/%.1fms dr=%.0f rd=%llu/%.1fms sclk=%lld%s%s fgpause=%d", fs.avg, fs.p99, fs.max, fs.draws_avg,
			              static_cast<unsigned long long>(rd_n), static_cast<double>(rd_us) / 1e3, gpu.sclk_mhz, t, c, fg_paused ? 1 : 0);
		}
		std::fprintf(stderr,
		             "diag t=%.0f bnd=%llu sub=%llu/s flip=%llu/s gap_max=%.1fms cpu=%.0f%% top=[%s] avail=%lld swap=%lld psi_mem=%.2f/%.2f psi_io=%.2f/%.2f "
		             "majflt=%llu/s read=%.1fMiB/s gtt=%lld vram=%lld gpu=%lld%%%s\n",
		             cur.t - start, static_cast<unsigned long long>(cur.boundary), static_cast<unsigned long long>(cur.submits - prev.submits), static_cast<unsigned long long>(cur.flips - prev.flips),
		             static_cast<double>(gap_us) / 1e3, dt > 0 ? static_cast<double>(cur.ticks - prev.ticks) / static_cast<double>(hz) / dt * 100.0 : 0.0,
		             top.c_str(), KbOf(mem, "MemAvailable") >> 10, (KbOf(mem, "SwapTotal") - KbOf(mem, "SwapFree")) >> 10, ms, mf, is, ifull,
		             static_cast<unsigned long long>(cur.majflt - prev.majflt),
		             dt > 0 ? static_cast<double>(cur.read_bytes - prev.read_bytes) / 1048576.0 / dt : 0.0, gpu.gtt_mib, gpu.vram_mib, gpu.busy, extra);

		if (HleDump() != nullptr && std::getenv("KYTY_COUNT_HLE") != nullptr) {
			std::fprintf(stderr, "diag t=%.0f hle/s ", cur.t - start);
			HleDump()(stderr);
		}
		// "Drawing" means finished frames when the tracker reports them (a stuck game can keep submitting small buffers and
		// flipping the last picture); otherwise DCB submissions.
		{
			size_t shown = 0;
			for (const Hitch& h : fs.hitches) {
				Sum().hitches.fetch_add(1, std::memory_order_relaxed);
				if (h.ms > Sum().worst_ms.load(std::memory_order_relaxed)) {
					Sum().worst_ms.store(h.ms, std::memory_order_relaxed);
				}
				if (shown++ < 8) {
					std::fprintf(stderr, "diag HITCH t=%.1f frame=%.1fms (typical %.1f) draws=%.0f (typical %u) gap_max=%.1fms read_max=%.1fms avail=%lld gpu=%lld%%\n", h.t - start,
					             h.ms, fs.med_ms, h.draws, fs.med_draws, static_cast<double>(gap_us) / 1e3, static_cast<double>(rd_us) / 1e3, KbOf(mem, "MemAvailable") >> 10, gpu.busy);
				}
			}
			if (fs.hitches.size() > 8) {
				std::fprintf(stderr, "diag HITCH t=%.0f: %zu more hitches that second\n", cur.t - start, fs.hitches.size() - 8);
			}
			std::vector<std::string> slow;
			{
				std::lock_guard<std::mutex> g(rs.mu);
				slow.swap(rs.slow);
			}
			for (const std::string& l : slow) {
				Sum().slow_reads.fetch_add(1, std::memory_order_relaxed);
				std::fprintf(stderr, "diag SLOWREAD t=%.0f: %s\n", cur.t - start, l.c_str());
			}
			const double fps = dt > 0 ? static_cast<double>(cur.flips - prev.flips) / dt : 0.0;
			if (fps_hist.size() >= 10) {
				std::vector<double> h(fps_hist.begin(), fps_hist.end());
				std::sort(h.begin(), h.end());
				const double med = h[h.size() / 2];
				low_run          = med >= 10.0 && fps < 0.6 * med ? low_run + 1 : 0;
				if (low_run >= 3 && cur.t - perf_at >= 30.0) {
					char why[80];
					std::snprintf(why, sizeof(why), "PERF DROP (%.0f flips/s, typical %.0f)", fps, med);
					Sum().perf_drops.fetch_add(1, std::memory_order_relaxed);
					Report(why, prev, dt, threads);
					perf_at = cur.t;
					low_run = 0;
				}
			}
			fps_hist.push_back(fps);
			if (fps_hist.size() > 30) {
				fps_hist.pop_front();
			}
		}
		// While frame generation is paused the finished-frame tracker stands still, so DCB submissions stand in for it.
		const uint64_t progress = cur.boundary != 0 && !fg_paused ? cur.boundary : cur.submits;
		if (progress != last_submits) {
			if (stalled) {
				std::fprintf(stderr, "diag RESUMED: drawing again after %.1f s without a finished frame\n", cur.t - progress_at);
				stalled = false;
			}
			last_submits = progress;
			progress_at  = cur.t;
		} else if (progress > 0 && cur.t - progress_at >= stall_s && (!stalled || cur.t - reported_at >= 30.0)) {
			char why[64];
			std::snprintf(why, sizeof(why), "STALL (no finished frame for %.0f s)", cur.t - progress_at);
			Sum().stalls.fetch_add(1, std::memory_order_relaxed);
			Report(why, prev, dt, threads);
			stalled     = true;
			reported_at = cur.t;
		}
		{
			size_t n = 0;
			if (LiveSkipPoll(skip_seen, n)) {
				std::fprintf(stderr, "diag SKIP: %zu pixel shader(s) are now left out of the draw (from %s)\n", n, HomeFile("kyty-skip-ps").c_str());
			}
			const uint64_t sk = LiveSkipState().skipped.exchange(0, std::memory_order_relaxed);
			if (sk != 0 || skip_reported) {
				std::fprintf(stderr, "diag SKIP t=%.0f: %llu draws left out in the last second\n", cur.t - start, static_cast<unsigned long long>(sk));
			}
			skip_reported = LiveSkipState().any.load(std::memory_order_relaxed);
		}
		{
			int sm = 0;
			if (LiveSyncPoll(sync_seen, sm)) {
				std::fprintf(stderr, "diag SYNC: mode %d (from %s)\n", sm, HomeFile("kyty-sync").c_str());
			}
			const uint64_t sa = LiveSyncState().added.exchange(0, std::memory_order_relaxed);
			if (sa != 0 || sync_reported) {
				std::fprintf(stderr, "diag SYNC t=%.0f: %llu barriers added in the last second\n", cur.t - start, static_cast<unsigned long long>(sa));
			}
			sync_reported = LiveSyncState().mode.load(std::memory_order_relaxed) != 0;
		}
		{
			uint64_t pp = 0;
			if (LiveProbePoll(probe_seen, pp)) {
				std::fprintf(stderr, "diag PIN probe: %s 0x%llx (from %s)\n", pp != 0 ? "watching pixel shader" : "off,", static_cast<unsigned long long>(pp),
				             HomeFile("kyty-pin-probe").c_str());
			}
			size_t n = 0;
			if (LivePinPoll(pin_seen, n)) {
				std::fprintf(stderr, "diag PIN: %zu texture redirect(s) are now active (from %s)\n", n, HomeFile("kyty-pin-tex").c_str());
			}
			LivePin&       lp = LivePinState();
			const uint64_t pw = lp.rewritten.exchange(0, std::memory_order_relaxed);
			const uint64_t ps = lp.scans.exchange(0, std::memory_order_relaxed);
			const uint64_t pn = lp.seen.exchange(0, std::memory_order_relaxed);
			const uint64_t pu = lp.unwritable.exchange(0, std::memory_order_relaxed);
			const uint64_t pf = lp.failed.exchange(0, std::memory_order_relaxed);
			if (pw != 0 || pn != 0 || ps != 0 || pin_reported) {
				std::fprintf(stderr, "diag PIN t=%.0f: %llu descriptor(s) redirected in the last second (%llu draws scanned, %llu pinned descriptors found, %llu in user data, %llu write failed)\n",
				             cur.t - start, static_cast<unsigned long long>(pw), static_cast<unsigned long long>(ps), static_cast<unsigned long long>(pn),
				             static_cast<unsigned long long>(pu), static_cast<unsigned long long>(pf));
			}
			pin_reported = LivePinState().any.load(std::memory_order_relaxed);
		}
		if (const long long m = MarkTime(); m != 0 && m != mark_seen) {
			mark_seen = m;
			Report("MARK", prev, dt, threads);
		}
		if (auto_every > 0.0 && !stalled && auto_n < 12 && cur.t - start > 40.0 && cur.t - auto_at >= auto_every) {
			auto_at = cur.t;
			auto_n++;
			Report("AUTO", prev, dt, threads);
		}
		prev = cur;
	}
}

inline void Start() {
	static const bool started = [] {
		std::thread(Loop).detach();
		std::atexit([] {
			std::fprintf(stderr, "diag EXIT: submits %llu, flips %llu, hitches %llu (worst %.1f ms), slow reads %llu, perf drops %llu, stalls %llu\n",
			             static_cast<unsigned long long>(Detail::Count().submits.load()), static_cast<unsigned long long>(Detail::Count().flips.load()),
			             static_cast<unsigned long long>(Detail::Sum().hitches.load()), Detail::Sum().worst_ms.load(),
			             static_cast<unsigned long long>(Detail::Sum().slow_reads.load()), static_cast<unsigned long long>(Detail::Sum().perf_drops.load()),
			             static_cast<unsigned long long>(Detail::Sum().stalls.load()));
		});
		return true;
	}();
	(void)started;
}
// Times a guest file read (put one at the top of a read function; bytes may be set later).
struct ReadScope {
	uint64_t bytes;
	double   t0 = 0;
	explicit ReadScope(uint64_t b = 0): bytes(b) {
		if (Enabled()) {
			Start();
			t0 = Detail::Now();
		}
	}
	~ReadScope() {
		if (t0 > 0) {
			Detail::ReadDone(bytes, Detail::Now() - t0);
		}
	}
	ReadScope(const ReadScope&)            = delete;
	ReadScope& operator=(const ReadScope&) = delete;
};

} // namespace Detail

using Detail::ReadScope;

// Called for each DCB submission and each video-out flip. One relaxed atomic add (and a clock read per submission) when
// KYTY_DIAG is set, nothing but a flag test when it is not.
inline void NoteSubmit() {
	if (!Enabled()) {
		return;
	}
	Detail::Start();
	const double now  = Detail::Now();
	const double prev = Detail::Count().last_submit.exchange(now, std::memory_order_relaxed);
	if (prev > 0.0) {
		const uint64_t gap = static_cast<uint64_t>((now - prev) * 1e6);
		uint64_t       cur = Detail::Count().gap_max_us.load(std::memory_order_relaxed);
		while (gap > cur && !Detail::Count().gap_max_us.compare_exchange_weak(cur, gap, std::memory_order_relaxed)) {
		}
	}
	Detail::Count().submits.fetch_add(1, std::memory_order_relaxed);
}
inline void NoteBoundary(uint64_t id) {
	if (!Enabled()) {
		return;
	}
	Detail::Start();
	Detail::Count().boundary.store(id, std::memory_order_relaxed);
}
// True when the pixel shader at `ps` is on the live skip list: the translator leaves its draws out.
inline bool LiveSkipPs(uint64_t ps) {
	if (!Enabled()) {
		return false;
	}
	Detail::LiveSkip& l = Detail::LiveSkipState();
	if (!l.any.load(std::memory_order_acquire)) {
		return false;
	}
	std::lock_guard<std::mutex> g(l.mu);
	if (l.set.count(ps) == 0) {
		return false;
	}
	l.skipped.fetch_add(1, std::memory_order_relaxed);
	return true;
}
// The live sync level (0 when the recorder is off or the file says 0), and a note that one barrier was added.
inline int LiveSyncMode() {
	return Enabled() ? Detail::LiveSyncState().mode.load(std::memory_order_acquire) : 0;
}
inline void LiveSyncNote() {
	Detail::LiveSyncState().added.fetch_add(1, std::memory_order_relaxed);
}
// The texture base a descriptor with base `base` is to be redirected to, 0 when it is not pinned.
inline uint64_t LivePinTarget(uint64_t base) {
	if (!Enabled()) {
		return 0;
	}
	Detail::LivePin& l = Detail::LivePinState();
	if (!l.any.load(std::memory_order_acquire)) {
		return 0;
	}
	std::lock_guard<std::mutex> g(l.mu);
	const auto it = l.map.find(base);
	return it == l.map.end() ? 0 : it->second;
}
// True while the probe is armed for this shader (does not use up a draw).
inline bool LiveProbeWants(uint64_t ps) {
	return Enabled() && Detail::LiveProbeState().left.load(std::memory_order_acquire) > 0 && Detail::LiveProbeState().ps.load(std::memory_order_relaxed) == ps;
}
// True for each of the first draws of the probed shader after the probe file was written.
inline bool LiveProbeTake(uint64_t ps) {
	if (!Enabled()) {
		return false;
	}
	Detail::LiveProbe& l = Detail::LiveProbeState();
	if (l.left.load(std::memory_order_acquire) <= 0 || l.ps.load(std::memory_order_relaxed) != ps) {
		return false;
	}
	return l.left.fetch_sub(1, std::memory_order_acq_rel) > 0;
}
inline bool LivePinActive() {
	return Enabled() && Detail::LivePinState().any.load(std::memory_order_acquire);
}
inline void LivePinCount(uint64_t n) {
	Detail::LivePinState().rewritten.fetch_add(n, std::memory_order_relaxed);
}
// which: 0 scan, 1 seen, 2 unwritable, 3 write failed
inline void LivePinNote(int which) {
	Detail::LivePin& l = Detail::LivePinState();
	(which == 0 ? l.scans : which == 1 ? l.seen : which == 2 ? l.unwritable : l.failed).fetch_add(1, std::memory_order_relaxed);
}
// True when the draw about to be noted is the first of its shader in this flip: only then are its resources worth finding.
inline bool WantResources(uint64_t shader, bool dispatch) {
	return Enabled() && Detail::CensusFirst(shader | (dispatch ? 1ull : 0ull));
}
inline void NoteDraw(uint64_t shader, uint32_t count, bool dispatch, const uint64_t* res = nullptr, uint32_t nres = 0, const uint32_t* fp = nullptr) {
	if (!Enabled()) {
		return;
	}
	Detail::Start();
	Detail::CensusAdd(shader | (dispatch ? 1ull : 0ull), count, res, nres, fp);
}
inline void NoteFlip() {
	if (!Enabled()) {
		return;
	}
	Detail::Start();
	Detail::CensusFlip();
	Detail::Count().flips.fetch_add(1, std::memory_order_relaxed);
}

} // namespace Libs::LibKernel::Diag

#endif /* KERNEL_DIAGRECORDER_H_ */
