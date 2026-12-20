#ifndef KERNEL_LONGWAIT_H_
#define KERNEL_LONGWAIT_H_

#include <pthread.h>

#include <atomic>
#include <cstdint>
#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <ctime>
#include <mutex>
#include <thread>
#include <unordered_map>

namespace Libs::LibKernel {

// KYTY_LONG_WAITS=<ms>: every guest wait (event queue, condition variable, mutex, semaphore, event
// flag, sync-on-address, sleep) that blocks at least that long goes to stderr with its CLOCK_MONOTONIC
// span (the native flip trace's time base), the thread, the waited object and the guest caller, to
// line a stall up with the frames it delays. Off (no clock read) when unset.
// KYTY_LONG_WAITS_TRACE=<hex address>[,...]: every wait on those objects is logged whatever its length,
// and so is every signal to them (NoteSignal), to see who wakes a waiter and when.
// KYTY_LONG_WAITS_THREAD=<name>: that thread's waits are logged from 0.5 ms on.
// A logged wait on an object that was signaled while it waited names the last signaler.
// With KYTY_LONG_WAITS set, waits still blocked after 5 s are also listed every 5 s ("stuck wait"), each with the
// signals sent to its object since the wait began (an exact count kept per waited object, not the lossy slot table),
// so a wait that never ends shows whether nothing signaled it or a signal did not wake it. A signal counts only where
// the signaling call reports itself to NoteSignal (mutex unlock, condition variable, event flag set / cancel / delete,
// semaphore signal / cancel / delete).
class LongWait {
public:
	using Describe = int (*)(const void* arg, char* text, size_t size);

	LongWait(const char* kind, const void* object, const void* caller, uint64_t detail = 0)
	    : m_kind(kind), m_object(object), m_caller(caller), m_detail(detail) {
		if (Threshold() > 0.0) {
			m_t0 = Now();
			Register();
		}
	}
	LongWait(const LongWait&)            = delete;
	LongWait& operator=(const LongWait&) = delete;
	// What the wait returned, described when it is logged (an event queue's events).
	void SetDescribe(Describe describe, const void* arg) {
		m_describe = describe;
		m_arg      = arg;
	}
	// The stuck waits and the busiest wait sites now (the flight recorder's report); nothing when the tables are off.
	static void Report() {
		if (Threshold() > 0.0) {
			ListStuck(2.0);
		}
	}
	// A signal, broadcast, unlock or trigger on a traced object.
	static void NoteSignal(const char* kind, const void* object, const void* caller, uint64_t detail = 0) {
		if (Threshold() <= 0.0) {
			return;
		}
		Signal&     slot = Slot(object);
		const char* self = ThreadName();
		slot.time.store(0.0, std::memory_order_relaxed);
		slot.object = object;
		slot.caller = caller;
		std::memcpy(slot.thread, self, sizeof(slot.thread));
		slot.time.store(Now(), std::memory_order_release);
		{
			std::lock_guard<std::mutex> lock(ActiveLock());
			if (const auto it = Watches().find(object); it != Watches().end()) {
				Watch& w = it->second;
				w.count++;
				w.last   = Now();
				w.kind   = kind;
				w.caller = caller;
				std::memcpy(w.thread, self, sizeof(w.thread));
			}
		}
		if (!Traced(object)) {
			return;
		}
		char name[32] = "?";
		pthread_getname_np(pthread_self(), name, sizeof(name));
		std::fprintf(stderr, "wait signal: %s %.4f thread %s object %p caller %p detail 0x%llx\n", kind, Now(), name, object, caller,
		             static_cast<unsigned long long>(detail));
	}

	~LongWait() {
		if (m_t0 == 0.0) {
			return;
		}
		Unregister();
		const double t1 = Now();
		char         name[32] = "?";
		pthread_getname_np(pthread_self(), name, sizeof(name));
		if (t1 - m_t0 < Threshold() && !Traced(m_object) && !(t1 - m_t0 >= 0.0005 && WatchedThread(name))) {
			return;
		}
		char what[200] = "";
		if (m_describe != nullptr) {
			m_describe(m_arg, what, sizeof(what));
		} else if (const Signal& slot = Slot(m_object); slot.object == m_object) {
			const double t = slot.time.load(std::memory_order_acquire);
			if (t >= m_t0 && t <= t1) {
				std::snprintf(what, sizeof(what), "signaled by %s caller %p at %.4f", slot.thread, slot.caller, t);
			}
		}
		std::fprintf(stderr, "long wait: %s %.1f ms %.4f-%.4f thread %s object %p caller %p detail 0x%llx%s%s\n", m_kind,
		             (t1 - m_t0) * 1e3, m_t0, t1, name, m_object, m_caller, static_cast<unsigned long long>(m_detail),
		             what[0] != '\0' ? " " : "", what);
	}

private:
	// The waits in progress, for the "stuck wait" listing.
	struct Active {
		bool        used = false;
		const char* kind = nullptr;
		const void* object = nullptr;
		const void* caller = nullptr;
		uint64_t    detail = 0;
		double      t0 = 0.0;
		uint64_t    count0 = 0; // the object's signal count when the wait began
		char        thread[32] {};
	};
	// The signals sent to an object that has a wait in progress, counted exactly while it has one.
	struct Watch {
		int         waiters = 0;
		uint64_t    count = 0;
		double      last = 0.0;
		const char* kind = nullptr;
		const void* caller = nullptr;
		char        thread[32] {};
	};
	static std::unordered_map<const void*, Watch>& Watches() {
		static std::unordered_map<const void*, Watch> map;
		return map;
	}
	static constexpr int kActive = 512;
	static std::mutex& ActiveLock() {
		static std::mutex m;
		return m;
	}
	static Active* ActiveTable() {
		static Active table[kActive];
		return table;
	}
	void Register() {
		char name[32] = "?";
		pthread_getname_np(pthread_self(), name, sizeof(name));
		{
			std::lock_guard<std::mutex> lock(ActiveLock());
			Active* table = ActiveTable();
			for (int i = 0; i < kActive; i++) {
				if (!table[i].used) {
					table[i] = {true, m_kind, m_object, m_caller, m_detail, m_t0, 0, {}};
					std::memcpy(table[i].thread, name, sizeof(table[i].thread));
					m_slot = i;
					Watch& watch = Watches()[m_object];
					watch.waiters++;
					table[i].count0 = watch.count;
					break;
				}
			}
		}
		static const bool started = [] {
			std::thread([] {
				for (;;) {
					struct timespec ts {5, 0};
					nanosleep(&ts, nullptr);
					ListStuck();
				}
			}).detach();
			return true;
		}();
		(void)started;
	}
	void Unregister() {
		if (m_slot < 0) {
			return;
		}
		std::lock_guard<std::mutex> lock(ActiveLock());
		ActiveTable()[m_slot].used = false;
		if (auto it = Watches().find(m_object); it != Watches().end() && --it->second.waiters <= 0) {
			Watches().erase(it);
		}
	}
	static void ListStuck(double min_age = 5.0) {
		const double now = Now();
		std::lock_guard<std::mutex> lock(ActiveLock());
		const Active* table = ActiveTable();
		for (int i = 0; i < kActive; i++) {
			const Active& a = table[i];
			if (!a.used || now - a.t0 < min_age) {
				continue;
			}
			char last[200] = "no signal seen on this object";
			if (const auto it = Watches().find(a.object); it != Watches().end()) {
				const Watch& w = it->second;
				if (w.count > a.count0) {
					std::snprintf(last, sizeof(last), "%llu signal(s) since the wait began, the last %.2f s after it began, by %s (%s) caller %p",
					              static_cast<unsigned long long>(w.count - a.count0), w.last - a.t0, w.thread, w.kind, w.caller);
				} else {
					std::snprintf(last, sizeof(last), "no signal since the wait began");
				}
			}
			std::fprintf(stderr, "stuck wait: %s %.1f s since %.4f thread %s object %p caller %p detail 0x%llx; %s\n", a.kind, now - a.t0, a.t0,
			             a.thread, a.object, a.caller, static_cast<unsigned long long>(a.detail), last);
		}
	}
	struct Signal {
		std::atomic<double> time {0.0};
		const void*         object = nullptr;
		const void*         caller = nullptr;
		char                thread[32] {};
	};
	// The calling thread's name, read again once a second (guest threads are named after they start).
	static const char* ThreadName() {
		thread_local char   name[32] = "?";
		thread_local double read_at  = -1.0;
		if (const double now = Now(); now - read_at > 1.0) {
			pthread_getname_np(pthread_self(), name, sizeof(name));
			read_at = now;
		}
		return name;
	}
	static Signal& Slot(const void* object) {
		static Signal table[4096];
		return table[(reinterpret_cast<uintptr_t>(object) >> 3u) % 4096u];
	}
	static bool WatchedThread(const char* name) {
		static const char* watched = std::getenv("KYTY_LONG_WAITS_THREAD");
		return watched != nullptr && std::strcmp(watched, name) == 0;
	}
	static bool Traced(const void* object) {
		static const auto traced = [] {
			struct List {
				uint64_t addr[8] {};
				int      n = 0;
			} list;
			const char* v = std::getenv("KYTY_LONG_WAITS_TRACE");
			while (v != nullptr && *v != '\0' && list.n < 8) {
				char* end = nullptr;
				list.addr[list.n++] = std::strtoull(v, &end, 16);
				v = (end != nullptr && *end == ',') ? end + 1 : nullptr;
			}
			return list;
		}();
		for (int i = 0; i < traced.n; i++) {
			if (traced.addr[i] == reinterpret_cast<uint64_t>(object)) {
				return true;
			}
		}
		return false;
	}
	static double Threshold() {
		static const double threshold = [] {
			const char* v = std::getenv("KYTY_LONG_WAITS");
			if (v == nullptr) {
				const char* diag = std::getenv("KYTY_DIAG"); // the flight recorder needs the wait tables (diagRecorder.h)
				return diag != nullptr && diag[0] != '\0' && std::strcmp(diag, "0") != 0 ? 2.0 : 0.0;
			}
			return std::atof(v) * 1e-3;
		}();
		return threshold;
	}
	static double Now() {
		struct timespec ts {};
		clock_gettime(CLOCK_MONOTONIC, &ts);
		return static_cast<double>(ts.tv_sec) + static_cast<double>(ts.tv_nsec) * 1e-9;
	}

	const char* m_kind;
	const void* m_object;
	const void* m_caller;
	uint64_t    m_detail;
	double      m_t0       = 0.0;
	int         m_slot     = -1;
	Describe    m_describe = nullptr;
	const void* m_arg      = nullptr;
};

} // namespace Libs::LibKernel

#endif /* KERNEL_LONGWAIT_H_ */
