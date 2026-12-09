// SPDX-License-Identifier: GPL-2.0-only
#include "graphics/native_gpu/nativeShaderPatches.h"

#include "common/virtualMemory.h"
#include "graphics/guest_gpu/pm4.h"
#include "graphics/native_gpu/gemBacking.h"
#include "graphics/native_gpu/shaderNativePatcher.h"
#include "graphics/native_gpu/shaderScan.h"
#include "graphics/shader/shader.h"
#include "kernel/memory.h"

#include <bit>
#include <algorithm>
#include <atomic>
#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <map>
#include <mutex>
#include <utility>
#include <vector>

namespace Libs::Graphics::NativeGpu {
#if KYTY_GEM_BACKING_SUPPORTED
namespace {
// Patched shaders go into one arena mapped for the GPU at the title's first shader, before its GPU work: a mapping made
// when a shader is created is not there yet for a KFD queue's dispatch (a userptr's pages are bound by the next CS
// job that lists it, and the KFD queue has none: VM fault on the first instruction fetch, VMID 8).
// KYTY_NATIVE_GPU_SHADER_ARENA_MIB sizes it (default 32, 0 = a mapping per shader as before).
struct ShaderArena {
	uint64_t base = 0, size = 0, used = 0;
};
ShaderArena& Arena() {
	static ShaderArena arena;
	return arena;
}
void ArenaInit(GemBacking* gem) {
	uint64_t mib = 32;
	if (const char* v = std::getenv("KYTY_NATIVE_GPU_SHADER_ARENA_MIB"); v != nullptr && v[0] != '\0') mib = std::strtoull(v, nullptr, 0);
	if (mib == 0 || mib > 512) return;
	const uint64_t size = mib << 20u;
	uint32_t refused = 0;
	for (uint64_t candidate = 0x000000FD00000000ULL; candidate >= 0x000000FC00000000ULL; candidate -= 0x20000000ULL) {
		if (!Common::VirtualMemory::AllocFixed(candidate, size, Common::VirtualMemory::Mode::ReadWrite)) {
			refused++;
			continue;
		}
		std::memset(reinterpret_cast<void*>(candidate), 0, size);
		if (!gem->BindExternal(candidate, size, false)) {
			gem->UnbindExternal(candidate, size);
			Common::VirtualMemory::Free(candidate, size);
			refused = 1000;
			break;
		}
		Arena().base = candidate;
		Arena().size = size;
		std::fprintf(stderr, "native shader: patched shaders go to an arena at %p, %llu MiB (KYTY_NATIVE_GPU_SHADER_ARENA_MIB)\n",
		             reinterpret_cast<void*>(candidate), static_cast<unsigned long long>(mib));
		return;
	}
	std::fprintf(stderr, "native shader: no arena for patched shaders, each gets its own mapping (%u)\n", refused);
}
} // namespace
#endif
bool PrepareNativeShader(Shader* shader, uint32_t* patched_size) {
	if (patched_size) *patched_size = 0;
#if KYTY_GEM_BACKING_SUPPORTED
	static const bool log_success = [] { const char* v = std::getenv("KYTY_LOG_NATIVE_SHADER_PATCH"); return v && v[0] == '1'; }();
	const char* primary = std::getenv("KYTY_NATIVE_GPU_PRIMARY");
	const char* control = std::getenv("KYTY_NATIVE_GPU_INTEGER_PATCH");
	// KYTY_NATIVE_GPU_ATOMIC_ALIGN=0: leave buffer atomics with an unaligned offset as the title wrote them (they halt
	// their wave on the BC-250); default on, with or without KYTY_NATIVE_GPU_INTEGER_PATCH.
	static const bool align_on = [] { const char* v = std::getenv("KYTY_NATIVE_GPU_ATOMIC_ALIGN"); return v == nullptr || v[0] != '0'; }();
	const bool integer_on = control && control[0] == '1';
	if (!primary || primary[0] != '1' || (!integer_on && !align_on)) return true;
	auto* gem = Libs::LibKernel::Memory::GetGemBacking();
	if (!gem || !shader || !shader->code || !shader->shader_size || (shader->shader_size & 3))
		return true;
	{
		static std::once_flag arena_once;
		std::call_once(arena_once, [gem] { ArenaInit(gem); });
	}
	// AGC shader_size includes the embedded constants and program trailer.
	// Do not read beyond that declared blob when retaining a relocated copy.
	const uint64_t original_bytes = shader->shader_size;
	if (original_bytes > 4 * 1024 * 1024) return true;
	const auto*           src = reinterpret_cast<const volatile uint32_t*>(shader->code);
	std::vector<uint32_t> original(original_bytes / 4);
	for (size_t i = 0; i < original.size(); ++i)
		original[i] = src[i];
	ShaderScanOptions options;
	options.known_dwords = options.max_dwords = static_cast<uint32_t>(original.size());
	const auto scan                           = ScanShader(original, options);
	bool       needs_patch                    = false;
	for (const auto& finding: scan.findings) {
		if (!integer_on) break;
		needs_patch |= (finding.kind == ScanKind::DotOther || finding.kind == ScanKind::Dot2c) &&
		               (finding.enc == ScanEnc::VOP2 || finding.enc == ScanEnc::VOP3P);
	}
	for (const auto& finding: scan.findings)
		needs_patch |= integer_on && finding.kind == ScanKind::UnknownOpcode && finding.enc == ScanEnc::GLOBAL &&
		               (finding.op == 0x16 || finding.op == 0x17);
	for (const auto& finding: scan.findings)
		needs_patch |= integer_on && finding.kind == ScanKind::UnknownOpcode &&
		               (finding.enc == ScanEnc::MUBUF || finding.enc == ScanEnc::GLOBAL) &&
		               finding.op == 0x34;
	bool needs_scratch = needs_patch;
	for (const auto& finding: scan.findings)
		needs_patch |= integer_on && finding.kind == ScanKind::UnknownOpcode && finding.enc == ScanEnc::VOP3 &&
		               finding.op == 0x182;
	const bool other_patch = needs_patch;
	uint32_t   align_sites = 0;
	for (uint32_t dw = 0; align_on && dw + 1 < original.size(); ++dw)
		align_sites += scan.IsStart(dw) && IsAlignableBufferAtomic(original[dw], original[dw + 1]) ? 1u : 0u;
	needs_scratch |= align_sites != 0;
	const uint32_t kinds = (other_patch ? kNativePatchLowerings : 0u) | (align_sites != 0 ? kNativePatchAtomicAlign : 0u);
	{
		static std::atomic<uint32_t> calls {0}, with_sites {0};
		const uint32_t n = calls.fetch_add(1) + 1, m = with_sites.fetch_add(align_sites != 0 ? 1u : 0u) + (align_sites != 0 ? 1u : 0u);
		if (n <= 4 || (n & (n - 1)) == 0 || (align_sites != 0 && m <= 16))
			std::fprintf(stderr, "native shader: prepare #%u type %u %p +0x%x: scan %s%s, %zu findings, %u alignable atomics (%u shaders so far)\n", n,
			             static_cast<unsigned>(shader->type), const_cast<const void*>(shader->code), static_cast<unsigned>(original_bytes),
			             scan.decode_error ? "decode error" : "ok", scan.truncated ? " truncated" : "", scan.findings.size(), align_sites, m);
	}
    // Explicitly opt-in A/B experiment. The PS5's adjustment flag is not
    // implemented by gfx1013's public ISA. Ordinary sampling preserves the
    // operands and instruction length but is not a proven equivalent.
    const char* sample_control = std::getenv("KYTY_NATIVE_GPU_SAMPLE_ADJUST_EXPERIMENT");
    // sample-adjust-ps-v1: only pixel shaders by default (the compute ones, rewritten, hung the GPU in the 2026-12-08 runs).
    // KYTY_NATIVE_GPU_SAMPLE_ADJUST_STAGES=all brings back every stage.
    const char* sample_stages = std::getenv("KYTY_NATIVE_GPU_SAMPLE_ADJUST_STAGES");
    const bool  stage_ok = (sample_stages != nullptr && std::strcmp(sample_stages, "all") == 0) ||
                           static_cast<Prospero::ShaderBinaryType>(shader->type) == Prospero::ShaderBinaryType::kPs;
    bool sample_on = sample_control && sample_control[0]=='1' && stage_ok;
if(sample_on){ if(const char* sel = std::getenv("KYTY_NATIVE_GPU_SAMPLE_ADJUST_SELECT")){ unsigned n=0,a=0,b=0; int got=std::sscanf(sel,"%u:%u-%u",&n,&a,&b); if(got==2) b=a; if(got>=2 && n>0){ uint64_t h=1469598103934665603ull; for(uint32_t w2:original){ h^=w2; h*=1099511628211ull; } if((h%n)<a || (h%n)>b) sample_on=false; else std::fprintf(stderr,"NATIVE_SAMPLE_SELECT hash=%016llx bucket=%llu%c",(unsigned long long)h,(unsigned long long)(h%n),10); } } }
    std::vector<uint32_t> sample_sites;
    if(sample_on) {
        for(uint32_t dw=0;dw<original.size();++dw) {
            if(!scan.IsStart(dw)) continue;
            const uint32_t w=original[dw];
            if((w>>26)!=0x3cu) continue;
            const uint32_t op=((w>>18)&0x7fu)|((w&1u)<<7u);
            if(op==0xa0u || op==0xa5u) sample_sites.push_back(dw);
        }
    }
    if (!needs_patch && sample_sites.empty() && align_sites == 0) return true;

	auto refuse = [&](const char* why) {
		std::fprintf(stderr, "native shader: instruction patch refused for %p: %s\n",
		             const_cast<const void*>(shader->code), why);
		// KYTY_NATIVE_GPU_DUMP_REFUSED=DIR (diagnostic): the refused shader's code as DIR/<address>-<type>.bin.
		if (static const char* dir = std::getenv("KYTY_NATIVE_GPU_DUMP_REFUSED"); dir != nullptr && dir[0] != '\0') {
			char path[512];
			std::snprintf(path, sizeof(path), "%s/%llx-%u.bin", dir,
			              static_cast<unsigned long long>(reinterpret_cast<uintptr_t>(shader->code)), static_cast<unsigned>(shader->type));
			if (std::FILE* f = std::fopen(path, "wb"); f != nullptr) {
				std::fwrite(original.data(), 4, original.size(), f);
				std::fclose(f);
			}
		}
		return !other_patch;
	};
	if (scan.decode_error || scan.truncated || scan.Count(ScanKind::PcRelOutside) ||
	    scan.Count(ScanKind::IndirectBranch) || scan.Count(ScanKind::BranchOutOfRange) ||
	    scan.Count(ScanKind::OverlapDecode))
		return refuse("incomplete or non-local control flow");

	uint32_t   rsrc_offset = 0, wave = 64;
	const auto type = static_cast<Prospero::ShaderBinaryType>(shader->type);
	switch (type) {
		case Prospero::ShaderBinaryType::kCs:
			if (!shader->specials) return refuse("missing compute dispatch metadata");
			rsrc_offset = Pm4::COMPUTE_PGM_RSRC1;
			wave        = Pm4::ComputeWaveSize(shader->specials->dispatch_modifier);
			break;
		case Prospero::ShaderBinaryType::kPs: {
			rsrc_offset = Pm4::SPI_SHADER_PGM_RSRC1_PS;
			bool found  = false;
			for (uint32_t i = 0; shader->cx_registers && i < shader->num_cx_registers; ++i)
				if (shader->cx_registers[i].offset == Pm4::SPI_PS_IN_CONTROL) {
					wave  = (shader->cx_registers[i].value & 0x8000u) ? 32 : 64;
					found = true;
				}
			if (!found) return refuse("missing pixel wave-size metadata");
			break;
		}
		case Prospero::ShaderBinaryType::kGs:
		case Prospero::ShaderBinaryType::kHs:
			if (!shader->specials) return refuse("missing graphics wave-size metadata");
			rsrc_offset = type == Prospero::ShaderBinaryType::kGs ? Pm4::SPI_SHADER_PGM_RSRC1_GS
			                                                      : Pm4::SPI_SHADER_PGM_RSRC1_HS;
			wave        = (shader->specials->vgt_shader_stages_en.value &
			               (1u << (type == Prospero::ShaderBinaryType::kGs ? 22 : 21)))
			                  ? 32
			                  : 64;
			break;
		default: return refuse("split/fetch shader requires a whole-program patch");
	}
	ShaderRegister* resource = nullptr;
	for (uint32_t i = 0; shader->sh_registers && i < shader->num_sh_registers; ++i)
		if (shader->sh_registers[i].offset == rsrc_offset) resource = &shader->sh_registers[i];
	if (!resource) return refuse("missing VGPR resource register");
	// Appending private scratch VGPRs must not reuse shared VGPR indices.
	const uint32_t shared_offset =
	    type == Prospero::ShaderBinaryType::kCs ? Pm4::COMPUTE_PGM_RSRC3 : rsrc_offset + 1;
	const uint32_t shared_shift = type == Prospero::ShaderBinaryType::kCs ? 0 : 28;
	for (uint32_t i = 0; i < shader->num_sh_registers; ++i)
		if (needs_scratch && shader->sh_registers[i].offset == shared_offset &&
		    ((shader->sh_registers[i].value >> shared_shift) & 15u) != 0)
			return refuse("shared VGPR allocation requires whole-program register planning");
	const auto plan = PlanNativeVgprs(resource->value, wave, 0);
	if (!plan) return refuse("no free VGPRs");

	using Key = std::pair<uint64_t, uint32_t>;
	struct Allocation {
		uint64_t address;
		uint32_t size;
		uint32_t sites;
		uint32_t scratch;
	};
	// Never evict code while a submitted IB can still refer to it. Kernel/OS
	// process teardown owns these mappings; no static destructor unmaps them.
	static std::mutex                mutex;
	static std::multimap<Key, Allocation> cache;
	static uint64_t                  retained = 0;
	constexpr uint64_t               limit    = 128 * 1024 * 1024;
	std::lock_guard                  lock(mutex);
	{
		ShaderPatchResult patched;
        if(kinds != 0) {
            patched=PatchNativeInstructions(original,plan->original_count,kinds);
        } else {
            patched.code=original;
        }
        if(!patched.unsupported_sites && !patched.decode_error) {
            for(uint32_t dw:sample_sites) {
                // Integer/float lowerings keep original offsets. Verify the
                // actual opcode at each site before changing its high bit.
                if(patched.code[dw]!=original[dw]) continue;
                patched.code[dw]&=~1u;
                ++patched.patched_sites;
            }
            if(log_success && !sample_sites.empty())
                std::fprintf(stderr,"NATIVE_SAMPLE_EXPERIMENT code=%p candidates=%zu\n",
                  const_cast<const void*>(shader->code),sample_sites.size());
        }
		if (patched.unsupported_sites || patched.decode_error)
			return refuse("unsupported operand form, control flow or register allocation");
		if (!patched.patched_sites ||
		    !PlanNativeVgprs(resource->value, wave, patched.scratch_vgprs))
			return refuse("no replacement or insufficient private VGPRs");
		const uint64_t payload = uint64_t(patched.code.size()) * 4;
        uint64_t hash = 14695981039346656037ull;
        for(uint32_t w:patched.code) { hash ^= w; hash *= 1099511628211ull; }
        Key key{hash,patched.scratch_vgprs};
        const auto [first,last]=cache.equal_range(key);
        for(auto it=first;it!=last;++it) {
            const auto& entry=it->second;
            if(entry.size==payload && std::memcmp(reinterpret_cast<const void*>(entry.address),patched.code.data(),payload)==0) {
                shader->code=reinterpret_cast<const void*>(entry.address);
                if(patched_size) *patched_size=entry.size;
                resource->value=PlanNativeVgprs(resource->value,wave,entry.scratch)->resource1;
                return true;
            }
        }
        const uint64_t bytes=(payload+4095)&~uint64_t(4095);
		if (bytes > limit - retained)
			return refuse("shader cache budget exhausted");
		// The new VirtualMemory API only maps fixed addresses. Reserve a low, GPU-addressable
		// host VA without replacing another mapping; keep allocations until process teardown.
		// The 64 KiB stepping also prevents a failed attempt from reusing an old shader address.
		static std::atomic<uint64_t> next_shader_va {0x000000FF00000000ULL};
		constexpr uint64_t kVaFloor = 0x000000FC00000000ULL;
		const uint64_t step = (bytes + 65535) & ~uint64_t(65535);
		uint64_t address = 0;
		bool     in_arena = false;
		if (ShaderArena& arena = Arena(); arena.base != 0 && bytes <= arena.size - arena.used) {
			address    = arena.base + arena.used;
			arena.used += bytes;
			in_arena   = true;
			// Usage at each doubling from 1 MiB, so a session's log gives the arena size a title needs.
			if (const uint64_t before = arena.used - bytes; (arena.used >> 20u) != 0 && std::bit_width(arena.used >> 20u) != std::bit_width(before >> 20u)) {
				std::fprintf(stderr, "native shader: arena %llu of %llu MiB used, %zu patched shaders\n", static_cast<unsigned long long>(arena.used >> 20u),
				             static_cast<unsigned long long>(arena.size >> 20u), cache.size() + 1);
			}
			std::memcpy(reinterpret_cast<void*>(address), patched.code.data(), patched.code.size() * 4);
			std::atomic_thread_fence(std::memory_order_seq_cst);
		}
		if (!in_arena && Arena().base != 0) {
			static std::atomic<uint32_t> overflow {0};
			if (const uint32_t n = overflow.fetch_add(1) + 1; (n & (n - 1)) == 0) {
				std::fprintf(stderr, "native shader: ARENA FULL (%llu MiB): %u patched shader(s) get a mapping of their own, which a KFD queue's dispatch may not see yet; raise KYTY_NATIVE_GPU_SHADER_ARENA_MIB\n",
				             static_cast<unsigned long long>(Arena().size >> 20u), n);
			}
		}
		for (int attempt = 0; !in_arena && attempt < 256; ++attempt) {
			const uint64_t top = next_shader_va.fetch_sub(step, std::memory_order_relaxed);
			if (top < step || top - step < kVaFloor) break;
			const uint64_t candidate = top - step;
			if (Common::VirtualMemory::AllocFixed(candidate, bytes, Common::VirtualMemory::Mode::ReadWrite)) {
				address = candidate;
				break;
			}
		}
		if (!address) return refuse("host allocation failed");
		if (!in_arena) std::memcpy(reinterpret_cast<void*>(address), patched.code.data(), patched.code.size() * 4);
		if (!in_arena && (!Common::VirtualMemory::Protect(address, bytes, Common::VirtualMemory::Mode::Read) ||
		    !gem->BindExternal(address, bytes, false))) {
			gem->UnbindExternal(address, bytes);
			Common::VirtualMemory::Free(address, bytes);
			return refuse("GPU shader mapping failed");
		}
		auto it=cache.emplace(key,Allocation{address,static_cast<uint32_t>(payload),patched.patched_sites,patched.scratch_vgprs});
        retained += bytes;
        if(log_success && cache.size()%1000==0) std::fprintf(stderr,"NATIVE_SHADER_CACHE entries=%zu retained_MiB=%.2f\n",cache.size(),double(retained)/1048576.0);
		if (align_sites != 0) {
			static std::atomic<uint32_t> logged {0};
			if (logged.fetch_add(1) < 64)
				std::fprintf(stderr, "native shader: %u buffer atomic(s) get an aligned offset, type %u, wave%u, %p -> %p\n", align_sites,
				             static_cast<unsigned>(shader->type), wave, const_cast<const void*>(shader->code), reinterpret_cast<void*>(address));
		}
		if (log_success) std::fprintf(stderr,
		             "native shader: lowered %u instruction site(s), wave%u, VGPRs %u -> "
		             "%u, %p -> %p\n",
		             patched.patched_sites, wave, plan->original_count,
		             plan->original_count + patched.scratch_vgprs,
		             const_cast<const void*>(shader->code), reinterpret_cast<void*>(address));
    shader->code=reinterpret_cast<const void*>(it->second.address);
    if(patched_size) *patched_size=it->second.size;
    resource->value=PlanNativeVgprs(resource->value,wave,it->second.scratch)->resource1;
    }
#endif
	return true;
}
} // namespace Libs::Graphics::NativeGpu
