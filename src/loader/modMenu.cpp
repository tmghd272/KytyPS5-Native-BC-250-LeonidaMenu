// EXPERIMENTAL mod-menu loader. See modMenu.h.
//
// No setup needed beyond putting leonida_menu.elf where it can be found (first match wins):
//   1. $KYTY_LEONIDA_MENU (full path, optional override)
//   1b. ~/.config/KytyPS5-Beta/mods/, then ~/.config/KytyPS5-Beta/
//   2. the folder containing the running .AppImage ($APPIMAGE)
//   3. the emulator binary's folder and up to 6 parent folders (e.g. the repo root when run from a build tree)
//   4. the current working directory, then $HOME
// Active only for title PPSA38500. Optional environment: KYTY_LEONIDA_DISABLE=1, KYTY_LEONIDA_FORCE=1,
// KYTY_LEONIDA_DELAY_MS=<ms>, KYTY_LEONIDA_TIMEOUT_MS=<ms> (default 300000).
//
// Not reproduced: the loader helper process (name lists, /data/leonida files) and one 4-byte value at
// control+0x34. Kyty only mounts /data for homebrew folders, so the menu has no /data/leonida yet.

#include "loader/modMenu.h"

#include "common/virtualMemory.h"
#include "kernel/fileSystem.h"
#include "kernel/memory.h"
#include "kernel/pthread.h"
#include "loader/runtimeLinker.h"
#include "loader/systemContent.h"

#include <algorithm>
#include <atomic>
#include <chrono>
#include <cstdint>
#include <cstdio>
#include <cstdlib>
#include <cmath>
#include <cstring>
#include <ctime>
#include <filesystem>
#include <fstream>
#include <iterator>
#include <string>
#include <thread>
#include <vector>

#include <arpa/inet.h>
#include <dlfcn.h>
#include <fcntl.h>
#include <netinet/in.h>
#include <poll.h>
#include <sys/ioctl.h>
#include <sys/socket.h>
#include <sys/uio.h>
#include <unistd.h>

#define LM_LOG(...)                                                                                                    \
	do {                                                                                                               \
		std::printf("[leonida] " __VA_ARGS__);                                                                         \
		std::printf("\n");                                                                                             \
		std::fflush(stdout);                                                                                           \
	} while (0)

namespace Loader::ModMenu {

namespace {

constexpr uint64_t kMenuBase    = 0x9200400000ull; // fixed: the menu code embeds addresses relative to this
constexpr uint64_t kCtrlBase    = 0x9200000000ull; // control region; the menu addresses 0x9200000800 directly
constexpr uint64_t kCtrlSize    = 0x100000ull;
constexpr uint64_t kConsoleBase = 0x400000ull;
constexpr uint64_t kPage        = 0x4000ull;

// Offsets inside the menu image. The defaults are the Leonida menu v0.5b values; DetectLayout() below finds the real ones
// for whatever menu version is loaded by looking for the same code patterns, so a new menu version needs no edit here.
struct Layout {
	uint64_t chain[3]  = {0x9fd70, 0x9fd48, 0x9fd50}; // original pointers of hook 1 / 2 / 3
	uint64_t ours[3]   = {0x2e9c3, 0x2e4d1, 0x2e8b7}; // the menu's hook functions
	uint64_t flag      = 0x9fcc8;                     // holds the pointer to the loader state block
	uint64_t impA      = 0x9fd78;                     // import: ejekcaNQNq0
	uint64_t impB      = 0x9fd80;                     // import: -o5uEDpN+oY
	uint64_t impTable  = 0x9fd90;                     // 7 imports
	uint64_t tramp     = 0x9fd00;                     // the menu stores its script trampoline page here
	uint64_t open      = 0xa2084;                     // "menu is open" dword (log only)
	uint64_t entry     = 0x50;                        // the menu's script entry
	uint64_t guard     = 0x9a;                        // its thread check
	uint64_t guardVar  = 0xdff00;                     // free dword in the menu image for the chosen thread
	bool     detected  = false;
};
Layout   g_lay;
bool     g_sealed = false; // the menu file carries an integrity seal over its code (v0.7+): its code must stay unmodified
uint64_t g_span = 0xe0000, g_text = 0x60bdc; // menu image size and size of its code segment

struct Ehdr {
	uint8_t  ident[16];
	uint16_t type, machine;
	uint32_t version;
	uint64_t entry, phoff, shoff;
	uint32_t flags;
	uint16_t ehsize, phentsize, phnum, shentsize, shnum, shstrndx;
};
struct Phdr {
	uint32_t type, flags;
	uint64_t offset, vaddr, paddr, filesz, memsz, align;
};
struct Dyn {
	int64_t  tag;
	uint64_t val;
};
struct Rela {
	uint64_t offset, info;
	int64_t  addend;
};

constexpr uint32_t PT_LOAD    = 1;
constexpr uint32_t PT_DYNAMIC = 2;
constexpr int64_t  DT_RELA    = 7;
constexpr int64_t  DT_RELASZ  = 8;
constexpr int64_t  DT_RELRSZ  = 35;
constexpr int64_t  DT_RELR    = 36;

uint64_t AlignUp(uint64_t v, uint64_t a) { return (v + a - 1) & ~(a - 1); }

uint64_t EnvU64(const char* name, uint64_t def) {
	const char* e = std::getenv(name);
	return (e != nullptr && *e != '\0') ? std::strtoull(e, nullptr, 0) : def;
}

constexpr const char* kMenuName = "leonida_menu.elf";

// The launcher starts the emulator with its own environment, so a shell's KYTY_* variables never arrive. This file
// (~/.config/KytyPS5-Beta/kyty_env.txt: KEY=VALUE per line, # comments, KYTY_* keys only) is applied once, before
// anything reads them. Remove a line to go back to the default.
void ApplyEnvFile() {
	static bool done = false;
	if (done) {
		return;
	}
	done = true;
	const char* home = std::getenv("HOME");
	if (home == nullptr || *home == '\0') {
		return;
	}
	std::ifstream f(std::string(home) + "/.config/KytyPS5-Beta/kyty_env.txt");
	std::string   line;
	while (std::getline(f, line)) {
		const auto b = line.find_first_not_of(" \t\r");
		if (b == std::string::npos || line[b] == '#') {
			continue;
		}
		const auto eq = line.find('=', b);
		if (eq == std::string::npos) {
			continue;
		}
		auto trim = [](std::string v) {
			const auto s0 = v.find_first_not_of(" \t\r");
			const auto s1 = v.find_last_not_of(" \t\r");
			return s0 == std::string::npos ? std::string() : v.substr(s0, s1 - s0 + 1);
		};
		const std::string key = trim(line.substr(b, eq - b));
		const std::string val = trim(line.substr(eq + 1));
		if (key.rfind("KYTY_", 0) == 0 && !val.empty()) {
			setenv(key.c_str(), val.c_str(), 1);
			std::fprintf(stderr, "[leonida] env file: %s=%s\n", key.c_str(), val.c_str());
		}
	}
}

bool IsGtaVi() {
	ApplyEnvFile();
	if (EnvU64("KYTY_LEONIDA_DISABLE", 0) != 0) {
		return false;
	}
	std::string id;
	SystemContentParamSfoGetString("TITLE_ID", &id);
	if (id.empty()) {
		std::string cid;
		if (SystemContentParamSfoGetString("CONTENT_ID", &cid) && cid.size() == 36 && cid[6] == '-' && cid[16] == '_') {
			id = cid.substr(7, 9);
		}
	}
	return id == "PPSA38500";
}

bool IsLoaderName(const std::filesystem::path& p) {
	const std::string n = p.filename().string();
	return n.size() > 12 && n.compare(0, 13, "LeonidaLoader") == 0 && n.size() >= 4 && n.compare(n.size() - 4, 4, ".elf") == 0;
}

std::string FindMenuFile(bool log) {
	namespace fs = std::filesystem;
	std::error_code       ec;
	std::vector<fs::path> c;
	if (const char* e = std::getenv("KYTY_LEONIDA_MENU"); e != nullptr && *e != '\0') {
		c.emplace_back(e);
	}
	// menu-config-path-v1: per-user folder, survives AppImage updates and rebuilds
	if (const char* h = std::getenv("HOME"); h != nullptr && *h != '\0') {
		const fs::path cfg = fs::path(h) / ".config/KytyPS5-Beta";
		c.emplace_back(cfg / "mods" / kMenuName);
		c.emplace_back(cfg / kMenuName);
	}
	if (const char* a = std::getenv("APPIMAGE"); a != nullptr && *a != '\0') {
		c.emplace_back(fs::path(a).parent_path() / kMenuName);
	}
	const fs::path exe = fs::read_symlink("/proc/self/exe", ec);
	if (!ec) {
		fs::path d = exe.parent_path();
		for (int i = 0; i < 7 && !d.empty(); i++) {
			c.emplace_back(d / kMenuName);
			d = d.parent_path();
		}
	}
	ec.clear();
	const fs::path cwd = fs::current_path(ec);
	if (!ec) {
		c.emplace_back(cwd / kMenuName);
	}
	if (const char* h = std::getenv("HOME"); h != nullptr && *h != '\0') {
		c.emplace_back(fs::path(h) / kMenuName);
	}
	// A LeonidaLoader_*.elf (the file released with each menu version) wins over a loose leonida_menu.elf: it carries the menu and
	// all of its data files, so updating the menu is just dropping the new loader next to the emulator.
	{
		std::error_code e3;
		if (!c.empty() && IsLoaderName(c.front()) && fs::is_regular_file(c.front(), e3)) {
			return c.front().string();
		}
		fs::path                 best;
		fs::file_time_type       best_t {};
		std::vector<std::string> seen;
		for (const auto& p: c) {
			const fs::path dir = p.parent_path();
			if (dir.empty() || std::find(seen.begin(), seen.end(), dir.string()) != seen.end()) {
				continue;
			}
			seen.push_back(dir.string());
			std::error_code e4;
			for (fs::directory_iterator it(dir, e4), end; !e4 && it != end; it.increment(e4)) {
				std::error_code e5;
				if (IsLoaderName(it->path()) && it->is_regular_file(e5)) {
					const auto t = fs::last_write_time(it->path(), e5);
					if (best.empty() || t > best_t) {
						best   = it->path();
						best_t = t;
					}
				}
			}
		}
		if (!best.empty()) {
			return best.string();
		}
	}
	for (const auto& p: c) {
		std::error_code e2;
		if (fs::is_regular_file(p, e2)) {
			return p.string();
		}
	}
	if (log) {
		LM_LOG("%s not found. Put it (or a LeonidaLoader_*.elf) in ~/.config/KytyPS5-Beta/mods/ or next to your .AppImage. Looked in:", kMenuName);
		for (const auto& p: c) {
			LM_LOG("  %s", p.string().c_str());
		}
	}
	return {};
}

void Put64(uint64_t addr, uint64_t v) { __atomic_store_n(reinterpret_cast<uint64_t*>(addr), v, __ATOMIC_SEQ_CST); }
uint64_t Get64(uint64_t addr) { return __atomic_load_n(reinterpret_cast<uint64_t*>(addr), __ATOMIC_SEQ_CST); }

// ---- Version-independent helpers (kept free of emulator types so they can be unit-tested on their own) ----------------
// BEGIN-PORTABLE
struct FoundLayout {
	uint64_t chain[3] = {0, 0, 0}, ours[3] = {0, 0, 0};
	uint64_t flag = 0, impA = 0, impB = 0, tramp = 0, open = 0, entry = 0, guard = 0;
};

// Locates everything the loader has to know about the menu by looking for the code that uses it. Returns an empty string
// on success or a short description of what was not found. img is the menu image (vaddr-indexed), text the size of its
// code segment, span the size of the whole image.
std::string DetectLayoutImpl(const uint8_t* img, uint64_t text, uint64_t span, FoundLayout* o) {
	const auto find = [&](const char* hex, uint64_t from, uint64_t to, int need_zero_at = -1) -> int64_t {
		uint8_t pat[32];
		size_t  n = 0;
		for (const char* h = hex; h[0] != '\0' && h[1] != '\0'; h += 2) {
			pat[n++] = static_cast<uint8_t>(std::strtoul(std::string(h, 2).c_str(), nullptr, 16));
		}
		for (uint64_t i = from; i + n <= to && i + n <= span; i++) {
			if (std::memcmp(img + i, pat, n) == 0 && (need_zero_at < 0 || img[i + static_cast<uint64_t>(need_zero_at)] == 0)) {
				return static_cast<int64_t>(i);
			}
		}
		return -1;
	};
	const auto target = [&](int64_t p, int opoff, int ilen) -> uint64_t {
		int32_t d;
		std::memcpy(&d, img + p + opoff, 4);
		return static_cast<uint64_t>(p + ilen + d);
	};

	// thread check + script entry
	const int64_t g = find("4883bb80feffff000f95c0", 0, text);
	if (g < 0) {
		return "thread check";
	}
	int64_t e = g;
	while (e > 0 && g - e < 0x200 && std::memcmp(img + e, "\x55\x48\x89\xe5", 4) != 0) {
		e--;
	}
	if (std::memcmp(img + e, "\x55\x48\x89\xe5", 4) != 0) {
		return "script entry";
	}
	o->guard = static_cast<uint64_t>(g);
	o->entry = static_cast<uint64_t>(e);

	// the slot that holds the pointer to the loader's state block
	const int64_t f = find("48833d", static_cast<uint64_t>(e) + 0x40, static_cast<uint64_t>(e) + 0x140, 7);
	if (f < 0) {
		return "state-block slot";
	}
	o->flag = target(f, 3, 8);

	// the slot where the entry stores its trampoline page, and the "menu open" dword after it
	const int64_t t = find("4c8935", static_cast<uint64_t>(e), static_cast<uint64_t>(e) + 0x200);
	if (t < 0) {
		return "trampoline slot";
	}
	o->tramp = target(t, 3, 7);
	const int64_t op = find("833d", static_cast<uint64_t>(t), static_cast<uint64_t>(t) + 0x80, 6);
	o->open          = op >= 0 ? target(op, 2, 7) : 0;

	// the three pointer-slot hooks: the code that installs them loads the game's slot, then the menu's chain slot, and
	// passes the menu's hook function in rdx
	static const char* kAnchor[3] = {"488bb080a73e0a488b0d",      // hook 1: slot 0xa7ea780 (mov rsi,[rax+0xa3ea780])
	                                 "488b3425a0f57d0a488b0d",     // hook 2: slot 0xa7df5a0
	                                 "488b3425f0af6c0a488b0d"};    // hook 3: slot 0xa6caff0
	static const size_t kAnchorLen[3] = {7, 8, 8};
	for (int i = 0; i < 3; i++) {
		const int64_t p = find(kAnchor[i], 0, text);
		if (p < 0) {
			return std::string("hook ") + std::to_string(i + 1) + " installer";
		}
		const uint64_t mc  = static_cast<uint64_t>(p) + kAnchorLen[i];
		o->chain[i]        = target(static_cast<int64_t>(mc), 3, 7);
		const int64_t end  = find("31c0e8", mc, mc + 0x40); // xor eax,eax ; call log
		if (end < 0) {
			return std::string("hook ") + std::to_string(i + 1) + " block end";
		}
		// start of this hook's block: just after the previous log call if there is one close by
		uint64_t lo = static_cast<uint64_t>(p) - 0x10;
		for (uint64_t q = static_cast<uint64_t>(p) - 0x30; q < static_cast<uint64_t>(p); q++) {
			if (std::memcmp(img + q, "\x31\xc0\xe8", 3) == 0) {
				lo = q + 4;
			}
		}
		int64_t pick = -1;
		for (uint64_t q = lo; q < static_cast<uint64_t>(end); q++) {
			if (std::memcmp(img + q, "\x48\x8d\x15", 3) == 0 && target(static_cast<int64_t>(q), 3, 7) < text) {
				pick = static_cast<int64_t>(q);
				if (i != 0) {
					break;
				}
			}
		}
		if (pick < 0) {
			return std::string("hook ") + std::to_string(i + 1) + " function";
		}
		o->ours[i] = target(pick, 3, 7);
		if (o->chain[i] < text || o->chain[i] + 8 > span || o->ours[i] + 4 > text ||
		    std::memcmp(img + o->ours[i], "\x55\x48\x89\xe5", 4) != 0) {
			return std::string("hook ") + std::to_string(i + 1) + " values";
		}
	}

	// the two single imports: lea rax,[A]; movabs r14,imm64; mov rsi,[rax]; lea rax,[B]; mov rdx,[rax]
	for (uint64_t i = 0; i + 30 <= text; i++) {
		if (std::memcmp(img + i, "\x48\x8d\x05", 3) == 0 && std::memcmp(img + i + 7, "\x49\xbe", 2) == 0 &&
		    std::memcmp(img + i + 17, "\x48\x8b\x30\x48\x8d\x05", 6) == 0 && std::memcmp(img + i + 27, "\x48\x8b\x10", 3) == 0) {
			o->impA = target(static_cast<int64_t>(i), 3, 7);
			o->impB = target(static_cast<int64_t>(i + 20), 3, 7);
			break;
		}
	}
	if (o->impA == 0 || o->impB == 0) {
		return "import slots";
	}
	if (o->flag + 8 > span || o->tramp + 8 > span || o->impB + 8 > span) {
		return "slot values";
	}
	return {};
}

// Finds the menu ELF and its data files inside a LeonidaLoader_*.elf. Layout (same in v0.5b and v0.6): the loader's own ELF,
// then the menu ELF (a second, valid ELF64 header), then 16-byte aligned: anims ("LAN1"), data ("LDT1", size in its header),
// spawn ("LSP1", size at +8) and, from v0.6, "LHM1" (size at +8).
struct LoaderParts {
	std::vector<uint8_t> menu;
	std::vector<uint8_t> files[4]; // anims, data, spawn, lhm
};

bool ExtractLoaderImpl(const std::vector<uint8_t>& f, LoaderParts* out, std::string* why) {
	const auto u32 = [&](uint64_t o) {
		uint32_t v = 0;
		if (o + 4 <= f.size()) {
			std::memcpy(&v, f.data() + o, 4);
		}
		return v;
	};
	uint64_t menu_off = 0, menu_len = 0;
	for (uint64_t o = 16; o + 64 <= f.size(); o++) {
		if (std::memcmp(f.data() + o, "\x7f" "ELF\x02\x01\x01", 7) != 0) {
			continue;
		}
		uint16_t type, mach, phent, phnum, shent, shnum;
		uint64_t shoff;
		std::memcpy(&type, f.data() + o + 16, 2);
		std::memcpy(&mach, f.data() + o + 18, 2);
		std::memcpy(&shoff, f.data() + o + 40, 8);
		std::memcpy(&phent, f.data() + o + 54, 2);
		std::memcpy(&phnum, f.data() + o + 56, 2);
		std::memcpy(&shent, f.data() + o + 58, 2);
		std::memcpy(&shnum, f.data() + o + 60, 2);
		if (type != 3 || mach != 62 || phent != 56 || phnum == 0 || phnum > 16 || shent != 64 || shnum == 0 || shoff < 64) {
			continue;
		}
		const uint64_t len = shoff + static_cast<uint64_t>(shent) * shnum;
		if (o + len > f.size() || len < 0x10000) {
			continue;
		}
		menu_off = o;
		menu_len = len;
		break;
	}
	if (menu_len == 0) {
		*why = "no embedded menu ELF found";
		return false;
	}
	out->menu.assign(f.begin() + static_cast<std::ptrdiff_t>(menu_off), f.begin() + static_cast<std::ptrdiff_t>(menu_off + menu_len));

	const uint64_t anims = (menu_off + menu_len + 15) & ~15ull;
	if (std::memcmp(f.data() + anims, "LAN1", 4) != 0) {
		*why = "anims blob (LAN1) not found after the menu";
		return false;
	}
	uint64_t data = 0;
	for (uint64_t o = anims + 16; o + 16 <= f.size(); o += 16) {
		if (std::memcmp(f.data() + o, "LDT1", 4) == 0 && u32(o + 12) == 0x200 && u32(o + 4) >= 0x1000 && o + u32(o + 4) <= f.size()) {
			data = o;
			break;
		}
	}
	if (data == 0) {
		*why = "data blob (LDT1) not found";
		return false;
	}
	uint64_t alen = data - anims;
	for (int i = 0; i < 15 && alen > 0 && f[anims + alen - 1] == 0; i++) {
		alen--; // alignment padding after the anims blob
	}
	out->files[0].assign(f.begin() + static_cast<std::ptrdiff_t>(anims), f.begin() + static_cast<std::ptrdiff_t>(anims + alen));
	const uint64_t dlen = u32(data + 4);
	out->files[1].assign(f.begin() + static_cast<std::ptrdiff_t>(data), f.begin() + static_cast<std::ptrdiff_t>(data + dlen));
	uint64_t       pos  = (data + dlen + 15) & ~15ull;
	static const char* kMagic[2] = {"LSP1", "LHM1"};
	for (int i = 0; i < 2; i++) {
		if (pos + 16 > f.size() || std::memcmp(f.data() + pos, kMagic[i], 4) != 0) {
			if (i == 0) {
				*why = "spawn blob (LSP1) not found";
				return false;
			}
			break; // older loaders have no LHM1 blob
		}
		const uint64_t len = u32(pos + 8);
		if (len == 0 || pos + len > f.size()) {
			*why = "bad blob size";
			return false;
		}
		out->files[2 + i].assign(f.begin() + static_cast<std::ptrdiff_t>(pos), f.begin() + static_cast<std::ptrdiff_t>(pos + len));
		pos = (pos + len + 15) & ~15ull;
	}
	return true;
}
// END-PORTABLE

// ---- Host-loader probe (KYTY_LEONIDA_PROBE_LOADER=1): lists what the Leonida loader ELF imports and whether Kyty has it ----
// BEGIN-PROBE
struct Sha1 {
	uint32_t h[5] = {0x67452301u, 0xEFCDAB89u, 0x98BADCFEu, 0x10325476u, 0xC3D2E1F0u};
	uint64_t len  = 0;
	uint8_t  buf[64];
	size_t   n = 0;
	static uint32_t rol(uint32_t v, int s) { return (v << s) | (v >> (32 - s)); }
	void block(const uint8_t* p) {
		uint32_t w[80];
		for (int i = 0; i < 16; i++) {
			w[i] = (uint32_t(p[i * 4]) << 24) | (uint32_t(p[i * 4 + 1]) << 16) | (uint32_t(p[i * 4 + 2]) << 8) | p[i * 4 + 3];
		}
		for (int i = 16; i < 80; i++) {
			w[i] = rol(w[i - 3] ^ w[i - 8] ^ w[i - 14] ^ w[i - 16], 1);
		}
		uint32_t a = h[0], b = h[1], c = h[2], d = h[3], e = h[4];
		for (int i = 0; i < 80; i++) {
			uint32_t f, k;
			if (i < 20) {
				f = (b & c) | (~b & d);
				k = 0x5A827999u;
			} else if (i < 40) {
				f = b ^ c ^ d;
				k = 0x6ED9EBA1u;
			} else if (i < 60) {
				f = (b & c) | (b & d) | (c & d);
				k = 0x8F1BBCDCu;
			} else {
				f = b ^ c ^ d;
				k = 0xCA62C1D6u;
			}
			const uint32_t t = rol(a, 5) + f + e + k + w[i];
			e = d;
			d = c;
			c = rol(b, 30);
			b = a;
			a = t;
		}
		h[0] += a;
		h[1] += b;
		h[2] += c;
		h[3] += d;
		h[4] += e;
	}
	void add(const uint8_t* p, size_t m) {
		len += m;
		while (m > 0) {
			const size_t t = std::min(m, sizeof(buf) - n);
			std::memcpy(buf + n, p, t);
			n += t;
			p += t;
			m -= t;
			if (n == 64) {
				block(buf);
				n = 0;
			}
		}
	}
	void finish(uint8_t out[20]) {
		const uint64_t bits = len * 8;
		const uint8_t  one  = 0x80, zero = 0;
		add(&one, 1);
		while (n != 56) {
			add(&zero, 1);
		}
		uint8_t l[8];
		for (int i = 0; i < 8; i++) {
			l[i] = static_cast<uint8_t>(bits >> (56 - 8 * i));
		}
		add(l, 8);
		for (int i = 0; i < 5; i++) {
			out[i * 4]     = static_cast<uint8_t>(h[i] >> 24);
			out[i * 4 + 1] = static_cast<uint8_t>(h[i] >> 16);
			out[i * 4 + 2] = static_cast<uint8_t>(h[i] >> 8);
			out[i * 4 + 3] = static_cast<uint8_t>(h[i]);
		}
	}
};

// The 11-character NID of a console function name: base64 of the first 8 bytes of SHA-1(name + fixed suffix), reversed, with '/' as '-'.
std::string NidOfName(const std::string& name) {
	static const uint8_t kSuffix[16] = {0x51, 0x8D, 0x64, 0xA6, 0x35, 0xDE, 0xD8, 0xC1, 0xE6, 0xB0, 0x39, 0xB1, 0xC3, 0xE5, 0x52, 0x30};
	Sha1                 s;
	s.add(reinterpret_cast<const uint8_t*>(name.data()), name.size());
	s.add(kSuffix, sizeof(kSuffix));
	uint8_t d[20];
	s.finish(d);
	static const char* kB64 = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789+-";
	std::string        out;
	uint64_t           v = 0;
	for (int i = 7; i >= 0; i--) { // the first eight bytes, reversed
		v = (v << 8) | d[i];
	}
	for (int k = 0; k < 10; k++) { // ten full 6-bit groups, then the last 4 bits padded with zeros
		out.push_back(kB64[(v >> (58 - 6 * k)) & 0x3f]);
	}
	out.push_back(kB64[(v & 0xf) << 2]);
	return out;
}

// The names of the undefined dynamic symbols of an ELF64 (section headers are used; the file must have them) and its
// DT_NEEDED libraries.
bool ReadUndefinedSymbols(const std::vector<uint8_t>& f, std::vector<std::string>* und, std::vector<std::string>* needed) {
	if (f.size() < sizeof(Ehdr)) {
		return false;
	}
	Ehdr eh {};
	std::memcpy(&eh, f.data(), sizeof(eh));
	if (eh.shentsize != 64 || eh.shoff + uint64_t(eh.shnum) * 64 > f.size()) {
		return false;
	}
	struct Shdr {
		uint32_t name, type;
		uint64_t flags, addr, offset, size;
		uint32_t link, info;
		uint64_t align, entsize;
	};
	std::vector<Shdr> sh(eh.shnum);
	std::memcpy(sh.data(), f.data() + eh.shoff, sh.size() * sizeof(Shdr));
	for (const auto& s: sh) {
		if (s.type == 11 /*SHT_DYNSYM*/ && s.link < sh.size()) {
			const auto& str = sh[s.link];
			for (uint64_t i = 1; (i + 1) * 24 <= s.size; i++) {
				const uint8_t* e = f.data() + s.offset + i * 24;
				uint32_t       nm;
				uint16_t       shndx;
				std::memcpy(&nm, e, 4);
				std::memcpy(&shndx, e + 6, 2);
				if (shndx == 0 && nm != 0 && str.offset + nm < f.size()) {
					und->push_back(reinterpret_cast<const char*>(f.data() + str.offset + nm));
				}
			}
		} else if (s.type == 6 /*SHT_DYNAMIC*/ && s.link < sh.size()) {
			const auto& str = sh[s.link];
			for (uint64_t i = 0; (i + 1) * 16 <= s.size; i++) {
				int64_t  tag;
				uint64_t val;
				std::memcpy(&tag, f.data() + s.offset + i * 16, 8);
				std::memcpy(&val, f.data() + s.offset + i * 16 + 8, 8);
				if (tag == 1 /*DT_NEEDED*/ && str.offset + val < f.size()) {
					needed->push_back(reinterpret_cast<const char*>(f.data() + str.offset + val));
				}
			}
		}
	}
	return true;
}
// END-PROBE

// Reports what the Leonida loader ELF imports and how much of it Kyty could resolve by NID. Only a read-only report: nothing is loaded or run.
void ProbeLoaderImports(const std::vector<uint8_t>& file, SymbolDatabase* symbols) {
	std::vector<std::string> und, needed;
	if (!ReadUndefinedSymbols(file, &und, &needed)) {
		LM_LOG("probe: the loader file has no readable dynamic symbol table");
		return;
	}
	for (const auto& n: needed) {
		LM_LOG("probe: needs library %s", n.c_str());
	}
	std::vector<std::string> missing;
	size_t                   found = 0;
	for (const auto& name: und) {
		const std::string nid = NidOfName(name);
		bool              ok  = false;
		if (symbols != nullptr) {
			ok = symbols->FindByNid(nid, SymbolType::Func) != nullptr || symbols->FindByNid(nid, SymbolType::Object) != nullptr ||
			     symbols->FindByName(name, SymbolType::Func) != nullptr;
		}
		if (ok) {
			found++;
		} else {
			missing.push_back(name + " (" + nid + ")");
		}
	}
	LM_LOG("probe: %zu undefined symbols, %zu known to Kyty, %zu not", und.size(), found, missing.size());
	std::string line;
	for (const auto& m: missing) {
		if (line.size() + m.size() > 180) {
			LM_LOG("probe: missing: %s", line.c_str());
			line.clear();
		}
		line += (line.empty() ? "" : ", ") + m;
	}
	if (!line.empty()) {
		LM_LOG("probe: missing: %s", line.c_str());
	}
}


// ---- Host a plain (non-console-format) ELF payload: map it, relocate it, resolve its imports by name; nothing is started ----
// EXPERIMENT (KYTY_LEONIDA_HOST_LOADER=<elf>): the real Leonida loader is a normal FreeBSD-ABI ELF, so it is not accepted by the
// console-module loader above. Imports are resolved from Kyty's own library tables (by NID), then from the host C/math library
// (guest and host share the System V calling convention), and whatever is left goes to a stub that logs the call.

// ---- Shims for the few console/BSD calls the real Leonida loader needs that Kyty has no table entry for ----
int   g_shim_isthreaded = 1;
FILE* g_shim_stderrp    = stderr;

KYTY_SYSV_ABI int ShimSysctl(const int* mib, uint32_t namelen, void* /*old*/, size_t* /*oldlen*/, const void* /*nw*/, size_t /*nlen*/) {
	static int n = 0;
	if (n++ < 40 && mib != nullptr) {
		LM_LOG("host: sysctl mib[%u] = %d %d %d %d -> refused", namelen, namelen > 0 ? mib[0] : 0, namelen > 1 ? mib[1] : 0, namelen > 2 ? mib[2] : 0,
		       namelen > 3 ? mib[3] : 0);
	}
	return -1;
}
KYTY_SYSV_ABI int ShimSysctlbyname(const char* name, void* /*old*/, size_t* /*oldlen*/, const void* /*nw*/, size_t /*nlen*/) {
	static int n = 0;
	if (n++ < 40) {
		LM_LOG("host: sysctlbyname %s -> refused", name != nullptr ? name : "(null)");
	}
	return -1;
}
KYTY_SYSV_ABI int ShimNotify(int /*device*/, const uint8_t* req, uint64_t /*size*/, int /*blocking*/) {
	char text[96] = {};
	if (req != nullptr) {
		std::strncpy(text, reinterpret_cast<const char*>(req) + 0x2d, sizeof(text) - 1);
	}
	LM_LOG("host: on-screen notification: %s", text);
	return 0;
}
KYTY_SYSV_ABI int ShimInetPton(int af, const char* src, void* dst) { return inet_pton(af == 28 ? AF_INET6 : af, src, dst); }
KYTY_SYSV_ABI int ShimInetAton(const char* s, void* dst) { return inet_aton(s, reinterpret_cast<in_addr*>(dst)); }
KYTY_SYSV_ABI const char* ShimInetNtoa(uint32_t addr) {
	in_addr a {};
	a.s_addr = addr;
	return inet_ntoa(a);
}
KYTY_SYSV_ABI void* ShimLocaltimeS(const time_t* t, struct tm* out) { return localtime_r(t, out); }
KYTY_SYSV_ABI int ShimIsfinite(double v) { return std::isfinite(v) ? 1 : 0; }
KYTY_SYSV_ABI int ShimIsfinitef(float v) { return std::isfinite(v) ? 1 : 0; }
KYTY_SYSV_ABI int ShimIsnormalf(float v) { return std::isnormal(v) ? 1 : 0; }
KYTY_SYSV_ABI int ShimFpclassifyd(double v) { // FreeBSD values
	switch (std::fpclassify(v)) {
		case FP_NAN: return 0x02;
		case FP_INFINITE: return 0x01;
		case FP_ZERO: return 0x10;
		case FP_SUBNORMAL: return 0x08;
		default: return 0x04;
	}
}
KYTY_SYSV_ABI int ShimIoctl(int fd, unsigned long req, void* arg) {
	if (req == 0x8004667eul) { // FreeBSD FIONBIO
		return ioctl(fd, FIONBIO, arg);
	}
	LM_LOG("host: ioctl(%d, 0x%lx) not supported", fd, req);
	return -1;
}


SymbolDatabase* g_host_symbols = nullptr;
uint64_t        ShimFor(const std::string& n);

// ---- The console environment the real loader expects (payload start-up block, raw system calls, kernel pipes) ----
// The loader finds a raw "syscall" instruction at getpid()+10 and calls it with BSD system call numbers. Here getpid() is a small
// stub of ours whose byte +10 enters HostSyscall instead, so nothing reaches the real Linux kernel.
int      g_rw_fds[4]    = {-1, -1, -1, -1}; // rwpipe[2], rwpair[2]: plain pipes, the loader's "kernel" access has no kernel behind it
uint64_t g_syscall_stub = 0;
uint64_t g_fake_fw      = 0x0900; // firmware version reported to the loader (major.minor, BCD)

KYTY_SYSV_ABI uint64_t HostSyscall(uint64_t a1, uint64_t a2, uint64_t a3, uint64_t a4, uint64_t a5, uint64_t a6, uint64_t num) {
	static int logged = 0;
	if (logged++ < 150) {
		LM_LOG("host: syscall %llu (0x%llx) args 0x%llx 0x%llx 0x%llx 0x%llx", static_cast<unsigned long long>(num), static_cast<unsigned long long>(num),
		       static_cast<unsigned long long>(a1), static_cast<unsigned long long>(a2), static_cast<unsigned long long>(a3), static_cast<unsigned long long>(a4));
	}
	(void)a5;
	(void)a6;
	switch (num) {
		case 20: return static_cast<uint64_t>(getpid());
		case 0x289: { // the loader asks for a record whose word at +0x16 holds the system software version
			static uint8_t rec[0x100] = {};
			std::memcpy(rec + 0x16, &g_fake_fw, 2);
			if (a3 != 0) {
				*reinterpret_cast<uint64_t*>(a3) = reinterpret_cast<uint64_t>(rec);
			}
			return 0;
		}
		default: return static_cast<uint64_t>(-1);
	}
}

uint64_t MakeSyscallStub() {
	const uint64_t page = Libs::LibKernel::Memory::AllocateRuntimeMemory(0, 0x1000, Common::VirtualMemory::Mode::ExecuteReadWrite, "leonida_host_sys");
	if (page == 0) {
		return 0;
	}
	uint8_t* c = reinterpret_cast<uint8_t*>(page);
	const uint8_t head[] = {0x48, 0xc7, 0xc0, 0x14, 0x00, 0x00, 0x00, // mov rax, 20 (getpid)
	                        0x49, 0x89, 0xca,                         // mov r10, rcx
	                        0x4c, 0x89, 0xd1,                         // +10: mov rcx, r10
	                        0x50,                                     // push rax (7th argument: the call number)
	                        0x48, 0xb8};                              // mov rax, imm64
	std::memcpy(c, head, sizeof(head));
	const uint64_t target = reinterpret_cast<uint64_t>(HostSyscall);
	std::memcpy(c + sizeof(head), &target, 8);
	const uint8_t tail[] = {0xff, 0xd0, 0x48, 0x83, 0xc4, 0x08, 0xc3}; // call rax; add rsp, 8; ret
	std::memcpy(c + sizeof(head) + 8, tail, sizeof(tail));
	return page;
}

template <class F>
F RealImport(const char* name) {
	if (g_host_symbols == nullptr) {
		return nullptr;
	}
	const SymbolRecord* sr = g_host_symbols->FindByNid(NidOfName(name), SymbolType::Func);
	return sr != nullptr ? reinterpret_cast<F>(sr->vaddr) : nullptr;
}
bool IsRwFd(int fd) { return fd >= 0 && (fd == g_rw_fds[0] || fd == g_rw_fds[1] || fd == g_rw_fds[2] || fd == g_rw_fds[3]); }

KYTY_SYSV_ABI int64_t ShimRead(int fd, void* buf, uint64_t n) {
	if (IsRwFd(fd)) {
		const int64_t r = ::read(fd, buf, n);
		static int    c = 0;
		if (c++ < 60) {
			LM_LOG("host: kernel-pipe read fd %d, %llu bytes -> %lld", fd, static_cast<unsigned long long>(n), static_cast<long long>(r));
		}
		return r;
	}
	static auto real = RealImport<int64_t(KYTY_SYSV_ABI*)(int, void*, uint64_t)>("read");
	return real != nullptr ? real(fd, buf, n) : -1;
}
KYTY_SYSV_ABI int64_t ShimWrite(int fd, const void* buf, uint64_t n) {
	if (IsRwFd(fd)) {
		const int64_t r = ::write(fd, buf, n);
		static int    c = 0;
		if (c++ < 60) {
			LM_LOG("host: kernel-pipe write fd %d, %llu bytes -> %lld", fd, static_cast<unsigned long long>(n), static_cast<long long>(r));
		}
		return r;
	}
	static auto real = RealImport<int64_t(KYTY_SYSV_ABI*)(int, const void*, uint64_t)>("write");
	return real != nullptr ? real(fd, buf, n) : -1;
}

// The payload-args "dlsym": int dlsym(int handle, const char* name, void** out). Names are looked up like the loader's own imports.
KYTY_SYSV_ABI int ShimPayloadDlsym(int handle, const char* name, void** out) {
	uint64_t v = 0;
	if (name != nullptr) {
		const std::string n = name;
		v                   = (n == "sceKernelDlsym") ? reinterpret_cast<uint64_t>(&ShimPayloadDlsym) : ShimFor(n);
		if (v == 0 && g_host_symbols != nullptr) {
			const std::string nid = NidOfName(n);
			const SymbolRecord* sr = g_host_symbols->FindByNid(nid, SymbolType::Func);
			if (sr == nullptr) {
				sr = g_host_symbols->FindByNid(nid, SymbolType::Object);
			}
			v = sr != nullptr ? sr->vaddr : 0;
		}
		if (v == 0) {
			v = reinterpret_cast<uint64_t>(dlsym(RTLD_DEFAULT, name));
		}
	}
	static int logged = 0;
	if (logged++ < 80) {
		LM_LOG("host: dlsym(%d, %s) -> %s", handle, name != nullptr ? name : "(null)", v != 0 ? "found" : "NOT FOUND");
	}
	if (v == 0 || out == nullptr) {
		return -1;
	}
	*out = reinterpret_cast<void*>(v);
	return 0;
}

// The console's debug service listens on port 744, which a normal Linux user cannot open: the loader's connect is pointed at
// 127.0.0.1:40744 instead (the observer below listens there).
constexpr uint16_t kDebugPortHost = 40744;
using ConnectFn                   = int(KYTY_SYSV_ABI*)(int, const void*, uint32_t);
KYTY_SYSV_ABI int ShimConnect(int fd, const void* sa, uint32_t len) {
	static ConnectFn real = nullptr;
	if (real == nullptr && g_host_symbols != nullptr) {
		const SymbolRecord* sr = g_host_symbols->FindByNid(NidOfName("connect"), SymbolType::Func);
		real                   = sr != nullptr ? reinterpret_cast<ConnectFn>(sr->vaddr) : nullptr;
	}
	uint8_t copy[128] = {};
	if (sa != nullptr && len >= 8 && len <= sizeof(copy)) {
		std::memcpy(copy, sa, len);
		if (copy[1] == 2 && copy[2] == 0x02 && copy[3] == 0xe8) { // AF_INET, port 744
			copy[2] = kDebugPortHost >> 8;
			copy[3] = kDebugPortHost & 0xff;
			LM_LOG("host: connect to the debug service (744) -> 127.0.0.1:%u", kDebugPortHost);
		}
		sa = copy;
	}
	return real != nullptr ? real(fd, sa, len) : -1;
}

uint64_t ShimFor(const std::string& n) {
	struct E {
		const char* name;
		uint64_t    addr;
	};
	const E table[] = {
	    {"sysctl", reinterpret_cast<uint64_t>(&ShimSysctl)},
	    {"sysctlbyname", reinterpret_cast<uint64_t>(&ShimSysctlbyname)},
	    {"sceKernelSendNotificationRequest", reinterpret_cast<uint64_t>(&ShimNotify)},
	    {"__inet_pton", reinterpret_cast<uint64_t>(&ShimInetPton)},
	    {"__inet_aton", reinterpret_cast<uint64_t>(&ShimInetAton)},
	    {"__inet_ntoa", reinterpret_cast<uint64_t>(&ShimInetNtoa)},
	    {"localtime_s", reinterpret_cast<uint64_t>(&ShimLocaltimeS)},
	    {"__isfinite", reinterpret_cast<uint64_t>(&ShimIsfinite)},
	    {"__isfinitef", reinterpret_cast<uint64_t>(&ShimIsfinitef)},
	    {"__isnormalf", reinterpret_cast<uint64_t>(&ShimIsnormalf)},
	    {"__fpclassifyd", reinterpret_cast<uint64_t>(&ShimFpclassifyd)},
	    {"ioctl", reinterpret_cast<uint64_t>(&ShimIoctl)},
	    {"connect", reinterpret_cast<uint64_t>(&ShimConnect)},
	    {"read", reinterpret_cast<uint64_t>(&ShimRead)},
	    {"write", reinterpret_cast<uint64_t>(&ShimWrite)},
	    {"getpid", g_syscall_stub},
	    {"__isthreaded", reinterpret_cast<uint64_t>(&g_shim_isthreaded)},
	    {"__stderrp", reinterpret_cast<uint64_t>(&g_shim_stderrp)},
	};
	for (const auto& e: table) {
		if (n == e.name) {
			return e.addr;
		}
	}
	return 0;
}

// Observe-only stand-in for the console debug service (ps5debug, port 744): accepts the loader's connection and logs what it sends.
void DebugServiceObserver() {
	const int ls = ::socket(AF_INET, SOCK_STREAM, 0);
	if (ls < 0) {
		LM_LOG("host: debug service: socket failed");
		return;
	}
	int one = 1;
	setsockopt(ls, SOL_SOCKET, SO_REUSEADDR, &one, sizeof(one));
	sockaddr_in a {};
	a.sin_family      = AF_INET;
	a.sin_port        = htons(kDebugPortHost);
	a.sin_addr.s_addr = htonl(INADDR_LOOPBACK);
	if (::bind(ls, reinterpret_cast<sockaddr*>(&a), sizeof(a)) != 0 || ::listen(ls, 4) != 0) {
		LM_LOG("host: debug service: cannot listen on 127.0.0.1:%u (port in use?)", kDebugPortHost);
		::close(ls);
		return;
	}
	LM_LOG("host: debug service (observe only) listening on 127.0.0.1:%u (the loader's port 744 is redirected here)", kDebugPortHost);
	int lines = 0;
	for (;;) {
		const int c = ::accept(ls, nullptr, nullptr);
		if (c < 0) {
			return;
		}
		LM_LOG("host: debug service: loader connected");
		uint8_t buf[512];
		for (;;) {
			const ssize_t n = ::recv(c, buf, sizeof(buf), 0);
			if (n <= 0) {
				break;
			}
			if (lines++ < 120) {
				char hex[3 * 48 + 1] = {};
				for (ssize_t i = 0; i < n && i < 48; i++) {
					std::snprintf(hex + i * 3, 4, "%02x ", buf[i]);
				}
				LM_LOG("host: debug service: %zd bytes: %s%s", n, hex, n > 48 ? "..." : "");
			}
		}
		LM_LOG("host: debug service: loader disconnected");
		::close(c);
	}
}
uint64_t g_host_unresolved_calls = 0;
std::vector<std::string> g_host_stub_names;

KYTY_SYSV_ABI uint64_t HostUnresolvedStub(uint64_t idx) {
	g_host_unresolved_calls++;
	static int logged = 0;
	if (logged < 64) {
		logged++;
		LM_LOG("host: call to unresolved import #%llu (%s)", static_cast<unsigned long long>(idx),
		       idx < g_host_stub_names.size() ? g_host_stub_names[idx].c_str() : "?");
	}
	return 0;
}

// A tiny thunk: mov edi, idx; mov rax, HostUnresolvedStub; jmp rax
uint64_t MakeHostStub(uint64_t idx, uint64_t* page, uint64_t* off) {
	constexpr uint64_t kPageSize = 0x10000;
	if (*page == 0 || *off + 32 > kPageSize) {
		*page = Libs::LibKernel::Memory::AllocateRuntimeMemory(0, kPageSize, Common::VirtualMemory::Mode::ExecuteReadWrite, "leonida_host_stubs");
		*off  = 0;
		if (*page == 0) {
			return 0;
		}
	}
	uint8_t* c = reinterpret_cast<uint8_t*>(*page + *off);
	*off += 32;
	const uint64_t target = reinterpret_cast<uint64_t>(HostUnresolvedStub);
	c[0]                  = 0xbf; // mov edi, imm32
	const uint32_t i32    = static_cast<uint32_t>(idx);
	std::memcpy(c + 1, &i32, 4);
	c[5] = 0x48;
	c[6] = 0xb8; // mov rax, imm64
	std::memcpy(c + 7, &target, 8);
	c[15] = 0xff;
	c[16] = 0xe0; // jmp rax
	return reinterpret_cast<uint64_t>(c);
}

void HostPlainElf(const char* path, SymbolDatabase* symbols) {
	g_host_symbols = symbols;
	g_syscall_stub = MakeSyscallStub();
	std::ifstream in(path, std::ios::binary);
	std::vector<uint8_t> f((std::istreambuf_iterator<char>(in)), std::istreambuf_iterator<char>());
	if (f.size() < sizeof(Ehdr)) {
		LM_LOG("host: cannot read %s", path);
		return;
	}
	Ehdr eh {};
	std::memcpy(&eh, f.data(), sizeof(eh));
	if (std::memcmp(eh.ident, "\x7f" "ELF", 4) != 0 || eh.ident[4] != 2 || eh.machine != 62 || eh.phoff + uint64_t(eh.phnum) * sizeof(Phdr) > f.size()) {
		LM_LOG("host: %s is not a 64-bit x86-64 ELF", path);
		return;
	}
	std::vector<Phdr> ph(eh.phnum);
	std::memcpy(ph.data(), f.data() + eh.phoff, ph.size() * sizeof(Phdr));
	uint64_t top = 0;
	for (const auto& p: ph) {
		if (p.type == PT_LOAD && p.vaddr + p.memsz > top) {
			top = p.vaddr + p.memsz;
		}
	}
	const uint64_t span = AlignUp(top, kPage);
	const uint64_t base = Libs::LibKernel::Memory::AllocateRuntimeMemory(0, span, Common::VirtualMemory::Mode::ExecuteReadWrite, "leonida_host");
	if (base == 0) {
		LM_LOG("host: no room for 0x%llx bytes", static_cast<unsigned long long>(span));
		return;
	}
	std::memset(reinterpret_cast<void*>(base), 0, span);
	for (const auto& p: ph) {
		if (p.type == PT_LOAD && p.offset + p.filesz <= f.size()) {
			std::memcpy(reinterpret_cast<void*>(base + p.vaddr), f.data() + p.offset, p.filesz);
		}
	}
	uint64_t rela = 0, relasz = 0, jmprel = 0, pltrelsz = 0, symtab = 0, strtab = 0;
	for (const auto& p: ph) {
		if (p.type != PT_DYNAMIC) {
			continue;
		}
		for (const auto* d = reinterpret_cast<const Dyn*>(base + p.vaddr); d->tag != 0; ++d) {
			switch (d->tag) {
				case 7: rela = d->val; break;
				case 8: relasz = d->val; break;
				case 23: jmprel = d->val; break;
				case 2: pltrelsz = d->val; break;
				case 6: symtab = d->val; break;
				case 5: strtab = d->val; break;
				default: break;
			}
		}
	}
	LM_LOG("host: mapped %s at 0x%llx, size 0x%llx, rela %llu, plt %llu", path, static_cast<unsigned long long>(base),
	       static_cast<unsigned long long>(span), static_cast<unsigned long long>(relasz / 24), static_cast<unsigned long long>(pltrelsz / 24));
	struct Sym {
		uint32_t name;
		uint8_t  info, other;
		uint16_t shndx;
		uint64_t value, size;
	};
	size_t   n_rel = 0, n_kyty = 0, n_host = 0, n_stub = 0, n_other = 0, n_shim = 0;
	uint64_t stub_page = 0, stub_off = 0;
	std::vector<std::string> stubbed;
	auto apply = [&](const Rela* r, uint64_t count) {
		for (uint64_t i = 0; i < count; i++) {
			const uint32_t type = static_cast<uint32_t>(r[i].info & 0xffffffffull);
			const uint32_t si   = static_cast<uint32_t>(r[i].info >> 32);
			const uint64_t at   = base + r[i].offset;
			if (type == 8) { // R_X86_64_RELATIVE
				Put64(at, base + static_cast<uint64_t>(r[i].addend));
				n_rel++;
			} else if (type == 1 || type == 6 || type == 7) { // 64, GLOB_DAT, JUMP_SLOT
				const auto* sy = reinterpret_cast<const Sym*>(base + symtab) + si;
				if (sy->shndx != 0) { // defined in the payload itself
					Put64(at, base + sy->value + (type == 1 ? static_cast<uint64_t>(r[i].addend) : 0));
					n_rel++;
					continue;
				}
				const std::string name = reinterpret_cast<const char*>(base + strtab + sy->name);
				uint64_t          v    = ShimFor(name);
				if (v != 0) {
					n_shim++;
				}
				if (v == 0 && symbols != nullptr) {
					const std::string nid = NidOfName(name);
					const SymbolRecord* sr = symbols->FindByNid(nid, SymbolType::Func);
					if (sr == nullptr) {
						sr = symbols->FindByNid(nid, SymbolType::Object);
					}
					if (sr != nullptr) {
						v = sr->vaddr;
						n_kyty++;
					}
				}
				if (v == 0) {
					void* h = dlsym(RTLD_DEFAULT, name.c_str());
					if (h != nullptr) {
						v = reinterpret_cast<uint64_t>(h);
						n_host++;
					}
				}
				if (v == 0) {
					g_host_stub_names.push_back(name);
					v = MakeHostStub(g_host_stub_names.size() - 1, &stub_page, &stub_off);
					stubbed.push_back(name);
					n_stub++;
				}
				Put64(at, v + (type == 1 ? static_cast<uint64_t>(r[i].addend) : 0));
			} else {
				n_other++;
			}
		}
	};
	if (rela != 0) {
		apply(reinterpret_cast<const Rela*>(base + rela), relasz / sizeof(Rela));
	}
	if (jmprel != 0) {
		apply(reinterpret_cast<const Rela*>(base + jmprel), pltrelsz / sizeof(Rela));
	}
	LM_LOG("host: relocations: %zu relative/local, %zu from Kyty's tables, %zu from the host C library, %zu shims, %zu unresolved (stubbed), %zu other types",
	       n_rel, n_kyty, n_host, n_shim, n_stub, n_other);
	std::string line;
	for (const auto& m: stubbed) {
		if (line.size() + m.size() > 170) {
			LM_LOG("host: unresolved: %s", line.c_str());
			line.clear();
		}
		line += (line.empty() ? "" : ", ") + m;
	}
	if (!line.empty()) {
		LM_LOG("host: unresolved: %s", line.c_str());
	}
	if (EnvU64("KYTY_LEONIDA_HOST_START", 0) == 0) {
		LM_LOG("host: not started (set KYTY_LEONIDA_HOST_START=1 to run it)");
		return;
	}
	// The payload entry takes one argument: a pointer to the payload-args block (first field: a dlsym-like lookup; left empty here).
	static uint64_t args[64] = {};
	static int      payload_out = 0;
	static int      rwpipe[2], rwpair[2];
	if (::pipe(rwpipe) != 0 || ::pipe(rwpair) != 0) {
		LM_LOG("host: cannot create the kernel-access pipes");
		return;
	}
	g_rw_fds[0] = rwpipe[0];
	g_rw_fds[1] = rwpipe[1];
	g_rw_fds[2] = rwpair[0];
	g_rw_fds[3] = rwpair[1];
	for (int fd: g_rw_fds) {
		fcntl(fd, F_SETFL, fcntl(fd, F_GETFL) | O_NONBLOCK); // a read with nothing behind it fails instead of hanging
	}
	const uint64_t arena = Libs::LibKernel::Memory::AllocateRuntimeMemory(0, 0x400000, Common::VirtualMemory::Mode::ReadWrite, "leonida_host_kernel");
	if (arena == 0) {
		LM_LOG("host: no room for the stand-in kernel arena");
		return;
	}
	std::memset(reinterpret_cast<void*>(arena), 0, 0x400000);
	args[0] = reinterpret_cast<uint64_t>(&ShimPayloadDlsym); // dlsym
	args[1] = reinterpret_cast<uint64_t>(rwpipe);            // rwpipe
	args[2] = reinterpret_cast<uint64_t>(rwpair);            // rwpair
	args[3] = arena + 0x1000;                                // kpipe_addr: inside a zeroed stand-in arena
	args[4] = arena + 0x200000;                              // kdata_base: the same
	args[5] = reinterpret_cast<uint64_t>(&payload_out);      // payloadout
	LM_LOG("host: start-up block: rwpipe %d/%d, rwpair %d/%d, kpipe 0x%llx, kdata 0x%llx, reported firmware 0x%llx", rwpipe[0], rwpipe[1], rwpair[0], rwpair[1],
	       static_cast<unsigned long long>(args[3]), static_cast<unsigned long long>(args[4]), static_cast<unsigned long long>(g_fake_fw));
	std::thread(DebugServiceObserver).detach();
	std::this_thread::sleep_for(std::chrono::milliseconds(300));
	Libs::LibKernel::Pthread th = nullptr;
	const int rc = Libs::LibKernel::PthreadCreate(&th, nullptr, reinterpret_cast<Libs::LibKernel::pthread_entry_func_t>(base + eh.entry), args, "leonida_host_loader");
	LM_LOG("host: started the loader entry 0x%llx on a guest thread (rc %d)", static_cast<unsigned long long>(base + eh.entry), rc);
}

bool MapImage(const std::vector<uint8_t>& f) {
	g_sealed = std::search(f.begin(), f.end(), std::begin(".leonida_seal"), std::end(".leonida_seal") - 1) != f.end();
	if (f.size() < sizeof(Ehdr)) {
		LM_LOG("menu file too small");
		return false;
	}
	Ehdr eh {};
	std::memcpy(&eh, f.data(), sizeof(eh));
	if (std::memcmp(eh.ident, "\x7f" "ELF", 4) != 0 || eh.ident[4] != 2 || eh.machine != 62) {
		LM_LOG("menu file is not an x86-64 ELF64");
		return false;
	}
	if (eh.phoff + static_cast<uint64_t>(eh.phnum) * sizeof(Phdr) > f.size()) {
		LM_LOG("bad program headers");
		return false;
	}
	std::vector<Phdr> ph(eh.phnum);
	std::memcpy(ph.data(), f.data() + eh.phoff, ph.size() * sizeof(Phdr));

	uint64_t top = 0, text = 0;
	for (const auto& p: ph) {
		if (p.type == PT_LOAD && p.vaddr + p.memsz > top) {
			top = p.vaddr + p.memsz;
		}
		if (p.type == PT_LOAD && (p.flags & 1) != 0 && text == 0) {
			text = p.vaddr + p.memsz;
		}
	}
	const uint64_t span = AlignUp(top + 0x100, kPage); // room for one private dword after the menu's .bss
	g_span              = span;
	g_text              = text;
	LM_LOG("menu image span 0x%llx", static_cast<unsigned long long>(span));

	const uint64_t got = Libs::LibKernel::Memory::AllocateRuntimeMemory(
	    kMenuBase, span, Common::VirtualMemory::Mode::ExecuteReadWrite, "leonida_menu", true);
	if (got != kMenuBase) {
		LM_LOG("could not map menu at 0x%llx (got 0x%llx)", static_cast<unsigned long long>(kMenuBase),
		       static_cast<unsigned long long>(got));
		return false;
	}
	std::memset(reinterpret_cast<void*>(kMenuBase), 0, span);

	for (const auto& p: ph) {
		if (p.type != PT_LOAD) {
			continue;
		}
		if (p.offset + p.filesz > f.size()) {
			LM_LOG("segment outside file");
			return false;
		}
		std::memcpy(reinterpret_cast<void*>(kMenuBase + p.vaddr), f.data() + p.offset, p.filesz);
	}

	uint64_t rela = 0, relasz = 0, relr = 0, relrsz = 0;
	for (const auto& p: ph) {
		if (p.type != PT_DYNAMIC) {
			continue;
		}
		const auto* d = reinterpret_cast<const Dyn*>(kMenuBase + p.vaddr);
		for (; d->tag != 0; ++d) {
			if (d->tag == DT_RELA) rela = d->val;
			if (d->tag == DT_RELASZ) relasz = d->val;
			if (d->tag == DT_RELR) relr = d->val;
			if (d->tag == DT_RELRSZ) relrsz = d->val;
		}
	}

	uint64_t n_rela = 0, n_relr = 0;
	if (rela != 0) {
		const auto* r = reinterpret_cast<const Rela*>(kMenuBase + rela);
		for (uint64_t i = 0; i < relasz / sizeof(Rela); i++) {
			if ((r[i].info & 0xffffffffull) == 8) { // R_X86_64_RELATIVE
				Put64(kMenuBase + r[i].offset, kMenuBase + static_cast<uint64_t>(r[i].addend));
				n_rela++;
			}
		}
	}
	if (relr != 0) {
		const auto* r     = reinterpret_cast<const uint64_t*>(kMenuBase + relr);
		uint64_t    where = 0;
		for (uint64_t i = 0; i < relrsz / 8; i++) {
			const uint64_t e = r[i];
			if ((e & 1) == 0) {
				Put64(kMenuBase + e, Get64(kMenuBase + e) + kMenuBase);
				where = e + 8;
				n_relr++;
			} else {
				uint64_t bits = e >> 1;
				for (uint64_t b = 0; bits != 0; b++, bits >>= 1) {
					if ((bits & 1) != 0) {
						const uint64_t a = kMenuBase + where + b * 8;
						Put64(a, Get64(a) + kMenuBase);
						n_relr++;
					}
				}
				where += 63 * 8;
			}
		}
	}
	LM_LOG("mapped menu at 0x%llx, applied %llu RELA + %llu RELR relocations",
	       static_cast<unsigned long long>(kMenuBase), static_cast<unsigned long long>(n_rela),
	       static_cast<unsigned long long>(n_relr));
	return true;
}

uint64_t ResolveNid(SymbolDatabase* db, const char* nid) {
	const SymbolRecord* r = (db != nullptr) ? db->FindByNid(nid, SymbolType::Func) : nullptr;
	LM_LOG("import %s -> 0x%llx%s", nid, static_cast<unsigned long long>(r != nullptr ? r->vaddr : 0),
	       r != nullptr ? "" : "  (NOT FOUND in Kyty's symbol database)");
	return r != nullptr ? r->vaddr : 0;
}

uint64_t g_installed[3] = {0, 0, 0}; // what each hook slot was set to
uint64_t g_cave = 0, g_site = 0;   // script-hook stub page and patched call site
uint8_t  g_patch[5] = {}, g_old5[5] = {};
uint64_t g_pad_next        = 0;         // the menu's pad hook, called by the observer below
uint64_t g_block = 0; // the 0x220-byte state block the menu reads through the pointer at menu+0x9fcc8

uint64_t Alloc(uint64_t size, const char* name) {
	const uint64_t a = Libs::LibKernel::Memory::AllocateRuntimeMemory(0, size, Common::VirtualMemory::Mode::ReadWrite, name);
	if (a != 0) {
		std::memset(reinterpret_cast<void*>(a), 0, size);
	}
	return a;
}

// Fault-safe read of guest memory (the game's data can hold stale pointers while it loads).
bool SafeReadPvr(uint64_t addr, void* out, size_t n) {
	if (addr < 0x10000) {
		return false;
	}
	iovec l {out, n};
	iovec r {reinterpret_cast<void*>(addr), n};
	return process_vm_readv(getpid(), &l, 1, &r, 1, 0) == static_cast<ssize_t>(n);
}

// Fault-safe read through a pipe: the kernel copies from the address with normal user access, so it works on any
// mapped memory (GPU-backed mappings can defeat process_vm_readv) and returns an error instead of crashing.
bool SafeReadPipe(uint64_t addr, void* out, size_t n) {
	static int fds[2] = {-1, -1};
	if (addr < 0x10000 || n == 0 || n > 4096) {
		return false;
	}
	if (fds[0] < 0 && pipe2(fds, O_NONBLOCK | O_CLOEXEC) != 0) {
		fds[0] = fds[1] = -1;
		return false;
	}
	const ssize_t w = write(fds[1], reinterpret_cast<const void*>(addr), n);
	if (w <= 0) {
		return false;
	}
	size_t got = 0;
	while (got < static_cast<size_t>(w)) {
		const ssize_t r = read(fds[0], static_cast<char*>(out) + got, static_cast<size_t>(w) - got);
		if (r <= 0) {
			break;
		}
		got += static_cast<size_t>(r);
	}
	return got == n && static_cast<size_t>(w) == n;
}

bool SafeRead(uint64_t addr, void* out, size_t n) {
	return SafeReadPipe(addr, out, n);
}

bool Rd64(uint64_t addr, uint64_t* v) {
	*v = 0;
	return SafeRead(addr, v, 8);
}

// Port of the original loader's checks before it looks for the HUD (console-layout addresses, game at 0x400000).
bool HudPreconditions() {
	uint32_t flag = 1;
	if (!SafeRead(0xb3ad5f0, &flag, 4) || flag != 0) {
		return false;
	}
	uint64_t p = 0;
	if (!Rd64(0xe0dbcb0, &p) || p < 0x100000 || (p & 0xffffff800000000full) != 0) {
		return false;
	}
	uint64_t vptr = 0;
	if (!Rd64(p, &vptr)) {
		return false;
	}
	return vptr >= 0x400000 && vptr < 0x10000000;
}

// Port of the original loader's find_hud(): walks the game's scene-object table for the HUD movie object.
uint64_t FindHud(uint32_t* kids_out) {
	*kids_out = 0;
	uint64_t tbl = 0;
	if (!Rd64(0xeb6f4d0, &tbl) || tbl == 0) {
		return 0;
	}
	uint32_t count = 0;
	uint64_t arr   = 0;
	if (!SafeRead(tbl + 0x1c, &count, 4) || !Rd64(tbl + 0x20, &arr) || count == 0) {
		return 0;
	}
	uint32_t best_kids = 0;
	uint64_t best      = 0;
	for (uint32_t i = 0; i < count && i <= 0x3f; i++) {
		uint64_t item = 0, obj = 0, a = 0, b = 0, name = 0;
		if (!Rd64(arr + 8ull * i, &item) || !Rd64(item + 0x1348, &obj) || obj == 0) {
			continue;
		}
		if (!Rd64(obj + 0xc0, &a) || a == 0 || !Rd64(a + 0x48, &b) || b == 0 || !Rd64(b + 0x68, &name)) {
			continue;
		}
		char buf[0x80];
		if (!SafeRead(name, buf, sizeof(buf))) {
			continue;
		}
		buf[sizeof(buf) - 1] = '\0';
		if (std::strstr(buf, ",824569,") == nullptr) {
			continue;
		}
		uint64_t p0 = 0, p1 = 0, p2 = 0, k = 0;
		uint32_t kids = 0;
		Rd64(a + 0x58, &p0);
		Rd64(p0 + 0xd8, &p1);
		if (p1 != 0) {
			Rd64(p1, &p2);
			if (p2 != 0) {
				Rd64(p2 + 0xe0, &k);
				kids = static_cast<uint32_t>(k);
			}
		}
		if (kids >= best_kids) {
			best = obj;
		}
		if (kids > best_kids) {
			best_kids = kids;
		}
	}
	*kids_out = best_kids;
	// The original loader requires 10 children; Kyty's HUD may differ, so this is configurable (default 1).
	const uint32_t min_kids = static_cast<uint32_t>(EnvU64("KYTY_LEONIDA_HUD_MINKIDS", 1));
	return (best != 0 && best_kids >= min_kids) ? best : 0;
}

// Diagnostic: shows how far the HUD lookup gets (values read at each stage of find_hud()).
void ProbeHud() {
	{
		uint64_t a = 0, b = 0;
		const bool pv = SafeReadPvr(0xa7ea780, &a, 8);
		const bool pp = SafeReadPipe(0xa7ea780, &b, 8);
		LM_LOG("read self-test @0xa7ea780: process_vm_readv=%s pipe=%s direct=0x%llx", pv ? "ok" : "FAIL", pp ? "ok" : "FAIL",
		       static_cast<unsigned long long>(Get64(0xa7ea780)));
	}
	uint32_t   flag = 0;
	const bool flag_ok = SafeRead(0xb3ad5f0, &flag, 4);
	uint64_t   objp = 0, vptr = 0;
	const bool objp_ok = Rd64(0xe0dbcb0, &objp);
	const bool vptr_ok = objp_ok && Rd64(objp, &vptr);
	uint64_t   tbl = 0, arr = 0;
	uint32_t   count = 0;
	const bool tbl_ok = Rd64(0xeb6f4d0, &tbl);
	if (tbl_ok && tbl != 0) {
		SafeRead(tbl + 0x1c, &count, 4);
		Rd64(tbl + 0x20, &arr);
	}
	LM_LOG("hud probe: flag=%s%u obj=%s0x%llx vptr=%s0x%llx pre=%d | table=0x%llx count=%u array=0x%llx",
	       flag_ok ? "" : "FAIL:", flag, objp_ok ? "" : "FAIL:", static_cast<unsigned long long>(objp),
	       vptr_ok ? "" : "FAIL:", static_cast<unsigned long long>(vptr), HudPreconditions() ? 1 : 0,
	       static_cast<unsigned long long>(tbl), count, static_cast<unsigned long long>(arr));

	uint32_t read_fail = 0, no_obj = 0, chain_fail = 0, name_fail = 0, named = 0, match = 0, shown = 0;
	for (uint32_t i = 0; arr != 0 && i < count && i <= 0x3f; i++) {
		uint64_t item = 0, obj = 0, a = 0, b = 0, name = 0;
		if (!Rd64(arr + 8ull * i, &item) || !Rd64(item + 0x1348, &obj)) {
			read_fail++;
			continue;
		}
		if (obj == 0) {
			no_obj++;
			continue;
		}
		if (!Rd64(obj + 0xc0, &a) || a == 0 || !Rd64(a + 0x48, &b) || b == 0 || !Rd64(b + 0x68, &name)) {
			chain_fail++;
			continue;
		}
		char buf[0x80];
		if (!SafeRead(name, buf, sizeof(buf))) {
			name_fail++;
			continue;
		}
		buf[sizeof(buf) - 1] = '\0';
		named++;
		const bool m = std::strstr(buf, ",824569,") != nullptr;
		uint32_t   mkids = 0;
		if (m) {
			match++;
			uint64_t p0 = 0, p1 = 0, p2 = 0, k = 0;
			Rd64(a + 0x58, &p0);
			Rd64(p0 + 0xd8, &p1);
			if (p1 != 0 && Rd64(p1, &p2) && p2 != 0 && Rd64(p2 + 0xe0, &k)) {
				mkids = static_cast<uint32_t>(k);
			}
		}
		if (shown < 8 || m) {
			shown++;
			char shown_name[41];
			size_t n = 0;
			for (; n < 40 && buf[n] != '\0'; n++) {
				shown_name[n] = (buf[n] >= 32 && buf[n] < 127) ? buf[n] : '.';
			}
			shown_name[n] = '\0';
			LM_LOG("  item %u obj=0x%llx name=\"%s\"%s children=%u", i, static_cast<unsigned long long>(obj), shown_name,
			       m ? "  <-- MATCH" : "", mkids);
		}
	}
	LM_LOG("hud probe: items readfail=%u noobj=%u chainfail=%u namefail=%u named=%u match=%u", read_fail, no_obj,
	       chain_fail, name_fail, named, match);
}

struct Hook {
	const char* name;
	uint64_t    slot;     // console-layout address of the game's pointer slot
	uint64_t    expected; // console-layout original value (0 = any non-zero)
	uint64_t    ours;     // offset of the menu's hook function in the menu image
	uint64_t    chain;    // menu data slot that receives the original pointer
};

Hook g_hooks[3] = {
    {"hook1", 0xa7ea780, 0x0, 0x2e9c3, 0x9fd70},
    {"hook2", 0xa7df5a0, 0x90f0c10, 0x2e4d1, 0x9fd48},
    {"hook3", 0xa6caff0, 0x1b53b30, 0x2e8b7, 0x9fd50},
};

// ---- Script-thread selection ---------------------------------------------------------------------------------------
// The menu's script entry (menu+0x50) only runs on "the game's script thread", which it recognises by a thread-local value
// at fs:-0x180. On the console that is the game's own TLS. Under Kyty the guest runs on host pthreads and fs:0 is glibc's
// thread block, so fs:-0x180 is some host TLS variable that is always 0: every thread failed the check, the menu never
// recorded its trampoline, and every action stayed dead. Fix: the menu's check is patched to compare fs:0 with a thread
// pointer stored in the menu image, and a small hook in front of the stub counts which thread calls the site most often
// (the main script thread) and publishes it there. Disable with KYTY_LEONIDA_NO_GUARD_PATCH=1.

struct ThreadCount {
	std::atomic<uint64_t> tcb {0};
	std::atomic<uint64_t> n {0};
};
ThreadCount           g_tc[16];
std::atomic<uint64_t> g_calls {0};

void KYTY_SYSV_ABI ScriptPre(uint64_t /*rdi*/) {
	uint64_t tcb = 0;
	__asm__ volatile("movq %%fs:0, %0" : "=r"(tcb));
	for (auto& t: g_tc) {
		uint64_t cur = t.tcb.load(std::memory_order_relaxed);
		if (cur == 0) {
			uint64_t exp = 0;
			if (t.tcb.compare_exchange_strong(exp, tcb)) {
				cur = tcb;
			} else {
				cur = exp;
			}
		}
		if (cur == tcb) {
			t.n.fetch_add(1, std::memory_order_relaxed);
			break;
		}
	}
	const uint64_t c = g_calls.fetch_add(1, std::memory_order_relaxed) + 1;
	if (c == 1) {
		__atomic_store_n(reinterpret_cast<uint64_t*>(kMenuBase + g_lay.guardVar), tcb, __ATOMIC_RELAXED);
	}
	if (g_sealed) {
		// Sealed menu: its code is left untouched, so its own thread check (cmp qword [rbx-0x180],0) has to see what the
		// console's TLS holds on the script thread: non-zero there, zero everywhere else.
		const uint64_t chosen = __atomic_load_n(reinterpret_cast<uint64_t*>(kMenuBase + g_lay.guardVar), __ATOMIC_RELAXED);
		__atomic_store_n(reinterpret_cast<uint64_t*>(tcb - 0x180), tcb == chosen ? 1ull : 0ull, __ATOMIC_RELAXED);
	}
	if ((c & 0x3ff) == 0) {
		uint64_t best = 0, best_n = 0;
		for (auto& t: g_tc) {
			const uint64_t n = t.n.load(std::memory_order_relaxed);
			if (t.tcb.load(std::memory_order_relaxed) != 0 && n > best_n) {
				best_n = n;
				best   = t.tcb.load(std::memory_order_relaxed);
			}
			t.n.store(n / 2, std::memory_order_relaxed);
		}
		if (best != 0) {
			__atomic_store_n(reinterpret_cast<uint64_t*>(kMenuBase + g_lay.guardVar), best, __ATOMIC_RELAXED);
		}
	}
}

// Rewrites the menu's thread check (menu+0x9a: cmp qword [rbx-0x180],0 ; setne al) into
// cmp rbx,[rip+kGuardVar] ; nop ; sete al. Verifies the original bytes first.
bool PatchMenuGuard() {
	if (EnvU64("KYTY_LEONIDA_NO_GUARD_PATCH", 0) != 0) {
		LM_LOG("menu thread check left as is (KYTY_LEONIDA_NO_GUARD_PATCH)");
		return false;
	}
	if (g_sealed && EnvU64("KYTY_LEONIDA_FORCE_GUARD_PATCH", 0) == 0) {
		Put64(kMenuBase + g_lay.guardVar, 0);
		LM_LOG("menu is sealed: its code is left unmodified; the script thread is marked through its TLS value instead");
		return false;
	}
	static const uint8_t want_cmp[8] = {0x48, 0x83, 0xbb, 0x80, 0xfe, 0xff, 0xff, 0x00};
	static const uint8_t want_set[3] = {0x0f, 0x95, 0xc0};
	uint8_t*             a           = reinterpret_cast<uint8_t*>(kMenuBase + g_lay.guard);
	uint8_t*             b           = reinterpret_cast<uint8_t*>(kMenuBase + g_lay.guard + 8);
	if (std::memcmp(a, want_cmp, 8) != 0 || std::memcmp(b, want_set, 3) != 0) {
		LM_LOG("menu thread check: unexpected bytes at menu+0x%llx (other menu version?), not patched", static_cast<unsigned long long>(g_lay.guard));
		return false;
	}
	Put64(kMenuBase + g_lay.guardVar, 0);
	const int32_t disp  = static_cast<int32_t>(g_lay.guardVar - (g_lay.guard + 7));
	uint8_t       np[8] = {0x48, 0x3b, 0x1d, 0, 0, 0, 0, 0x90};
	std::memcpy(np + 3, &disp, 4);
	std::memcpy(a, np, 8);
	b[1] = 0x94; // setne -> sete
	Common::VirtualMemory::FlushInstructionCache(kMenuBase + g_lay.guard, 0x10);
	LM_LOG("menu thread check patched: it now accepts the thread that calls the script site most often");
	return true;
}

// The original loader also redirects one call in the game's code through a small stub: the game calls the function
// at console address 0x401050 from the call site at 0x707c1fb; the stub saves rdi, calls the menu's "script" entry
// (menu+0x50), restores rdi and continues into the original callee.
bool InstallScriptHook(uint64_t game_base, uint64_t game_size) {
	constexpr uint64_t kSite = 0x707c1fb, kCallee = 0x401050;
	const uint64_t     kEntry = g_lay.entry;
	const auto         tr    = [&](uint64_t console) { return game_base + (console - kConsoleBase); };
	if (kSite - kConsoleBase + 5 > game_size) {
		LM_LOG("script hook: call site is outside the game image");
		return false;
	}
	uint64_t       site   = tr(kSite);
	const uint64_t callee = tr(kCallee);
	uint8_t        old5[5] = {};
	if (!SafeRead(site, old5, 5)) {
		LM_LOG("script hook: cannot read the call site 0x%llx", static_cast<unsigned long long>(site));
		return false;
	}
	int32_t rel = 0;
	std::memcpy(&rel, old5 + 1, 4);
	if (old5[0] == 0xe9) {
		// In this game version the code at kSite jumps to an out-of-line stub that holds the real call.
		const uint64_t stub_site = site + 5 + static_cast<int64_t>(rel);
		LM_LOG("script hook: 0x%llx is a jmp to 0x%llx; looking for the call there", static_cast<unsigned long long>(site),
		       static_cast<unsigned long long>(stub_site));
		if (stub_site < game_base || stub_site + 5 > game_base + game_size || !SafeRead(stub_site, old5, 5)) {
			LM_LOG("script hook: cannot read the jump target");
			return false;
		}
		site = stub_site;
		std::memcpy(&rel, old5 + 1, 4);
	}
	if (old5[0] != 0xe8 || site + 5 + static_cast<int64_t>(rel) != callee) {
		LM_LOG("script hook: bytes at 0x%llx are %02x %02x %02x %02x %02x - not a call to 0x%llx (wrong game version?)",
		       static_cast<unsigned long long>(site), old5[0], old5[1], old5[2], old5[3], old5[4],
		       static_cast<unsigned long long>(callee));
		return false;
	}

	const uint64_t cave = Libs::LibKernel::Memory::AllocateRuntimeMemory(
	    AlignUp(game_base + game_size, kPage) + 0x100000, kPage, Common::VirtualMemory::Mode::ExecuteReadWrite,
	    "leonida_cave");
	if (cave == 0) {
		LM_LOG("script hook: could not allocate the stub page");
		return false;
	}
	const int64_t dist = static_cast<int64_t>(cave + 0x80) - static_cast<int64_t>(site + 5);
	if (dist > INT32_MAX || dist < INT32_MIN) {
		LM_LOG("script hook: stub page 0x%llx is too far from the call site", static_cast<unsigned long long>(cave));
		Libs::LibKernel::Memory::FreeGuestMemory(cave, kPage);
		return false;
	}
	std::memset(reinterpret_cast<void*>(cave), 0, kPage);
	// push rdi, call [cave+0x40], pop rdi, jmp callee. IMPORTANT: the menu derives its trampoline page from the return
	// address of that call (return address - 7 must be the page start, see menu code at +0x17d..+0x186). Nothing may be put
	// in front of the push rdi, or the menu never records the trampoline and every action (model change, spawn) is dead.
	uint8_t       stub[13] = {0x57, 0xff, 0x15, 0x39, 0x00, 0x00, 0x00, 0x5f, 0xe9, 0, 0, 0, 0};
	const int32_t back     = static_cast<int32_t>(static_cast<int64_t>(callee) - static_cast<int64_t>(cave + 13));
	std::memcpy(stub + 9, &back, 4);
	std::memcpy(reinterpret_cast<void*>(cave), stub, sizeof(stub));
	Put64(cave + 0x40, kMenuBase + kEntry);
	// Pre-stub at cave+0x80 (the patched call goes here): push rdi, call [cave+0x50] (ScriptPre), pop rdi, jmp cave.
	// The 13-byte stub at cave+0 stays exactly as the menu expects it.
	Put64(cave + 0x50, reinterpret_cast<uint64_t>(&ScriptPre));
	uint8_t pre[13] = {0x57, 0xff, 0x15, 0, 0, 0, 0, 0x5f, 0xe9, 0, 0, 0, 0};
	const int32_t pd = static_cast<int32_t>(0x50 - (0x80 + 7));
	const int32_t pj = static_cast<int32_t>(0 - (0x80 + 13));
	std::memcpy(pre + 3, &pd, 4);
	std::memcpy(pre + 9, &pj, 4);
	std::memcpy(reinterpret_cast<void*>(cave + 0x80), pre, sizeof(pre));
	PatchMenuGuard();
	Common::VirtualMemory::FlushInstructionCache(cave, 0x100);
	g_cave = cave;
	std::memcpy(g_old5, old5, 5);

	uint8_t       patch[5] = {0xe8, 0, 0, 0, 0};
	const int32_t d32      = static_cast<int32_t>(dist);
	std::memcpy(patch + 1, &d32, 4);
	std::memcpy(g_patch, patch, 5);
	g_site = site;
	const uint64_t                page     = site & ~(kPage - 1);
	Common::VirtualMemory::Mode old_mode = Common::VirtualMemory::Mode::ExecuteReadWrite;
	const bool prot_ok = Libs::LibKernel::Memory::ProtectGuestMemory(page, kPage, Common::VirtualMemory::Mode::ExecuteReadWrite, &old_mode);
	std::memcpy(reinterpret_cast<void*>(site), patch, 5);
	Common::VirtualMemory::FlushInstructionCache(site, 5);
	if (prot_ok) {
		Libs::LibKernel::Memory::ProtectGuestMemory(page, kPage, old_mode);
	}
	LM_LOG("script hook installed: call at 0x%llx -> pre-stub 0x%llx -> stub 0x%llx -> menu+0x%llx, then original 0x%llx",
	       static_cast<unsigned long long>(site), static_cast<unsigned long long>(cave + 0x80), static_cast<unsigned long long>(cave),
	       static_cast<unsigned long long>(kEntry), static_cast<unsigned long long>(callee));
	return true;
}

// Diagnostic observer placed in front of the menu's pad hook: it forwards the call unchanged, then logs the button
// bits the game's controller read returned (PS5 layout: R3 = 0x4, D-pad right = 0x20, L3 = 0x2).
using PadFn = uint64_t(KYTY_SYSV_ABI*)(uint64_t, uint64_t, uint64_t, uint64_t, uint64_t, uint64_t);

uint64_t KYTY_SYSV_ABI PadObserver(uint64_t a, uint64_t b, uint64_t c, uint64_t d, uint64_t e, uint64_t f) {
	const uint64_t r = reinterpret_cast<PadFn>(g_pad_next)(a, b, c, d, e, f);
	static std::atomic<uint64_t> calls {0};
	static uint32_t              last   = 0xffffffffu;
	static int                   logged = 0;
	const uint64_t               n      = calls.fetch_add(1) + 1;
	uint32_t                     btn    = 0;
	if (SafeRead(b, &btn, 4) && btn != last && logged < 300) {
		last = btn;
		logged++;
		LM_LOG("pad: call #%llu handle=%llu data=0x%llx buttons=0x%08x%s%s ret=0x%llx", static_cast<unsigned long long>(n),
		       static_cast<unsigned long long>(a), static_cast<unsigned long long>(b), btn, (btn & 0x4) != 0 ? " R3" : "",
		       (btn & 0x20) != 0 ? " RIGHT" : "", static_cast<unsigned long long>(r));
	}
	if (n == 1 || n % 7200 == 0) {
		LM_LOG("pad observer: %llu calls so far (handle=%llu data=0x%llx)", static_cast<unsigned long long>(n),
		       static_cast<unsigned long long>(a), static_cast<unsigned long long>(b));
	}
	return r;
}

// ---- Data helper -------------------------------------------------------------------------------------------------
// The original loader runs a helper that serves three embedded data files (anims.bin = id 0, data.bin = id 1,
// spawn.bin = id 2) to the menu in 512-byte pages. The menu writes a request into a 0x80-byte "HDT1" header inside the
// 64 KB zero region (+0xfca0); the helper answers by copying pages into a memory window the menu names at
// control+0x20 (base, size), then writes a status at header+0x1c and acknowledges by copying the request counter
// (header+0x4) into header+0x8. The counter is odd while the menu is still writing the request.
std::vector<uint8_t> g_files[4];
bool                 g_files_embedded = false; // filled from the loader ELF instead of loose files
uint64_t             g_box = 0;

bool SafeWrite(uint64_t addr, const void* data, size_t n) {
	static int fds[2] = {-1, -1};
	if (addr < 0x10000 || n == 0 || n > 4096) {
		return false;
	}
	if (fds[0] < 0 && pipe2(fds, O_NONBLOCK | O_CLOEXEC) != 0) {
		fds[0] = fds[1] = -1;
		return false;
	}
	if (write(fds[1], data, n) != static_cast<ssize_t>(n)) {
		return false;
	}
	if (read(fds[0], reinterpret_cast<void*>(addr), n) == static_cast<ssize_t>(n)) {
		return true;
	}
	char tmp[4096];
	while (read(fds[0], tmp, sizeof(tmp)) > 0) {
	}
	return false;
}

void LoadDataFiles(const std::filesystem::path& dir) {
	if (g_files_embedded) {
		return;
	}
	static const char* kNames[4] = {"anims.bin", "data.bin", "spawn.bin", "lhm.bin"};
	for (int i = 0; i < 4; i++) {
		std::ifstream in(dir / kNames[i], std::ios::binary);
		g_files[i].assign(std::istreambuf_iterator<char>(in), std::istreambuf_iterator<char>());
		LM_LOG("data file %s: %zu bytes%s", kNames[i], g_files[i].size(), g_files[i].empty() ? "  (MISSING)" : "");
	}
}

// Diagnostic: logs the first changes of the HOF1/HAN1 header blocks and of the control region, which the helper does not
// answer (yet). Shows whether the menu asks for names / spawn data on those channels.
void WatchChannel(const char* what, uint64_t addr, uint8_t* last, size_t n, int* logged) {
	uint8_t cur[0x80];
	std::memcpy(cur, reinterpret_cast<void*>(addr), n);
	if (std::memcmp(cur, last, n) == 0 || *logged >= 40) {
		return;
	}
	(*logged)++;
	char line[0x80 * 3 + 1];
	size_t o = 0;
	for (size_t i = 0; i < n; i++) {
		o += static_cast<size_t>(std::snprintf(line + o, sizeof(line) - o, "%02x%s", cur[i], (i % 4 == 3) ? " " : ""));
	}
	LM_LOG("watch %s @0x%llx changed (#%d): %s", what, static_cast<unsigned long long>(addr), *logged, line);
	std::memcpy(last, cur, n);
}

void HelperThread() {
	const uint64_t box    = g_box;
	uint64_t       served = 0, errors = 0;
	const uint64_t hof = box - 0x50, han = box - 0x28;
	uint8_t        l_hof[0x80] = {}, l_han[0x80] = {}, l_ctl[0x80] = {};
	int            n_hof = 0, n_han = 0, n_ctl = 0;
	std::memcpy(l_hof, reinterpret_cast<void*>(hof), 0x28);
	std::memcpy(l_han, reinterpret_cast<void*>(han), 0x28);
	std::memcpy(l_ctl, reinterpret_cast<void*>(kCtrlBase), 0x80);
	for (;;) {
		std::this_thread::sleep_for(std::chrono::milliseconds(1));
		WatchChannel("HOF1", hof, l_hof, 0x28, &n_hof);
		WatchChannel("HAN1", han, l_han, 0x28, &n_han);
		WatchChannel("ctrl", kCtrlBase, l_ctl, 0x80, &n_ctl);
		uint8_t hdr[0x80], hdr2[0x80];
		std::memcpy(hdr, reinterpret_cast<void*>(box), sizeof(hdr));
		const auto u32 = [&](size_t o) {
			uint32_t v;
			std::memcpy(&v, hdr + o, 4);
			return v;
		};
		if (u32(0) != 0x31544448u) {
			continue;
		}
		const uint32_t seq1 = u32(4), seq2 = u32(8);
		if ((seq1 & 1) != 0 || seq1 == seq2) {
			continue;
		}
		std::memcpy(hdr2, reinterpret_cast<void*>(box), sizeof(hdr2));
		if (std::memcmp(hdr, hdr2, sizeof(hdr)) != 0) {
			continue; // the menu is still writing the request
		}

		const uint32_t file = u32(0xc), count = u32(0x18);
		uint64_t       dest_base = 0, wbase = 0, wsize = 0;
		std::memcpy(&dest_base, hdr + 0x10, 8);
		std::memcpy(&wbase, reinterpret_cast<void*>(kCtrlBase + 0x20), 8);
		std::memcpy(&wsize, reinterpret_cast<void*>(kCtrlBase + 0x28), 8);

		uint64_t last_dest = 0, last_page = 0;
		int32_t status = (file < 4 && count <= 16) ? 0 : -22;
		for (uint32_t i = 0; status == 0 && i < count; i++) {
			uint32_t page = 0;
			uint16_t slot = 0;
			std::memcpy(&page, hdr + 0x20 + 4 * i, 4);
			std::memcpy(&slot, hdr + 0x60 + 2 * i, 2);
			const uint64_t dest = dest_base + (static_cast<uint64_t>(slot) << 9);
			// The menu never fills the control+0x20/+0x28 window (logs showed 0+0); its destination lies inside its own
			// image, so accept the menu image, or the window if one is ever set.
			const bool in_menu   = dest >= kMenuBase && dest + 0x200 <= kMenuBase + g_span;
			const bool in_window = wsize != 0 && dest >= wbase && dest + 0x200 <= wbase + wsize;
			last_dest = dest;
			last_page = page;
			if (dest < dest_base || (!in_menu && !in_window)) {
				status = -22;
				break;
			}
			const auto&    f   = g_files[file];
			const uint64_t off = static_cast<uint64_t>(page) << 9;
			if (off >= f.size()) {
				status = -22;
				break;
			}
			uint8_t pg[0x200] = {};
			std::memcpy(pg, f.data() + off, std::min<uint64_t>(0x200, f.size() - off));
			if (!SafeWrite(dest, pg, sizeof(pg))) {
				status = -23;
				break;
			}
		}
		if (status != 0) {
			if (errors++ < 20) {
				LM_LOG("helper: request #%u file=%u pages=%u FAILED status=%d (dest base 0x%llx, window 0x%llx + 0x%llx)", seq1,
				       file, count, status, static_cast<unsigned long long>(dest_base), static_cast<unsigned long long>(wbase),
				       static_cast<unsigned long long>(wsize));
				LM_LOG("helper:   last page=%llu dest=0x%llx file_size=%zu", static_cast<unsigned long long>(last_page),
				       static_cast<unsigned long long>(last_dest), file < 4 ? g_files[file].size() : size_t(0));
			}
		} else if (served < 40) {
			char line[0x80 * 2 + 1];
			size_t o = 0;
			for (size_t i = 0; i < 0x80; i++) {
				o += static_cast<size_t>(std::snprintf(line + o, sizeof(line) - o, "%02x", hdr[i]));
			}
			uint32_t first_page = 0;
			std::memcpy(&first_page, hdr + 0x20, 4);
			const uint64_t off0 = static_cast<uint64_t>(first_page) << 9;
			uint8_t        head[16] = {};
			if (file < 4 && off0 < g_files[file].size()) {
				std::memcpy(head, g_files[file].data() + off0, std::min<uint64_t>(16, g_files[file].size() - off0));
			}
			LM_LOG("helper: #%u raw hdr %s", seq1, line);
			char hh[16 * 2 + 1];
			for (int i = 0; i < 16; i++) {
				std::snprintf(hh + i * 2, 3, "%02x", head[i]);
			}
			LM_LOG("helper: #%u file=%u first page %u (of %zu) starts %s", seq1, file, first_page,
			       file < 4 ? g_files[file].size() / 512 : size_t(0), hh);
			served++;
		} else if (served++ < 300 || served % 2000 == 0) {
			LM_LOG("helper: request #%u file=%u pages=%u ok (%llu served so far)", seq1, file, count,
			       static_cast<unsigned long long>(served));
		}
		*reinterpret_cast<volatile int32_t*>(box + 0x1c) = status;
		__atomic_thread_fence(__ATOMIC_SEQ_CST);
		__atomic_store_n(reinterpret_cast<uint32_t*>(box + 0x8), seq1, __ATOMIC_RELEASE);
	}
}

// Diagnostic for sealed menus (v0.7+): dumps the menu image, the state block and the control region to
// ~/.config/KytyPS5-Beta/leonida-dump/<tag>-*.bin so they can be compared offline with the pristine file. Taken once right after
// the loader has set everything up ("load") and once later in the run ("late"). KYTY_LEONIDA_DUMP=0 turns it off.
uint64_t g_zeros = 0;

void DumpDiag(const char* tag) {
	namespace fs = std::filesystem;
	const char* home = std::getenv("HOME");
	if (home == nullptr || *home == '\0') {
		return;
	}
	const fs::path dir = fs::path(home) / ".config/KytyPS5-Beta/leonida-dump";
	std::error_code ec;
	fs::create_directories(dir, ec);
	const auto put = [&](const char* name, uint64_t addr, uint64_t n) {
		if (addr == 0) {
			return;
		}
		std::ofstream o(dir / (std::string(tag) + "-" + name + ".bin"), std::ios::binary | std::ios::trunc);
		o.write(reinterpret_cast<const char*>(addr), static_cast<std::streamsize>(n));
	};
	put("image", kMenuBase, g_span);
	put("state", g_block, 0x1000);
	put("control", kCtrlBase, 0x11000);
	put("zeros", g_zeros, 0x10000);
	LM_LOG("diagnostic dump '%s' written to %s", tag, dir.string().c_str());
}

void HookThread(uint64_t game_base, uint64_t game_size) {
	const uint64_t timeout_ms = EnvU64("KYTY_LEONIDA_TIMEOUT_MS", 300000);
	const uint64_t delay_ms   = EnvU64("KYTY_LEONIDA_DELAY_MS", 0);
	const auto     tr         = [&](uint64_t console) { return game_base + (console - kConsoleBase); };

	for (const auto& h: g_hooks) {
		if (h.slot < kConsoleBase || h.slot - kConsoleBase + 8 > game_size) {
			LM_LOG("%s slot 0x%llx is outside the game image (0x%llx bytes) - wrong game/version? Hooks NOT installed.",
			       h.name, static_cast<unsigned long long>(h.slot), static_cast<unsigned long long>(game_size));
			return;
		}
	}

	LM_LOG("waiting for the game to initialise its hook slots...");
	uint64_t waited = 0;
	for (;;) {
		bool ready = true;
		for (const auto& h: g_hooks) {
			const uint64_t cur = Get64(tr(h.slot));
			if (h.expected == 0 ? cur == 0 : cur != tr(h.expected)) {
				ready = false;
			}
		}
		if (ready) {
			break;
		}
		if (waited >= timeout_ms) {
			LM_LOG("timed out; current slot values:");
			for (const auto& h: g_hooks) {
				LM_LOG("  %s slot=0x%llx now=0x%llx expected=0x%llx", h.name,
				       static_cast<unsigned long long>(tr(h.slot)), static_cast<unsigned long long>(Get64(tr(h.slot))),
				       static_cast<unsigned long long>(h.expected != 0 ? tr(h.expected) : 0));
			}
			LM_LOG("Hooks NOT installed (game version mismatch?).");
			return;
		}
		std::this_thread::sleep_for(std::chrono::milliseconds(250));
		waited += 250;
	}
	if (delay_ms != 0) {
		std::this_thread::sleep_for(std::chrono::milliseconds(delay_ms));
	}

	for (const auto& h: g_hooks) {
		const uint64_t slot = tr(h.slot);
		const uint64_t orig = Get64(slot);
		Put64(kMenuBase + h.chain, orig);
		if (h.chain == g_lay.chain[0] && g_block != 0) {
			Put64(g_block + 0x30, orig);
		}
		uint64_t ours = kMenuBase + h.ours;
		if (h.chain == g_lay.chain[0] && EnvU64("KYTY_LEONIDA_PAD_OBSERVER", 0) != 0) {
			g_pad_next = ours;
			ours       = reinterpret_cast<uint64_t>(&PadObserver);
		}
		g_installed[static_cast<size_t>(&h - g_hooks)] = ours;
		Put64(slot, ours);
		LM_LOG("%s installed: slot=0x%llx orig=0x%llx ours=0x%llx%s", h.name, static_cast<unsigned long long>(slot),
		       static_cast<unsigned long long>(orig), static_cast<unsigned long long>(ours),
		       ours != kMenuBase + h.ours ? " (via pad observer)" : "");
	}

	if (EnvU64("KYTY_LEONIDA_NO_SCRIPT_HOOK", 0) == 0) {
		InstallScriptHook(game_base, game_size);
	}

	// Runs for the rest of the session: keeps the state block's HUD pointer current (the original loader does this
	// too) and logs diagnostics: hook slots overwritten by the game, and changes in the menu's memory.
	uint64_t last_slot[3] = {g_installed[0], g_installed[1], g_installed[2]};
	uint64_t last_hash    = 0;
	uint64_t last_hud     = 0;
	int      changes      = 0;
	int      probes       = 0;
	uint32_t last_open    = 0xffffffffu;
	uint32_t last_bad     = 0xffffffffu;
	uint32_t last_flag    = 0xffffffffu;
	uint64_t pending      = 0;
	for (uint64_t tick = 0;; tick++) {
		std::this_thread::sleep_for(std::chrono::milliseconds(250));

		if (last_hud == 0 && tick % 40 == 39 && (probes < 8 || tick % 2400 == 2399)) {
			probes++;
			ProbeHud();
		}

		if (g_block != 0) {
			uint32_t flag = 0;
			if (SafeRead(0xb3ad5f0, &flag, 4) && flag != last_flag) {
				LM_LOG("game state value @0xb3ad5f0: %u -> %u", last_flag, flag);
				last_flag = flag;
			}
			uint32_t       kids = 0;
			const uint64_t hud  = FindHud(&kids);
			// Accept a new HUD object only after seeing it twice in a row; clear it at once when it goes away.
			if (hud == 0 && last_hud != 0) {
				Put64(g_block + 0x100, 0);
				LM_LOG("hud object gone");
				last_hud = 0;
				pending  = 0;
			} else if (hud != 0 && hud != last_hud) {
				if (hud == pending) {
					Put64(g_block + 0x100, hud);
					LM_LOG("hud object now 0x%llx (%u children)", static_cast<unsigned long long>(hud), kids);
					last_hud = hud;
				} else {
					pending = hud;
				}
			}
		}

		{
			const uint32_t open = *reinterpret_cast<volatile uint32_t*>(kMenuBase + g_lay.open);
			const uint32_t bad  = *reinterpret_cast<volatile uint32_t*>(kMenuBase + g_lay.open + 0x3c);
			if (open != last_open || bad != last_bad) {
				LM_LOG("menu state: open=%u bad=0x%x", open, bad);
				last_open = open;
				last_bad  = bad;
			}
		}

		{
			static uint64_t last_tramp = 0xffffffffffffffffull;
			const uint64_t  tramp      = Get64(kMenuBase + g_lay.tramp);
			if (tramp != last_tramp) {
				LM_LOG("menu script hook: trampoline slot = 0x%llx (stub page 0x%llx) %s", static_cast<unsigned long long>(tramp),
				       static_cast<unsigned long long>(g_cave),
				       tramp == 0 ? "NOT SET YET (script hook not seen by the menu)" : (tramp == g_cave ? "OK" : "MISMATCH"));
				last_tramp = tramp;
			}
		}
		if (g_cave != 0 && tick % 20 == 19) {
			static int reports = 0;
			if (reports < 12) {
				reports++;
				char line[512];
				size_t o = 0;
				for (auto& t: g_tc) {
					if (t.tcb.load() != 0 && o + 40 < sizeof(line)) {
						o += static_cast<size_t>(std::snprintf(line + o, sizeof(line) - o, " %llx=%llu",
						                                       static_cast<unsigned long long>(t.tcb.load()),
						                                       static_cast<unsigned long long>(t.n.load())));
					}
				}
				LM_LOG("script site callers (thread=recent calls):%s | total %llu | chosen 0x%llx", o != 0 ? line : " none",
				       static_cast<unsigned long long>(g_calls.load()),
				       static_cast<unsigned long long>(Get64(kMenuBase + g_lay.guardVar)));
			}
		}
		if (tick % 4 != 3) {
			continue;
		}
		if (g_site != 0) {
			uint8_t now[5] = {};
			SafeRead(g_site, now, 5);
			static int site_logs = 0;
			if (std::memcmp(now, g_patch, 5) != 0 && site_logs < 20) {
				site_logs++;
				LM_LOG("script hook: call site 0x%llx CHANGED: now %02x %02x %02x %02x %02x (ours %02x %02x %02x %02x %02x)%s",
				       static_cast<unsigned long long>(g_site), now[0], now[1], now[2], now[3], now[4], g_patch[0], g_patch[1],
				       g_patch[2], g_patch[3], g_patch[4], std::memcmp(now, g_old5, 5) == 0 ? " = original, re-patching" : "");
				if (std::memcmp(now, g_old5, 5) == 0) {
					std::memcpy(reinterpret_cast<void*>(g_site), g_patch, 5);
					Common::VirtualMemory::FlushInstructionCache(g_site, 5);
				}
			}
		}
		for (size_t i = 0; i < 3; i++) {
			const uint64_t cur = Get64(tr(g_hooks[i].slot));
			if (cur != last_slot[i]) {
				LM_LOG("%s slot changed: now=0x%llx (ours is 0x%llx)", g_hooks[i].name, static_cast<unsigned long long>(cur),
				       static_cast<unsigned long long>(g_installed[i]));
				last_slot[i] = cur;
			}
		}
		uint64_t   hsh = 1469598103934665603ull;
		const auto mix = [&](uint64_t base, uint64_t len) {
			for (uint64_t o = 0; o < len; o += 8) {
				hsh = (hsh ^ Get64(base + o)) * 1099511628211ull;
			}
		};
		mix(kCtrlBase, 0x10000);
		mix(kMenuBase + (g_lay.flag & ~0xfffull), 0x1000);
		if (tick > 4 && hsh != last_hash && changes < 10) {
			changes++;
			LM_LOG("menu memory changed (#%d)", changes);
		}
		last_hash = hsh;
	}
}

} // namespace

bool WantsLowBase() {
	return IsGtaVi() && !FindMenuFile(false).empty();
}

void HostStandardElf(const char* path, SymbolDatabase* symbols) {
	HostPlainElf(path, symbols);
}

void Install(Program* main_program, SymbolDatabase* symbols) {
	if (!IsGtaVi()) {
		return;
	}
	const std::string path = FindMenuFile(true);
	if (path.empty()) {
		return;
	}
	if (main_program == nullptr || main_program->base_vaddr == 0) {
		LM_LOG("no main program; skipping");
		return;
	}
	LM_LOG("build tag: v06auto-20261206 (reads LeonidaLoader_*.elf, finds hooks/slots by pattern, menu v0.5b and v0.6; env file)");
	LM_LOG("using %s", path.c_str());
	LM_LOG("game image at 0x%llx, size 0x%llx", static_cast<unsigned long long>(main_program->base_vaddr),
	       static_cast<unsigned long long>(main_program->mapped_size));
	if (main_program->base_vaddr != kConsoleBase && EnvU64("KYTY_LEONIDA_FORCE", 0) == 0) {
		LM_LOG("game is not at 0x400000 (the mapper did not honour the request): the menu's built-in game addresses");
		LM_LOG("would be wrong, so it is not loaded. Send this log to get it fixed.");
		return;
	}

	// The menu keeps its config and menu.log under /data/leonida. Kyty only mounts /data for homebrew folders,
	// so give it a writable host folder next to leonida_menu.elf.
	{
		namespace fs = std::filesystem;
		std::error_code ec;
		const fs::path  data_dir = fs::absolute(fs::path(path).parent_path(), ec) / "leonida_data";
		fs::create_directories(data_dir / "leonida", ec);
		if (!ec) {
			Libs::LibKernel::FileSystem::Mount(data_dir, "/data");
			LM_LOG("guest /data -> %s (look for leonida/menu.log in it)", data_dir.string().c_str());
		} else {
			LM_LOG("could not create %s", data_dir.string().c_str());
		}
	}

	std::ifstream in(path, std::ios::binary);
	std::vector<uint8_t> file((std::istreambuf_iterator<char>(in)), std::istreambuf_iterator<char>());
	if (EnvU64("KYTY_LEONIDA_PROBE_LOADER", 0) != 0) {
		ProbeLoaderImports(file, symbols);
	}
	if (file.empty()) {
		LM_LOG("cannot read %s", path.c_str());
		return;
	}
	if (IsLoaderName(path)) {
		LoaderParts parts;
		std::string why;
		if (!ExtractLoaderImpl(file, &parts, &why)) {
			LM_LOG("%s: %s - not a Leonida loader this build understands; not loaded", path.c_str(), why.c_str());
			return;
		}
		LM_LOG("loader: menu %zu bytes, anims %zu, data %zu, spawn %zu, lhm %zu", parts.menu.size(), parts.files[0].size(),
		       parts.files[1].size(), parts.files[2].size(), parts.files[3].size());
		file = std::move(parts.menu);
		for (int i = 0; i < 4; i++) {
			g_files[i] = std::move(parts.files[i]);
		}
		g_files_embedded = true;
	}

	const uint64_t ctrl = Libs::LibKernel::Memory::AllocateRuntimeMemory(
	    kCtrlBase, kCtrlSize, Common::VirtualMemory::Mode::ReadWrite, "leonida_ctrl", true);
	if (ctrl != kCtrlBase) {
		LM_LOG("could not map control region at 0x%llx (got 0x%llx)", static_cast<unsigned long long>(kCtrlBase),
		       static_cast<unsigned long long>(ctrl));
		return;
	}
	std::memset(reinterpret_cast<void*>(kCtrlBase), 0, kCtrlSize);

	if (!MapImage(file)) {
		return;
	}
	{
		FoundLayout      fl;
		const std::string why =
		    DetectLayoutImpl(reinterpret_cast<const uint8_t*>(kMenuBase), g_text, g_span, &fl);
		if (!why.empty()) {
			LM_LOG("could not locate the menu's %s: this menu version is not supported by the pattern finder. Not loaded.", why.c_str());
			return;
		}
		g_lay.flag     = fl.flag;
		g_lay.impA     = fl.impA;
		g_lay.impB     = fl.impB;
		g_lay.impTable = fl.impA + 0x18;
		g_lay.tramp    = fl.tramp;
		g_lay.open     = fl.open != 0 ? fl.open : g_lay.open;
		g_lay.entry    = fl.entry;
		g_lay.guard    = fl.guard;
		g_lay.guardVar = g_span - 0x100;
		for (int i = 0; i < 3; i++) {
			g_lay.chain[i]    = fl.chain[i];
			g_lay.ours[i]     = fl.ours[i];
			g_hooks[i].chain  = fl.chain[i];
			g_hooks[i].ours   = fl.ours[i];
		}
		g_lay.detected = true;
		LM_LOG("menu layout: entry +0x%llx guard +0x%llx state-slot +0x%llx trampoline +0x%llx imports +0x%llx/+0x%llx/+0x%llx",
		       static_cast<unsigned long long>(g_lay.entry), static_cast<unsigned long long>(g_lay.guard),
		       static_cast<unsigned long long>(g_lay.flag), static_cast<unsigned long long>(g_lay.tramp),
		       static_cast<unsigned long long>(g_lay.impA), static_cast<unsigned long long>(g_lay.impB),
		       static_cast<unsigned long long>(g_lay.impTable));
		LM_LOG("menu layout: hook functions +0x%llx +0x%llx +0x%llx, chain slots +0x%llx +0x%llx +0x%llx, image 0x%llx",
		       static_cast<unsigned long long>(g_lay.ours[0]), static_cast<unsigned long long>(g_lay.ours[1]),
		       static_cast<unsigned long long>(g_lay.ours[2]), static_cast<unsigned long long>(g_lay.chain[0]),
		       static_cast<unsigned long long>(g_lay.chain[1]), static_cast<unsigned long long>(g_lay.chain[2]),
		       static_cast<unsigned long long>(g_span));
	}

	// Imports (resolved by NID from Kyty's own symbol database)
	Put64(kMenuBase + g_lay.impA, ResolveNid(symbols, "ejekcaNQNq0"));
	Put64(kMenuBase + g_lay.impB, ResolveNid(symbols, "-o5uEDpN+oY"));
	static const char* kImps[7] = {"1G3lF1Gg1k8", "4wSze92BhLI", "UK2Tl2DWUns", "1-LFLmRFxxM",
	                               "52NcYU9+lEo", "oib76F-12fk", "Cg4srZ6TKbU"};
	for (int i = 0; i < 7; i++) {
		Put64(kMenuBase + g_lay.impTable + static_cast<uint64_t>(i) * 8, ResolveNid(symbols, kImps[i]));
	}
	(void)ResolveNid(symbols, "1jfXLRVzisc"); // resolved by the original loader; destination slot not decoded yet

	// State block the menu reads through the pointer at menu+0x9fcc8, plus a 64 KB zeroed region whose address
	// the control region holds at +0x0. Layouts decoded from the original loader.
	const uint64_t block = Alloc(0x4000, "leonida_block");
	const uint64_t zeros = Alloc(0x10000, "leonida_zero");
	if (block == 0 || zeros == 0) {
		LM_LOG("could not allocate the state block");
		return;
	}
	Put64(block + 0x00, 0x324c4e454d534242ull); // "BBSMENL2"
	Put64(block + 0x10, kConsoleBase);          // game base
	Put64(block + 0x20, kMenuBase);             // menu base
	Put64(block + 0x38, 0x1b53b30ull);          // original pointer of hook 3
	// +0x18 and +0x28 are write-status codes in the original (0 = ok); +0x100 is a loader-internal value (0);
	// +0x30 (original pointer of hook 1) is filled in right before that hook is installed.
	Put64(kCtrlBase + 0x800, zeros);
	// Header blocks the original loader writes at the end of that region (each is a 4-byte marker followed by zeros).
	// The menu's pad hook does nothing at all unless the "HDT1" block is present.
	// The menu only opens from the closed state while the dword at control+0x800+0x3c is non-zero. The original
	// loader (helper) provides it; nothing writes it here, so set it.
	*reinterpret_cast<uint32_t*>(kCtrlBase + 0x800 + 0x3c) = 1;
	*reinterpret_cast<uint32_t*>(zeros + 0xfc50) = 0x31464f48u; // "HOF1"
	*reinterpret_cast<uint32_t*>(zeros + 0xfc78) = 0x314e4148u; // "HAN1"
	*reinterpret_cast<uint32_t*>(zeros + 0xfca0) = 0x31544448u; // "HDT1"
	Put64(kMenuBase + g_lay.flag, block);
	g_block = block;
	g_zeros = zeros;
	LM_LOG("state block at 0x%llx, zero region at 0x%llx (control +0x0)", static_cast<unsigned long long>(block),
	       static_cast<unsigned long long>(zeros));

	// Hooks are installed from a host thread once the game has filled the slots (also validates the game version).
	// Data helper: serves anims.bin / data.bin / spawn.bin (placed next to leonida_menu.elf) to the menu.
	g_box = zeros + 0xfca0;
	LoadDataFiles(std::filesystem::path(path).parent_path());
	std::thread(HelperThread).detach();

	std::thread(HookThread, main_program->base_vaddr, main_program->mapped_size).detach();

	if (g_sealed && EnvU64("KYTY_LEONIDA_DUMP", 1) != 0) {
		DumpDiag("load");
		// Later dumps ("late1", "late2", ...): one as soon as the menu's failure value (open+0x3c) turns non-zero, and one
		// whenever the file ~/.config/KytyPS5-Beta/leonida-dump/now appears (it is removed once the dump is written).
		std::thread([]() {
			namespace fs = std::filesystem;
			const char* home = std::getenv("HOME");
			if (home == nullptr || *home == '\0') {
				return;
			}
			const fs::path trigger = fs::path(home) / ".config/KytyPS5-Beta/leonida-dump/now";
			int            n       = 0;
			bool           bad_done = false;
			for (;;) {
				std::this_thread::sleep_for(std::chrono::milliseconds(500));
				const uint32_t bad = *reinterpret_cast<volatile uint32_t*>(kMenuBase + g_lay.open + 0x3c);
				std::error_code ec;
				const bool      asked = fs::exists(trigger, ec);
				if (n < 4 && (asked || (!bad_done && bad != 0))) {
					if (asked) {
						fs::remove(trigger, ec);
					}
					if (bad != 0) {
						bad_done = true;
					}
					const std::string tag = "late" + std::to_string(++n);
					DumpDiag(tag.c_str());
				}
			}
		}).detach();
	}
}

} // namespace Loader::ModMenu
