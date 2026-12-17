# KytyPS5-Native-BC-250-LeonidaMenu

A fork of KytyPS5 Native for the **AMD BC-250 on Linux**, built to run **GTA VI (`PPSA38500`)** well. On top of the emulator it adds a controller-first launcher with a PS5-style interface, a tabbed in-game menu, and a loader for the **Leonida** in-game mod menu.

> **Game version:** the emulator fixes, the in-game menu defaults and the Leonida menu loader are mainly optimised and tested for **GTA VI `PPSA38500` version `01.002.001`**. Other versions may run, but the Leonida loader finds its hooks by pattern for this build and the bundled patches are version-checked, so results on other versions can differ.

The emulator itself is the work of the projects listed under [Credits and licence](#credits-and-licence). This repo adds the BC-250 fixes, the launcher and menu work, and the mod menu loader.

## What is in this repo

| Part | What it is | Where |
|---|---|---|
| **Emulator** | KytyPS5 Native with BC-250 fixes for streaming, audio and controller input | `src/` |
| **Launcher** | Gamepad-first launcher (C# / .NET 10 / Avalonia) with a PS5-style interface | `beta/launcher/` |
| **In-game menu** | Overlay with Menu, Graphics, Upscaling and Cheats tabs and a performance overlay | `src/graphics/presentation/gameMenu.cpp` |
| **Leonida menu loader** | Loads the Leonida mod menu into `PPSA38500` | `src/loader/modMenu.cpp` |
| **Game patches and defaults** | Version-checked cheat files and per-game default settings | `beta/patches/`, `beta/title-defaults/` |
| **Documentation** | Technical notes, release records, build and validation reports | [`docs/`](docs/README.md) |

## Contents

- [Quick start](#quick-start)
- [Launcher](#launcher)
- [In-game menu](#in-game-menu)
- [Leonida mod menu](#leonida-mod-menu)
- [Emulator changes from the base fork](#emulator-changes-from-the-base-fork)
- [Building from source](#building-from-source)
- [Test setup](#test-setup)
- [User guide (base project, release 0.1.1)](#user-guide-base-project-release-011)
- [Documentation](#documentation)
- [Credits and licence](#credits-and-licence)

## Quick start

**Use a release AppImage.** Download it, make it executable and run it. Choose **Add Game Folder** in the launcher, pick a game, then choose **Play**. The step-by-step version, with checksums and the no-FUSE option, is in the [user guide](#start-here).

```bash
chmod +x KytyPS5-Native-BC-250-0.1.1-x86_64.AppImage
./KytyPS5-Native-BC-250-0.1.1-x86_64.AppImage
```

**Build it yourself.** See [Building from source](#building-from-source). To test your own emulator build, swap it into an extracted release AppImage as described there.

**Add the Leonida mod menu.** Put the menu file in `~/.config/KytyPS5-Beta/mods/`. See [Leonida mod menu](#leonida-mod-menu). The menu is not part of this repo.

## Launcher

The launcher is designed for a gamepad, on a TV or in a Steam gaming-mode session, and works with a keyboard and mouse as well. It has four main pages: **Games** (home), **Library**, **Trophies** and **Settings**.

- **Navigation.** D-pad or stick to move, **A** to select, **B** to go back. **LB/RB** switch between the main pages. Button prompts follow the connected pad: PlayStation symbols, Xbox letters, or Nintendo letters.
- **Button prompts.** An overlay at the bottom of the screen shows what each button does. It hides itself after a few seconds of inactivity. Two separate switches in Settings control it: **Button prompts** for the main pages (off by default) and **Settings button prompts** (on by default).
- **Settings are staged, not saved on the fly.** A change is held until you save it with **X**, or throw it away with **Y**. **Unsaved changes** stays pinned at the bottom while something is pending. Leaving the page with unsaved changes asks first. Some settings take effect on the next launch, and the launcher tells you after you save.
- **Settings categories.** General, Graphics & Display, Upscaling & Frame Generation, Audio & Controller, Network, Cheats & Patches, Performance Profiles and Debug.
- **Add Game Folder.** A built-in folder browser with **Add This Folder**, **Parent Folder** and **Home Folder** buttons. **File Manager…** opens your desktop's own folder picker (`kdialog`, `zenity` or `qarma`, whichever is installed).
- **Control Centre** (Menu button). Default Settings, Session Log, Open Terminal, Stop Game (while a game is running), Return to Desktop Mode (in a gaming-mode session), Exit KytyPS5 and Shut Down.
- **Trophies and Library.** A trophy list with sorting and per-trophy details, and a game library with search, sort and a per-game options menu.
- **Music.** The dashboard plays each game's menu music when one is available. The game menu music volume defaults to 100%.

### Interface sounds (optional)

The launcher can play your own interface sounds. Put 16-bit, 48 kHz WAV files (stereo or mono) in `assets/sounds/ui/` inside the AppImage folder, named for the event they belong to:

`move`, `confirm`, `back`, `previous`, `next`, `open`, `close`, `dialog`, `enable`, `disable`, `error`, `launch`, `blocked`

`blocked` plays when a direction goes nowhere, for example at the end of a list. Any file that is missing falls back to the launcher's built-in sound (or stays silent, for `dialog` and `blocked`). No sound files are included in this repo.

## In-game menu

Open it during play with **Start + Back** (Options + Create on a DualSense) or **F10** on the keyboard.

| Tab | Contents |
|---|---|
| **Menu** | Resume Game, Performance Overlay (Off, FPS, Compact, Detailed, Machine), Exit Game |
| **Graphics** | The game's graphics settings, each marked LIVE, RELOAD or RESTART, with **Apply** and **Save for this game** |
| **Upscaling** | Upscaler and frame generation, switched live where the title supports it |
| **Cheats** | The game's cheat list, with on, off and live state |

**LB/RB** change tabs. **A** picks a row and **Left/Right** change its value. **A** keeps the change and **B** undoes it. On the Graphics tab **X** applies and **Y** saves. The button prompts at the bottom of the menu follow the connected pad, as in the launcher.

## Leonida mod menu

The loader is tested with GTA VI version `01.002.001` (`PPSA38500`); the game's hook locations differ between versions, so a different version may not hook.

The loader reads the menu payload into the game's memory, fills in its imports and hooks it once the game has finished initialising. It only runs for `PPSA38500`; for any other title it does nothing. It works with menu v0.5b and v0.6, and accepts either a loose `leonida_menu.elf` or the `LeonidaLoader_*.elf` that ships with each menu release. If both are present the `LeonidaLoader_*.elf` is used, since it carries the menu's data files with it. Updating the menu is just a matter of replacing that file.

What the menu can do (its pages, options and cheats) is up to the menu itself. This repo only loads it. See the menu's own documentation for that.

The menu is not part of this repo and is git-ignored. You have to bring your own copy.

### Where the loader looks

In order, first match wins:

1. `$KYTY_LEONIDA_MENU`, a full path
2. `~/.config/KytyPS5-Beta/mods/`, then `~/.config/KytyPS5-Beta/`
3. the folder holding the running `.AppImage`
4. the emulator binary's folder, then up to six parent folders
5. the current working directory, then `$HOME`

The config folder is the best place to keep it: it survives AppImage updates and rebuilds.

If nothing is found the log prints every path it tried.

### Environment variables

- `KYTY_LEONIDA_DISABLE=1` turns the loader off
- `KYTY_LEONIDA_FORCE=1` runs it even if the base address check would skip it
- `KYTY_LEONIDA_DELAY_MS` and `KYTY_LEONIDA_TIMEOUT_MS` (default 300000) adjust timing
- `KYTY_LEONIDA_NO_GUARD_PATCH=1` and `KYTY_LEONIDA_NO_SCRIPT_HOOK=1` are debugging switches

You can also put `KEY=VALUE` lines (`KYTY_*` keys only, `#` for comments) in `~/.config/KytyPS5-Beta/kyty_env.txt`. The loader applies that file at startup, which happens after Kyty has already read some of its settings. Anything read earlier, such as deferred VA completion, has to be set in the launcher instead.

### Known limits

- The menu's helper process (its name lists and `/data/leonida` files) is not reproduced yet, and one 4-byte control value is left unset. Kyty only mounts `/data` for homebrew folders.
- Some game patches still don't work.
- Pressing the menu key while the game is loading can hang it. We haven't tracked this down.

## Emulator changes from the base fork

Input and menus:
- A tabbed in-game menu (see [In-game menu](#in-game-menu)). LB/RB switch tabs and Start+Select closes it.
- Pads with no touchpad (Xbox layout, Steam Deck's virtual pad) click the PS5 touchpad with Back/Select. A DualSense keeps its real one.

Streaming and memory:
- AMPR fixes in `libAmpr.cpp`.
- Changes in the memory backend and VA handling, tested together with the patched kernel described below.

Audio:
- ACM decoder cap.
- The output cushion is 200 ms by default (`KYTY_AUDIO_LATENCY_MS`, 20 to 500) and the SDL device buffer is larger (`KYTY_AUDIO_DEVICE_FRAMES`, 256 to 16384, default 2048).
- After an underrun the output fades in over 5 ms instead of clicking back on, and the audio delivery thread runs at a higher priority (`KYTY_AUDIO_THREAD_PRIO=0` to disable).
- There is a rate control that stretches playback slightly to absorb short underruns. It shifts pitch a little, so you may prefer `KYTY_AUDIO_RATE_CTRL=0`.
- Crackle below about 30 fps is much rarer but not gone.

## Building from source

These steps follow [`docs/release/RELEASE-BUILD.md`](docs/release/RELEASE-BUILD.md) from the base project. The author builds incrementally in `build-fast`; a clean from-scratch build of this exact snapshot hasn't been run yet, so expect to fix a missing package or two.

You need Clang or GCC, CMake, Ninja, Git and the development packages for LZ4, Vulkan and XCB. The launcher needs the .NET 10 SDK. On CachyOS or Arch that is roughly:

```bash
sudo pacman -S --needed base-devel clang cmake ninja git lz4 vulkan-headers libxcb dotnet-sdk
```

Clone with submodules and build the emulator:

```bash
git clone --recursive https://github.com/tmghd272/KytyPS5-Native-BC-250-LeonidaMenu
cd KytyPS5-Native-BC-250-LeonidaMenu

cmake -S . -B build-fast -G Ninja -DCMAKE_BUILD_TYPE=Release \
  -DKYTY_ZARCHIVE_LZ4=ON -DKYTY_ZARCHIVE_FAST=ON -DKYTY_PORTABLE_LIBM=ON
cmake --build build-fast --target kyty_emulator > build.log 2>&1 && echo BUILD_OK
```

Redirecting to a log keeps the output readable. If the build fails, search it with `grep -E "error:" build.log`.

`KYTY_ZARCHIVE_LZ4=ON` is what lets the emulator read KYL4 (`.lz4.zar`) archives. The base project also builds a second `build-serial` tree with `-DKYTY_ZARCHIVE_FAST=OFF`, which the launcher uses for its Safe Launch mode. You only need it if you are packaging a full release.

Build the launcher:

```bash
dotnet publish beta/launcher/src/KytyPS5.Launcher/KytyPS5.Launcher.csproj \
  -c Release -r linux-x64 --self-contained false -o launcher-publish
```

### Trying your build

The simplest way is to start from a release AppImage and swap in your emulator binary:

```bash
./KytyPS5-Native-BC-250-0.1.1-x86_64.AppImage --appimage-extract
find squashfs-root -name 'kyty_emulator*'
```

Copy `build-fast/kyty_emulator` over the matching file `find` shows (keep a backup of the original), then start `squashfs-root/AppRun`. Close the emulator before you copy. Put the menu file next to the AppImage or point `KYTY_LEONIDA_MENU` at it.

Full release packaging, including the HLX helper and the AppDir overlay, is covered in [`docs/release/RELEASE-BUILD.md`](docs/release/RELEASE-BUILD.md) and [`beta/packaging/README.md`](beta/packaging/README.md).

## Test setup

One machine, so treat this as a starting point and not a guarantee.

- BC-250 on CachyOS with the `linux-cachyos-bc250` kernel from MastaG's package repo. Its explicit VA sync and deferred TLB flush removed most of the 1 to 3 second streaming pauses we saw on the stock kernel.
- `/etc/modprobe.d/bc250-amdgpu.conf`: `options amdgpu sched_policy=2 vm_update_mode=0 cwsr_enable=0`
- Kernel command line: `ttm.pages_limit=3670016`
- Launcher: Deferred VA completion set to the mode that matches the kernel, Vulkan present mode `Mailbox`.

Still open on this setup: texture pop-in while streaming, occasional mouth flicker, crackle at very low fps, and no GEM_VA2 in that kernel.

## User guide (base project, release 0.1.1)

KytyPS5 Native BC-250 0.1.1 is a portable, native PS5 emulator package for AMD BC-250 (GFX1013) with a controller-first launcher. It includes a game library, direct archive playback (extracted folders, standard `.zar`, and KYL4/LZ4 archives), per-game settings, per-game zswap shrinker control, native graphics options, executable-verified cheats, and offline contributor credits. This release targets **CachyOS BC-250 on x86-64-v3**.

### Start here

1. Download the AppImage (or `.tar.gz` archive) and `SHA256SUMS` from the 0.1.1 release.
2. In the download directory, make the AppImage executable and start it.

   ```bash
   chmod +x KytyPS5-Native-BC-250-0.1.1-x86_64.AppImage
   ./KytyPS5-Native-BC-250-0.1.1-x86_64.AppImage
   ```

3. In the launcher, choose **Add Game Folder**. Pick a directory containing `eboot.bin`, a supported archive, or the parent directory of your library. Then select a game and choose **Play**.
4. Start with **Dmorazasanchez**, **Game default** reconstruction, and frame generation **Off**. This gives you a baseline for that game and host. The launcher can close during play and reopen when the game exits.

Once the AppImage is executable, it can also open from a graphical file manager. Use the same AppImage as a non-Steam game's executable when adding it to Steam and leave forced Proton compatibility off. This is a Linux application. Proton is used separately by the optional HLX helper. A compatible Gamescope session supplies its own display environment. The main launch path runs as your normal user.

#### Verify or run without FUSE

If you downloaded both containers and the companion files, run the full checksum list. For a single AppImage download, select its line from the same list.

```bash
sha256sum -c SHA256SUMS
grep -F '  KytyPS5-Native-BC-250-0.1.1-x86_64.AppImage' SHA256SUMS | sha256sum -c -
```

If mounting the AppImage fails, use its extract-and-run mode. The TAR offers an extracted directory you can keep.

```bash
./KytyPS5-Native-BC-250-0.1.1-x86_64.AppImage --appimage-extract-and-run

tar -xzf KytyPS5-Native-BC-250-0.1.1-x86_64.tar.gz
./KytyPS5-Native-BC-250-0.1.1-x86_64/AppRun
```

Use the same options shown below with `AppRun` in the extracted directory.

### What's new in 0.1.1

- **Faster Helix hand-off and wider consolidated backend coverage.** Early release and early start overlap GPU work with the optional Helix helper (`KYTYPS5_HLX_EARLY=0` disables both). ASTRO BOT and Ghost of Yōtei now run Helix and native FSR 3.1 frame generation on the consolidated backend (`KYTYPS5_LEGACY_UPSCALER_BACKEND=1` restores 0.1.0 routing).
- **AMM memory reclamation, deferred VA batching, and automatic kernel fallbacks.** Unused 16 MiB automatic (AMM) GTT blocks are reclaimed under memory pressure, consecutive AMM map records coalesce under fail-closed deferred DRM timeline syncobj waits, and split 2 MiB entries automatically skip redundant remaps when the kernel advertises `amdgpu.bc250_prt_remainder_huge=Y` while safely retaining the emulator kept-part remap on older kernels.
- **CPU layout & opt-in real-time priorities.** PS5 CPU thread layout (`KYTY_THREAD_LAYOUT=1`) is enabled by default on 16-CPU hosts with an automatic fallback guard on hosts without CPUs 0–15. Real-time guest thread priorities (`KYTY_THREAD_RT`) are opt-in (off by default) to avoid starving kernel workers and softirqs.
- **Per-game zswap shrinker control.** Persistent per-game **Auto / Enabled / Disabled** setting in the launcher with an optional, narrowly scoped opt-in lease helper (`--install-zswap-helper` / `--uninstall-zswap-helper`) that restores the exact host policy on exit, crash, or helper restart.
- **Audio, archive, and upstream fixes.** Title-made ACM spectral filter decoding with bounded LRU caches, multichannel-to-stereo ITU-R BS.775 fold-down, pure-Python LZ4 fallback for KYL4 archive scanning, per-title PlayGo toggle, and gamepad/save/POSIX/CPU-limit fixes.
- **Expanded Developer settings and bundled cheats.** CPU scheduling, AMM VA batching, GTT demotion/packing, kept-part remap, and per-title PlayGo are directly configurable in Developer Settings alongside live kernel capability and zswap status reporting. Bundled executable-verified cheat files start off by default and preserve user choices across updates.

See [Changelog](CHANGELOG.md) and [Release Notes](docs/release/RELEASE-NOTES.md) for full details.

### Host requirements and validation

- **Hardware** is an AMD BC-250 with an x86-64-v3 CPU. Available cores, compute units, VRAM and GTT vary by board and host configuration.
- **Driver stack** is a BC-250-capable AMDGPU/KFD kernel, Mesa RADV, the Vulkan loader, and read/write access to the matching `/dev/dri/renderD*` and `/dev/kfd`. The host supplies GPU queues, memory mappings and synchronization. Newer kernels advertising `amdgpu.bc250_prt_remainder_huge=Y` (patch 0040/0039) are detected automatically; older kernels remain supported via automatic kept-part remap fallback.
- **Userspace** for the complete package imports glibc **2.44**, GLIBCXX **3.4.35**, and CXXABI **1.3.13**. The consolidated fast and serial cores (and zswap helper/lease tools) themselves import at most glibc **2.38**. Compatibility graphics and reference routes contribute to the higher package floor. The bundle includes .NET and Python.
- **Desktop and input** use the host display, audio and input services. Use X11 or an Xwayland-enabled session for the launcher. DualSense discovery depends on the system exposing the controller to SDL.

Validation used CachyOS BC-250 kernel `7.3.7-2.481-cachyos-bc250` (`bc250-fixes 1-5`), glibc 2.44 and Mesa RADV for GFX1013 on a 16 GB board (14 GiB GTT, 16 GB swapfile, `zswap.enabled=Y`, `zswap.shrinker_enabled=N`). The validation report covers build provenance, ABI audit, clean-XDG portability, launcher self-tests, ACM audio unit tests, zswap helper concurrency/recovery tests, and live multi-game regressions. [Validation report](docs/release/VALIDATION-0.1.1.md)

### Library and archives

| Input | Parallel reader | Compatibility reader |
|---|---|---|
| Extracted game directory with `eboot.bin` | Yes | Yes |
| Standard ZArchive with Zstandard blocks, `.zar` | Yes | Yes |
| KYL4 ZArchive with LZ4 blocks, `.zar`, `.lz4.zar`, or `.lz4` | Yes | Yes |

The two readers are available with the consolidated backend. **Parallel (Zstd / KYL4)** is the default and coalesces reads of compressed blocks. **Compatibility (serial)** reads the same formats through a simpler I/O path. Use the serial reader if you are investigating archive errors or streaming problems. The **Compatibility performance profile** and the **Compatibility archive reader** are separate settings.

The launcher reads title, version and artwork directly from a supported archive, including a game inside a nested directory. It caches the selected metadata and hands the original archive plus its nested path to the core. Archives can remain on an external drive. If a drive's mount path changes, add the library again under its new path. A standalone LZ4 stream needs conversion to a KYL4 ZArchive. Choose the consolidated backend for KYL4. The reference executables accept extracted games and their supported standard ZArchive inputs.

#### Create an archive

Use legally obtained, supported game data. Exzap ZArchive writes a standard archive from an extracted directory. Packwright 1.4.3 can stream supported PS5 debug packages into standard ZArchive without first creating a complete extracted game directory. Check the generated archive before relying on it.

```bash
zarchive /path/to/extracted-game /path/to/game.zar
packwright convert /path/to/supported-debug.pkg --to zar -o /path/to/game.zar
packwright verify /path/to/game.zar
```

A KYL4 archive needs a writer that explicitly emits the KYL4 format. The file extension alone does not change the codec. A standalone KYL4 converter remains outside the verified distribution. [Exzap ZArchive](https://github.com/Exzap/ZArchive) · [Packwright 1.4.3](https://github.com/itsmemac/Packwright/releases/tag/v1.4.3)

### Performance profiles

Open **Settings → Performance Profiles** for the global selection. To try a change on one game, open that game's settings. Use **Inspect configuration** for one profile or **Compare profiles** for the settings that differ.

| Profile | What it changes |
|---|---|
| **Dmorazasanchez** | Recommended starting point. Uses the consolidated defaults: block-aware AMM allocation, AMM GTT reclamation, deferred VA sync batching, PS5 CPU thread layout with opt-in RT off, and automatic kernel huge-PDE detection. |
| **MastaG** | Uses the smallest suitable contiguous AMM range and requests renderer unbind batching, presentation drain isolation, stream renewal after mapping changes, explicit synchronization and deferred VA completion. The core probes the driver before activating optional paths. Settings supported only by the MastaG reference engine are shown in Developer Settings. |
| **Superkeka Main** | Uses first-fit AMM allocation. Choose **Main** on the Superkeka card and apply it. |
| **Superkeka Dev** | Uses block-aware best-fit AMM allocation. Choose **Dev** on the same card and apply it. |
| **Compatibility** | Uses conservative memory mapping and batching settings, disables GEM_VA2 and deferred VA completion requests, and uses APR lookahead mode 0. |
| **Custom** | Starts with the consolidated defaults and applies your individual strategy choices. |

Both Superkeka variants request a transient per-game no-swap scope where the user session permits it. The system swap configuration stays in place. If the scope is unavailable, the host session policy applies.

A per-game profile can inherit the global configuration. **Restore profile defaults** returns the selected scope to its base strategy values. **Inherit global performance settings** clears the game-specific profile and strategy overrides. The active profile and manual overrides are visible in the launcher. If a driver feature falls back, the selected profile stays saved. Check Developer Settings and the launch log for the effective result.

#### Per-game zswap shrinker control (optional)

On 16 GB boards, some memory-intensive titles with HelixSR and frame generation benefit from enabling Linux's zswap shrinker during play, while other titles prefer it disabled. Because `/sys/module/zswap/parameters/shrinker_enabled` is a global kernel parameter, 0.1.1 provides a persistent per-game setting (**Auto / Enabled / Disabled**) backed by an optional, narrowly scoped opt-in helper service (`kyty-zswap-helper`):

- **Auto** enables the shrinker for Ghost of Yōtei and Demon's Souls, keeps it disabled for high-streaming titles configured in the policy table, and leaves the host policy unchanged for other titles.
- **No broad passwordless root or boot parameter changes.** The helper is strictly opt-in, runs with minimal privileges, validates every request, holds a global lease across GUI, Steam, and direct launches, avoids races with concurrent games, and restores the exact previous host value on normal exit, crash, failed launch, or helper restart.
- When the helper is not installed or the kernel does not expose zswap shrinker control, games launch normally with the existing host policy and the launcher displays the current status.

```bash
./KytyPS5-Native-BC-250-0.1.1-x86_64.AppImage --install-zswap-helper --dry-run
./KytyPS5-Native-BC-250-0.1.1-x86_64.AppImage --install-zswap-helper
./KytyPS5-Native-BC-250-0.1.1-x86_64.AppImage --uninstall-zswap-helper
```

#### Developer options and reference engines

- **Kernel capabilities** reports GEM_VA2, deferred TLB batching, huge PDE remainder (`bc250_prt_remainder_huge` patch 0040/0039), explicit synchronization, EOP, and live zswap shrinker/helper status.
- **CPU and scheduling** exposes **PS5 CPU thread layout** (`KYTY_THREAD_LAYOUT`: PS5 layout / Host split / Off) and **Guest real-time thread priorities** (`KYTY_THREAD_RT`: Off recommended / Opt-in FIFO/RR).
- **GPU memory management** exposes **Zswap shrinker**, **AMM GTT unused block demotion** (`KYTY_AMM_DEMOTE`), **AMM resident packing** (`KYTY_AMM_RESIDENT_PACK`), and **Split 2 MiB kept-part remap** (`KYTY_NATIVE_GPU_KEPT_REMAP`: Auto / Force On / Force Off).
- **APR and AMM asset streaming** exposes **AMM deferred VA sync batching** (`KYTY_AMM_VA_BATCH`), **AMM U1 map batching** (`KYTY_AMM_U1`), and APR lookahead modes 0–3 with normal, random, or sequential read advice.
- **Archive processing** exposes the **Parallel (Zstd / KYL4)** vs **Compatibility (serial)** reader and per-title **PlayGo** (`playgo` / `KYTY_PLAYGO_HACK`).
- **Reference executables** are separate MastaG and Superkeka Dev routes for technical comparison. Their saves are isolated from the default consolidated route.
- **Ray tracing and cheats:** Ray tracing is a separate option on supported routes. Bundled patches and cheats are version- and executable-checked against the installed title and start disabled by default.

### Graphics, reconstruction and frame generation

Three settings describe different parts of the graphics pipeline.

1. **Render resolution** controls the internal rendered image where the title allows it. With an HLX ratio preset, internal rendering is relative to the selected reconstruction output.
2. **Reconstruction output** is the image size produced by the selected upscaler. **Use screen resolution** follows the screen setting. A supported preset can reconstruct at an intermediate size such as 1440p or 1800p before output scaling.
3. **Display resolution and refresh rate** describe the presentation target. The compositor and display decide which output modes, HDR and VRR capabilities are available.

For a new title, start with **Game default** reconstruction. This lets the title use its native TAA or reconstruction path. After setup, **Automatic** can select HLX FSR 4 for a compatible title. **HLX / FSR 4** and **HLX / DLSS (Model E)** request specific methods. The launcher keeps the saved selection and reports the effective game-native fallback when a requested component is unavailable. Some resolution and reconstruction changes apply on the next launch.

#### Native FSR 3.1 frame generation

In **Upscaling & Frame Generation**, use **Frame Generation → FSR 3 · 2×** on a supported title. The core uses the game's depth and motion to insert a generated frame between rendered frames. **Automatic** can enable it below 50 rendered FPS where supported, and the core can pause it under memory pressure. A 30 FPS render rate with 2× frame generation can present around 60 FPS while the game logic and input still follow its rendered frames.

Some version-checked titles expose extra **Frame Generation Corrections**. The master switch controls four corrections together and keeps their individual choices. Depending on the verified title, you may see screen-edge correction, local shadow or vehicle correction, character and occluder correction, and temporal shadow stabilization. Local strength adjusts the local correction. Resolution-aware working buffers and 32-phase jitter, depth, motion, reactive mask, LOD and history corrections are used on the matching integration paths. These controls can differ by title and build.

#### Lossless Scaling frame generation

**Fixed 2×** doubles presentation frames. **Adaptive 60 FPS** aims for a 60 FPS presentation target. The two Lossless Scaling modes use the MAKO presentation layer and need a compatible `Lossless.dll` from your own Lossless Scaling installation. Kyty can detect it in a Steam library or import it explicitly:

```bash
./KytyPS5-Native-BC-250-0.1.1-x86_64.AppImage --setup-lossless "/path/to/Lossless.dll"
```

Choose one frame generator for troubleshooting. Active Lossless Scaling takes precedence over native FSR 3.1. If its DLL is unavailable, the launcher reports that the requested frame generation is off. Try the game with frame generation **Off** first if you see ghosting, uneven pacing, black screens or memory pressure.

### Set up optional HelixSR

You can play with game-native graphics before setting up anything here. The package bundles only the redistributable MIT HLX IPC helper (`beta/hlx-helper`); non-redistributable HelixSR FSR 4 and NVIDIA DLSS components are never bundled and are imported or generated locally by the user.

#### HLX FSR 4

1. Obtain the official **HelixSR 3.4.1 ZIP** and a compatible **Proton Wine 11** runtime. Use the Proton `files` directory that contains executable `bin/wine`. [HelixSR 3.4.1 ZIP](https://github.com/lonewolf0622/HelixSR/releases/download/v3.4.1/HelixSR-3.4.1.zip) · [CachyOS Proton](https://github.com/CachyOS/proton-cachyos)
2. Register Proton and import the ZIP. Keep the Proton directory in place because Kyty registers it by path.

   ```bash
   ./KytyPS5-Native-BC-250-0.1.1-x86_64.AppImage --import-upscalers \
     --proton "/path/to/Proton/files" \
     --helix-zip "/path/to/HelixSR-3.4.1.zip"
   ```

3. The importer checks Proton Wine's major version and verifies the ZIP hash. It copies the selected Vulkan and DX12 FSR files and notices into your Kyty data directory. Check `--doctor`, choose **HLX / FSR 4** or **Automatic** for a compatible game, then check its launch log for the effective graphics path.

The official ZIP SHA-256 is `31ab3fcee0aa385712c123c6717dc579c60aeaeff40f705dbe91753f96ac46da`. Pass the original release ZIP to the importer. If Proton moves, register its new `files` path. A successful import confirms local file availability. A game launch provides the evidence that the route initialized.

#### HLX DLSS Model E

Register Proton and have the same official HelixSR ZIP available. Run this explicit setup from a terminal:

```bash
./KytyPS5-Native-BC-250-0.1.1-x86_64.AppImage \
  --setup-helix-dlss "/path/to/HelixSR-3.4.1.zip"
```

HelixSR can prompt before obtaining NVIDIA components. Its setup generates the network locally and places the result under the Kyty user data directory. The optional desktop shortcut also opens setup in a terminal and asks for the ZIP path. When setup succeeds, choose **HLX / DLSS (Model E)** for the applicable title and restart the game. A game launch does not initiate a network download or substitute FSR 4 for missing DLSS. See the startup log for the recorded fallback if initialization fails.

### Controller, operation and troubleshooting

- Use the DualSense PS button to open the in-game controls where supported. In the launcher, use the D-pad and confirm/back buttons. On a keyboard, use arrows, Enter and Escape. `F3` opens settings, `F4` opens the library, `F10` opens session controls, and `F11` toggles fullscreen.
- **The launcher fails to start.** Run it from a terminal so you can see the error. Try the TAR's `AppRun` if FUSE mounting fails.
- **The library skips an archive.** Check that the input exists, the mount path is stable, the archive is complete, and its content matches the codec. Try adding it directly. For playback failures, try **Compatibility (serial)** on the consolidated backend.
- **The game fails to initialize graphics.** Run the doctor. Check RADV selection, render-node access and KFD access. Try the **Compatibility** profile or start the launcher with the Safe Launch environment setting below to see whether optional paths are involved. A host without the required AMDGPU/KFD features needs a suitable host configuration.
- **A setting did not take effect.** Check the game-specific profile, the selected executable and its log. Reopen the game after changing startup-only graphics settings. The title, version and capability checks can determine which controls apply.

#### Desktop shortcut and Safe Launch

```bash
./KytyPS5-Native-BC-250-0.1.1-x86_64.AppImage --install-desktop
KYTYPS5_SAFE_LAUNCH=1 ./KytyPS5-Native-BC-250-0.1.1-x86_64.AppImage
```

The desktop shortcut points to the current AppImage location. Run the installer again if you move it. Safe Launch selects the consolidated serial archive reader and disables optional graphics injection for launches in that session. Start the launcher again normally to return to your saved choices.

#### Diagnostic commands and optional host preparation

```bash
./KytyPS5-Native-BC-250-0.1.1-x86_64.AppImage --doctor
./KytyPS5-Native-BC-250-0.1.1-x86_64.AppImage --doctor --json
./KytyPS5-Native-BC-250-0.1.1-x86_64.AppImage --collect-report
./KytyPS5-Native-BC-250-0.1.1-x86_64.AppImage --install-zswap-helper --dry-run
./KytyPS5-Native-BC-250-0.1.1-x86_64.AppImage --prepare-system --status
./KytyPS5-Native-BC-250-0.1.1-x86_64.AppImage --prepare-system --dry-run
```

The doctor reads CPU and GPU information, render and KFD access, kernel capabilities (including `bc250_prt_remainder_huge` and zswap shrinker helper state), memory and swap, and available session information. `--collect-report` saves a local diagnostic archive. Review it before sharing because logs can contain system details and paths. `--prepare-system --status` and `--prepare-system --dry-run` show the optional managed host presets. Applying those presets requires administrator access and a reboot. `--prepare-system --revert` reverses the managed preset changes. Skip these preparation commands on a correctly configured host.

### Saves, updates and offline use

| Location with default XDG paths | Contents |
|---|---|
| `~/.config/KytyPS5-Beta` | Library settings, profiles, per-game selections, mods, patches and launch logs |
| `~/.local/share/KytyPS5-Beta/runtime/_SaveData` | Consolidated game saves |
| `~/.local/share/KytyPS5-Beta/reference-runtime` | Per-reference writable game data |
| `~/.local/share/KytyPS5-Beta` | Patches, auxiliary data and optional graphics imports |
| `~/.cache/KytyPS5-Beta` | Archive metadata and artwork cache |

The active XDG variables override these defaults. To update, quit the launcher and replace the AppImage or extracted directory. Keep the XDG directories to retain your choices and saves. The launcher, library and core work offline with local game data and an already configured host. Optional setup is separate.

### Contributors and source

KytyPS5 Native builds on the original Kyty work, Superkeka's KytyPS5-Native project, MastaG's BC-250 additions, and Lonewolf0622's HelixSR. **Tributes & Credits** presents the three original odes and formal credits offline. [Changelog](CHANGELOG.md) · [Validation report](docs/release/VALIDATION-0.1.1.md) · [Source provenance](docs/release/SOURCE-PROVENANCE.md) · [Build guide](docs/release/RELEASE-BUILD.md) · [Third-party notices](beta/packaging/THIRD-PARTY.md)

## Documentation

All documentation except this README and the changelog lives under [`docs/`](docs/README.md).

| Document | What it covers |
|---|---|
| [Documentation index](docs/README.md) | Everything below, with a short description of each file |
| [CHANGELOG.md](CHANGELOG.md) | Release history |
| [docs/release/](docs/release/) | Release build guide, release notes, source provenance and validation reports |
| [docs/AUTO_UPSCALER.md](docs/AUTO_UPSCALER.md) | Automatic upscaler and frame-generation integration |
| Technical notes in [`docs/`](docs/README.md) | Native GPU, shader, SteamOS and per-game investigations |
| [beta/packaging/](beta/packaging/README.md) | Packaging scripts and the third-party inventory |

## Credits and licence

- [Kyty](https://github.com/InoriRus/Kyty) by InoriRus and contributors, the original emulator (MIT, see `LICENSES/Kyty-MIT.txt`)
- [superkeka/KytyPS5-Native](https://github.com/superkeka/KytyPS5-Native), the native PS5 project this line traces back to. Several fixes here were adapted from it.
- [MastaG/KytyPS5-Native](https://github.com/MastaG/KytyPS5-Native) and [MastaG/bc250-emulators](https://github.com/MastaG/bc250-emulators), for the BC-250 integrations and the patched kernel package
- dmorazasanchez/KytyPS5-Native---BC-250-HelixSR-, the fork this repo is based on
- [HelixSR](https://github.com/lonewolf0622/HelixSR) and [ZArchive](https://github.com/Exzap/ZArchive), used by the base project
- The Leonida mod menu, by its own authors

Licensed under GPL v2 (`LICENSE`), with Kyty's MIT notice kept in `LICENSES/`. [`docs/release/SOURCE-PROVENANCE.md`](docs/release/SOURCE-PROVENANCE.md) lists the exact upstream revisions.
