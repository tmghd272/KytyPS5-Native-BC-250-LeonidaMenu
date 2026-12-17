#ifndef EMULATOR_SRC_GRAPHICS_NATIVE_GPU_NATIVESTREAMFLUSH_H_
#define EMULATOR_SRC_GRAPHICS_NATIVE_GPU_NATIVESTREAMFLUSH_H_

#include <cstdint>

namespace Libs::Graphics::NativeGpu {

// Only restart a live, non-final DCB whose CP state can be restored by
// SubmitBufferLocked. A gated boundary must end its own submission.
constexpr bool CanRehead(bool enabled, bool load, bool closing, bool held, bool stopping, bool empty) {
	return enabled && load && !closing && !held && !stopping && !empty;
}

// Only the IB bytes of a chained continuation. The PFP writes done at
// the START of a chunk. Equality still owns the slot. Never infer progress
// across counter wrap, a different CS, or beyond the last published chunk.
constexpr bool StreamIbConsumed(uint64_t owner, uint64_t head, uint32_t chunk, uint32_t done, uint32_t pending) {
	return owner != 0 && owner == head && chunk != 0 && chunk < done && done < pending;
}

struct StreamVmSnapshot {
	uint64_t changes, issued, handles, deferred;
	bool operator==(const StreamVmSnapshot&) const = default;
};

// A pending CS dependency, a changed residency list or a racing mapping
// publication is never satisfied by a TLB invalidate. Require gfx VMID
// evidence and kernel credit in addition to the successful ioctl.
constexpr bool StreamFlushCovered(StreamVmSnapshot before, StreamVmSnapshot after, int rc, uint64_t flags) {
	return before == after && rc == 0 && (flags & 0xffffu) && (flags & (1ull << 62));
}

enum class StreamContAction {
	Skip,
	EmitClosingChunk,
	BreakInFence,
	BreakVa,
	BreakAge,
	BreakHandles,
	NormalChunk,
};

struct StreamContInputs {
	bool batch_empty     = false;
	bool closing         = false;
	bool aged            = false;
	bool in_fence        = false;
	bool va_stale        = false;
	bool handles_changed = false;
};

// Decide how Shadow::StreamFlushLocked handles a StreamState::Cont flush.
// When batch is empty and the stream is closing or aged, emit an explicit closing
// chunk (AppendStreamDoneLocked + CP shadowing off) instead of a va=0 trampoline close,
// so kStreamDoneOffset advances to kStreamFlagOffset and the watchdog sees stream_parked.
inline StreamContAction DecideStreamContFlush(const StreamContInputs& in) {
	if (in.batch_empty) {
		if (!in.closing && !in.aged) {
			return StreamContAction::Skip;
		}
		return StreamContAction::EmitClosingChunk;
	}
	if (in.in_fence) {
		return StreamContAction::BreakInFence;
	}
	if (in.va_stale) {
		return StreamContAction::BreakVa;
	}
	if (in.aged && !in.closing) {
		return StreamContAction::BreakAge;
	}
	if (in.handles_changed) {
		return StreamContAction::BreakHandles;
	}
	return StreamContAction::NormalChunk;
}

} // namespace Libs::Graphics::NativeGpu

#endif // EMULATOR_SRC_GRAPHICS_NATIVE_GPU_NATIVESTREAMFLUSH_H_
