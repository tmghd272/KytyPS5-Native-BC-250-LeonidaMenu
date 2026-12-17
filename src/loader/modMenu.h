#ifndef KYTY_LOADER_MOD_MENU_H_
#define KYTY_LOADER_MOD_MENU_H_

#include "loader/symbolDatabase.h"

namespace Loader {

struct Program;

namespace ModMenu {

// EXPERIMENTAL. Loads an external in-game menu payload (the "Leonida" PS5 menu image, leonida_menu.elf) into guest
// memory, fills its import slots, and installs its three pointer hooks once the game has initialised them.
// Only active for title PPSA38500 and only when leonida_menu.elf can be found; otherwise it does nothing.
bool WantsLowBase(); // true when the main executable should be mapped at 0x400000
void Install(Program* main_program, SymbolDatabase* symbols);
void HostStandardElf(const char* path, SymbolDatabase* symbols); // experiment: map + relocate a plain ELF payload, not started

} // namespace ModMenu

} // namespace Loader

#endif // KYTY_LOADER_MOD_MENU_H_
