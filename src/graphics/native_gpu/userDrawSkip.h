#ifndef KYTY_NATIVE_GPU_USER_DRAW_SKIP_H_
#define KYTY_NATIVE_GPU_USER_DRAW_SKIP_H_

#include <sys/stat.h>

#include <array>
#include <atomic>
#include <chrono>
#include <cstdint>
#include <cstdio>
#include <cstdlib>
#include <string>

namespace Libs::Graphics::NativeGpu {

// Pixel shaders that a game setting (the Game Graphics page and the in-game menu) leaves out of the draw stream.
// The settings code writes the list, the translator asks per draw. A draw whose pixel shader is listed is dropped,
// the same as with KYTY_NATIVE_GPU_SKIP_PS, but it can be switched while the game runs.
constexpr uint32_t kUserSkipMax = 8;

struct UserSkipState {
	std::array<std::atomic<uint64_t>, kUserSkipMax> shader {};
	std::atomic<uint32_t>                           count {0};
};

inline UserSkipState& UserSkip() {
	static UserSkipState state;
	return state;
}

inline void SetUserSkipPixelShaders(const uint64_t* list, uint32_t n) {
	auto& s = UserSkip();
	if (n > kUserSkipMax) n = kUserSkipMax;
	s.count.store(0, std::memory_order_release);
	for (uint32_t i = 0; i < n; i++) s.shader[i].store(list[i], std::memory_order_relaxed);
	s.count.store(n, std::memory_order_release);
}

// Diagnostic: how often the blood ribbon's three pixel shaders are drawn and how many of those draws were left out
// (read and reset every 5 s by the "ribbon_watch" log line). Counts draws whether or not the setting is on.
constexpr std::array<uint64_t, 3> kRibbonWatch = {0x106a98ce00ull, 0x106a99b000ull, 0x106a9f3000ull};
struct RibbonWatch {
	std::array<std::atomic<uint64_t>, 3> seen {}, skipped {};
};
inline RibbonWatch& Ribbon() {
	static RibbonWatch w;
	return w;
}
inline void RibbonNote(uint64_t ps, bool skipped) {
	for (size_t i = 0; i < kRibbonWatch.size(); i++) {
		if (kRibbonWatch[i] != ps) continue;
		Ribbon().seen[i].fetch_add(1, std::memory_order_relaxed);
		if (skipped) Ribbon().skipped[i].fetch_add(1, std::memory_order_relaxed);
		return;
	}
}

// Diagnostic: finds the pixel shaders of an effect. Every pixel shader drawn is remembered; while the file ~/kyty-ps-census
// exists, one that has not been drawn before is logged as "[ps census] new pixel shader 0x...". Touch the file after the
// game has settled, trigger the effect, remove it: what is listed is new since then. The file is looked at once a second.
constexpr size_t kCensusSlots = 16384;
inline std::array<std::atomic<uint64_t>, kCensusSlots>& CensusTable() {
	static std::array<std::atomic<uint64_t>, kCensusSlots> t {};
	return t;
}
inline bool CensusWanted() {
	static std::atomic<int64_t> checked_ms {0};
	static std::atomic<bool>    present {false};
	const int64_t now = std::chrono::duration_cast<std::chrono::milliseconds>(std::chrono::steady_clock::now().time_since_epoch()).count();
	if (now - checked_ms.load(std::memory_order_relaxed) >= 1000) {
		checked_ms.store(now, std::memory_order_relaxed);
		const char* home = std::getenv("HOME");
		struct stat st {};
		present.store(home != nullptr && ::stat((std::string(home) + "/kyty-ps-census").c_str(), &st) == 0, std::memory_order_relaxed);
	}
	return present.load(std::memory_order_relaxed);
}
inline void CensusNote(uint64_t ps) {
	if (ps == 0) return;
	auto&        t = CensusTable();
	size_t       i = static_cast<size_t>((ps >> 8) * 0x9E3779B97F4A7C15ull >> 40) % kCensusSlots;
	for (size_t n = 0; n < kCensusSlots; n++, i = (i + 1) % kCensusSlots) {
		uint64_t cur = t[i].load(std::memory_order_relaxed);
		if (cur == ps) return;
		if (cur == 0) {
			uint64_t expect = 0;
			if (t[i].compare_exchange_strong(expect, ps)) {
				if (CensusWanted()) std::fprintf(stderr, "[ps census] new pixel shader 0x%llx\n", static_cast<unsigned long long>(ps));
				return;
			}
			if (expect == ps) return;
		}
	}
}

inline bool UserSkipActive() {
	return UserSkip().count.load(std::memory_order_acquire) != 0;
}

inline bool UserSkipPs(uint64_t ps) {
	auto&          s = UserSkip();
	const uint32_t n = s.count.load(std::memory_order_acquire);
	for (uint32_t i = 0; i < n; i++) {
		if (s.shader[i].load(std::memory_order_relaxed) == ps) return true;
	}
	return false;
}

} // namespace Libs::Graphics::NativeGpu

#endif // KYTY_NATIVE_GPU_USER_DRAW_SKIP_H_
