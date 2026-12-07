# KytyPS5 Native BC-250 0.1.1

Version 0.1.1 integrates validated memory-management, scheduling, kernel-capability, audio, archive, and per-game zswap shrinker improvements alongside a faster HelixSR hand-off, wider consolidated backend coverage, Developer controls, and executable-verified cheats.

## Highlights

- **Faster HelixSR hand-off & wider consolidated backend coverage.**
  - Early release and early start overlap GPU work with the optional MIT `hlx_server` helper (`KYTYPS5_HLX_EARLY=0` disables both).
  - ASTRO BOT and Ghost of Yōtei now run HelixSR and native FSR 3.1 frame generation on the consolidated backend alongside GTA VI (`KYTYPS5_LEGACY_UPSCALER_BACKEND=1` restores 0.1.0 routing; `=0` forces the consolidated backend).
  - Demon's Souls and Marvel's Wolverine retain their 0.1.0 compatibility backend defaults for Helix.
- **AMM GTT reclamation, deferred VA sync batching, and telemetry fix (Superkeka `#53` & `#61`).**
  - Unused 16 MiB automatic (AMM) GTT blocks are reclaimed back to sparse memfd holes under memory pressure, with resident packing and host RAM bounds.
  - Consecutive AMM map records coalesce under fail-closed 2000 ms deferred DRM timeline syncobj waits (`KYTY_AMM_VA_BATCH=1` default, `KYTY_AMM_U1=1` selectable, K2 off).
  - Fixed a telemetry counter bypass in `KYTY_AMM_VA_BATCH` so `KYTY_AMM_STATS=1` reports accurate page-table waits, flushes, and batching metrics.
- **PS5 CPU thread layout with opt-in real-time priorities (Superkeka `68b5d8f`, `e150394`, `611075a`).**
  - `KYTY_THREAD_LAYOUT=1` partitions guest and host threads cleanly on 16-CPU hosts with an automatic fallback guard on hosts without CPUs 0–15.
  - `KYTY_THREAD_RT=0` (opt-in `=1`) avoids starving kernel workers and softirqs. In matched uncapped 1440p/4K testing on `7.3.7-2.481`, `LAYOUT=1, RT=0` delivered higher FPS (`33.40` vs `32.75–33.19`), `-48.5%` page-table wait (`14.67` vs `28.48 ms/s`), lower AMM/APR latency (`p99 <13 ms` vs `524 ms` spikes under `RT=1`), and clean Ghost of Yōtei Helix startup without requiring `ksoftirqd` FIFO 99.
- **Automatic kernel huge-PDE remainder detection with old-kernel fallback (MastaG `83ea9ef` + `0a77a67`).**
  - On kernels advertising `/sys/module/amdgpu/parameters/bc250_prt_remainder_huge=Y` (BC-250 patch `0040`/`0039`, e.g. `7.3.7-2.481`), Kyty skips redundant kept-part GEM_VA remaps on split 2 MiB entries.
  - On older kernels (such as `7.3.7-2.475` or `7.3.7-2.469`), Kyty automatically retains the safe kept-part remap. Explicit `KYTY_NATIVE_GPU_KEPT_REMAP=1|0` overrides remain supported.
- **Per-game zswap shrinker control with opt-in helper.**
  - Persistent per-game launcher setting (**Auto / Enabled / Disabled**) with live status reporting in the launcher UI and `--doctor --json`.
  - **Auto** enables the shrinker for Ghost of Yōtei (`PPSA26344`) and Demon's Souls (`PPSA01341`), disables it for GTA VI (`PPSA38500`), and leaves the host policy unchanged for other titles.
  - Opt-in `--install-zswap-helper` / `--uninstall-zswap-helper` installs/removes a narrowly scoped systemd helper (`kyty-zswap-helper`) using global leases and exact previous-value restoration across normal exit, crash, failed launch, and helper restart. No broad passwordless root or boot-parameter changes are required; when not installed or unsupported, games run normally under the host policy.
- **Audio, archive, and upstream improvements.**
  - Title-made ACM spectral filter decoding (MastaG `b80e0b8` + Superkeka `23f827df`) with selective LRU cache caps (`256`, Superkeka `d61859794`) and a fix for an upstream freed-address reuse misclassification bug in `g_acm_fft_slots` (`AcmConvReverbTests` 7/7 pass async & sync).
  - Multichannel-to-stereo ITU-R BS.775 fold-down keeping fronts intact (MastaG `7a9d909`, `KYTY_AUDIO_CHANNELS` override).
  - KYL4 (`.lz4.zar`) archive scanner keeps fast `liblz4` and adds a pure-Python `_lz4_block` fallback (MastaG `ff208a4`).
  - Per-title `KYTY_PLAYGO_HACK=1` / `playgo` setting (MastaG `6abab486`), ASTRO BOT elapsed-time fix, gamepad remap crash fix, SDL pad stall fix, PS5 save-data sync export, POSIX `rename`, CPU-time limit lift, built-in upscaler profile scoping, and GTA VI `keep_taa_flag`.
- **Developer Settings & bundled verified cheats.**
  - CPU scheduling, AMM VA batching, GTT demotion/packing, kept-part remap, zswap shrinker, PlayGo, and live kernel capability probes (`bc250_prt_remainder_huge`, zswap) are directly accessible in Developer Settings.
  - Bundled, executable-verified cheat files (all entries initially off) preserve user toggles and custom entries across updates (backups in `_Patches/.backup`):

  | Game | Verified entries (all off by default) |
  |---|---|
  | Demon's Souls (`PPSA01341` `01.007.000`) | 8 |
  | Marvel's Wolverine (`PPSA03671` `01.001.005`) | 12 (incl. 60 FPS) |
  | ASTRO BOT (`PPSA21567` `01.018.000`) | 7 (incl. non-RT renderer & texture-memory options) |
  | Ghost of Yōtei (`PPSA26344` `02.002.000`) | 11 |
  | GTA VI (`PPSA38500` `01.002.001`) | 48 (incl. 60/40/Unlock FPS, No Motion Blur, No Bloom, No Camera Shake, No Dark Edges, Skip intro logos, Close game fix, Weather fix, Gore/Dismemberment, etc.) |

  - Sources: TeeKay87/HEN-Cheats-Collection, ZiZc3/VI-Patch 1.9.4, KytyPS5-Modules, and our own ports. Authors are credited in each file.

## Containers & Installation

- **AppImage:** `KytyPS5-Native-BC-250-0.1.1-x86_64.AppImage` (`chmod +x` and run, or use `--appimage-extract-and-run` without FUSE).
- **Portable archive:** `KytyPS5-Native-BC-250-0.1.1-x86_64.tar.gz` (extract and run `./AppRun`).
- **Source archive:** `KytyPS5-Native-BC-250-0.1.1-source.tar.gz`.
- **Checksums & records:** `SHA256SUMS`, `BUILD-MANIFEST.json`, `ELF-ABI.json`, `VALIDATION-0.1.1.md`, `CHANGELOG.md`.

No games, private saves, console firmware, keys, DLSS models, HelixSR 3.4.1 non-redistributable ZIP files, or commercial Lossless Scaling DLLs are bundled. See `README.md` for optional `--import-upscalers`, `--setup-helix-dlss`, `--setup-lossless`, and `--install-zswap-helper` commands.

## Known limitations

- `/sys/module/zswap/parameters/shrinker_enabled` is a global Linux kernel parameter, not process-local. Per-game switching requires opting in to `--install-zswap-helper`; without it (or on kernels without zswap shrinker support), games safely keep the existing host policy.
- On 16 GB boards, running Ghost of Yōtei or Demon's Souls with HelixSR and FSR 3 frame generation at **Ultra Quality** presets can exceed available memory; **Performance** presets with per-game zswap shrinker enabled are verified stable.
- Multi-hour endurance sessions have not been formally benchmarked for every title.
- Demon's Souls' rare pre-existing startup GPU stall (exit 70) predates 0.1.1.
- Full verification details and measured metrics are in [VALIDATION-0.1.1.md](VALIDATION-0.1.1.md).
