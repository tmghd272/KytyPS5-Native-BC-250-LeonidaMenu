# Changelog

All notable changes to **KytyPS5 Native BC-250** are documented in this file.

## [0.1.1] - 2026-12-06

### Added
- **Per-game zswap shrinker control (`Auto` / `Enabled` / `Disabled`):**
  - Persistent per-game launcher setting with live host and helper status reporting in the UI and `--doctor --json`.
  - Narrowly scoped, opt-in privileged helper (`kyty-zswap-helper`) and lease client (`kyty-zswap-lease`) installed via `--install-zswap-helper` and removed via `--uninstall-zswap-helper`.
  - Global lease management across GUI, Steam, and direct launch paths with exact previous-value restoration on normal exit, crash, failed launch, or helper restart; graceful fallback when zswap or the helper is unavailable.
  - Default `Auto` policy enables the shrinker for Ghost of Yōtei (`PPSA26344`) and Demon's Souls (`PPSA01341`), disables it for GTA VI (`PPSA38500`), and leaves the host policy unchanged for other titles.
- **Developer settings controls and kernel capability probes:**
  - Exposed CPU scheduling (`KYTY_THREAD_LAYOUT`, opt-in `KYTY_THREAD_RT`), AMM deferred VA sync batching (`KYTY_AMM_VA_BATCH`, `KYTY_AMM_U1`), GPU memory management (`KYTY_AMM_DEMOTE`, `KYTY_AMM_RESIDENT_PACK`, `KYTY_NATIVE_GPU_KEPT_REMAP`), and per-title PlayGo (`playgo`) in Developer Settings.
  - Added live **Huge PDE remainder (patch 0040/0039)** and **Zswap shrinker** rows to the Developer Kernel Capabilities view.
- **Bundled executable-verified cheats and patches:**
  - Included version- and SHA-256-verified cheat files (all entries initially off) for Demon's Souls (8), Marvel's Wolverine (12), ASTRO BOT (7), Ghost of Yōtei (11), and GTA VI (48, incorporating 12 additional verified entries from VI-Patch 1.9.4 with symmetric conflict metadata).
  - Non-destructive update merging preserves user toggles/custom entries and backs up previous files to `_Patches/.backup`.
- **Diagnostic and archive improvements:**
  - `KYTY_LOG_OPEN` APR resolution, `stat`, and `ENOENT` diagnostics (from Superkeka `#53`).
  - Pure-Python `_lz4_block` fallback alongside fast `liblz4` in `tools/upscaler-scan/kyty_upscaler_scan/gamefs.py` for KYL4 (`.lz4.zar`) archive metadata reading (from MastaG `ff208a4`).

### Changed
- **Faster HelixSR hand-off and wider consolidated backend coverage:**
  - Early release and early start overlap GPU work with the optional MIT `hlx_server` helper (`KYTYPS5_HLX_EARLY=0` disables both).
  - ASTRO BOT and Ghost of Yōtei now run HelixSR and native FSR 3.1 frame generation on the consolidated backend (`KYTYPS5_LEGACY_UPSCALER_BACKEND=1` restores 0.1.0 routing). Demon's Souls and Marvel's Wolverine keep their 0.1.0 compatibility backend defaults.
- **AMM GTT reclamation and deferred VA sync batching (Superkeka `#61` + telemetry fix):**
  - Unused 16 MiB automatic (AMM) GTT blocks are reclaimed back to sparse memfd holes under memory pressure, with resident packing and host RAM bounds.
  - Consecutive AMM map records coalesce under fail-closed 2000 ms deferred DRM timeline syncobj waits (`KYTY_AMM_VA_BATCH=1` default, `KYTY_AMM_U1=1` selectable, K2 off).
  - Fixed `KYTY_AMM_STATS` telemetry counter bypass in the `KYTY_AMM_VA_BATCH` path so real page-table wait, flush, and batch metrics are reported accurately.
- **Automatic kernel huge-PDE detection with old-kernel fallback (MastaG `83ea9ef` + `0a77a67`):**
  - Kept-part remap on split 2 MiB entries stays enabled on older kernels and is skipped automatically only when `/sys/module/amdgpu/parameters/bc250_prt_remainder_huge` is `Y`; explicit `KYTY_NATIVE_GPU_KEPT_REMAP=1|0` overrides are preserved.
- **PS5 CPU thread layout with opt-in real-time priorities (Superkeka `68b5d8f` / `e150394` / `611075a`):**
  - 16-CPU (`0-15`) host guard prevents invalid affinities on non-16-CPU hosts.
  - `KYTY_THREAD_LAYOUT=1` enabled by default; `KYTY_THREAD_RT=0` (opt-in `=1`) based on measured frame-time, page-table wait, and GPU watchdog stability wins without requiring `ksoftirqd` FIFO 99 elevation.
- **ACM audio and multichannel stereo fold-down (MastaG `b80e0b8` / `7a9d909` + Superkeka `23f827df` / `d61859794`):**
  - Title-made ACM spectral filter decoding with record-time descriptor snapshots and bounded LRU caches (`max=256` on histories/filters/title-filters) plus eviction diagnostics.
  - Fixed an upstream address-reuse misclassification bug in `g_acm_fft_slots` by tagging slots with `(block_size, acm_block_tag)` and a 1024-entry LRU cap.
  - Multichannel-to-stereo ITU-R BS.775 fold-down keeping fronts intact (`KYTY_AUDIO_CHANNELS=2|6|8` override).
- **Upstream stability fixes:**
  - Gamepad remap no longer closes the game; eliminated 1-second SDL pad stalls; PS5 save-data sync export; POSIX `rename` export; startup CPU-time limit lift; built-in upscaler profile scoping; `KYTY_PLAYGO_HACK=1` support; ASTRO BOT elapsed-time fix; GTA VI focus/slow-motion `keep_taa_flag`.

## [0.1.0] - 2026-12-03

- Initial portable BC-250 release with consolidated parallel Zstd/KYL4 archive reader, controller-first Avalonia launcher, per-game graphics settings, native FSR 3.1 frame generation with version-checked corrections, optional HelixSR import/setup, and offline contributor tributes.
