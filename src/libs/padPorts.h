#ifndef EMULATOR_SRC_LIBS_PADPORTS_H_
#define EMULATOR_SRC_LIBS_PADPORTS_H_

#include <atomic>

namespace Libs::Controller {

// The router publishes both capabilities together. AudioOut2 can read them under its own
// lock without calling SDL or linking the controller into the standalone audio tests.
enum class PadPorts { None, Vibration, SpeakerAndVibration };

inline std::atomic<PadPorts> g_active_pad_ports {PadPorts::None};

inline PadPorts ActivePadPorts() {
	return g_active_pad_ports.load(std::memory_order_relaxed);
}

inline void SetActivePadPorts(PadPorts ports) {
	g_active_pad_ports.store(ports, std::memory_order_relaxed);
}

} // namespace Libs::Controller

#endif // EMULATOR_SRC_LIBS_PADPORTS_H_
