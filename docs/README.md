# Documentation

The project README is at the [repository root](../README.md). The release history is in [CHANGELOG.md](../CHANGELOG.md).

## Release records

Build, release and verification documents for the packaged AppImage, in [`release/`](release/).

| Document | What it covers |
|---|---|
| [RELEASE-BUILD.md](release/RELEASE-BUILD.md) | Source build and the validated-AppDir overlay used for packaging |
| [RELEASE-NOTES.md](release/RELEASE-NOTES.md) | Release notes for 0.1.1 |
| [SOURCE-PROVENANCE.md](release/SOURCE-PROVENANCE.md) | The exact upstream revisions and local patches this build is made from |
| [VALIDATION-0.1.1.md](release/VALIDATION-0.1.1.md) | Validation report for release 0.1.1 |
| [VALIDATION.md](release/VALIDATION.md) | Validation report for the 0.1.0 candidate |

## Features

| Document | What it covers |
|---|---|
| [AUTO_UPSCALER.md](AUTO_UPSCALER.md) | Automatic upscaler and frame-generation integration |
| [notification-localization.md](notification-localization.md) | Notification localization |

## Native GPU and shaders

| Document | What it covers |
|---|---|
| [native-gpu-streamed-dcbs.md](native-gpu-streamed-dcbs.md) | Streamed DCBs: the GPU starts while the translation goes on |
| [native-gpu-hang-debugging.md](native-gpu-hang-debugging.md) | Debugging native GPU hangs on the BC-250 |
| [native-integer-instructions.md](native-integer-instructions.md) | Native shader instruction replacements |
| [ps5-legacy-gcn-mode.md](ps5-legacy-gcn-mode.md) | PS4 games on the PS5 GPU ("legacy mode") and what of it applies to the BC-250 |

## Platforms and packaging

| Document | What it covers |
|---|---|
| [steamos-appimage-path-audit.md](steamos-appimage-path-audit.md) | SteamOS AppImage packaging and path audit |
| [steamos-bc250-minimal-mode.md](steamos-bc250-minimal-mode.md) | SteamOS BC-250: original PS5 Minimal Mode recovery |
| [../beta/packaging/README.md](../beta/packaging/README.md) | Packaging scripts |
| [../beta/packaging/THIRD-PARTY.md](../beta/packaging/THIRD-PARTY.md) | Bundled runtime components and optional imports |

## Per-game notes

| Document | What it covers |
|---|---|
| [ghost-of-yotei-additional-content.md](ghost-of-yotei-additional-content.md) | Ghost of Yōtei: infinite loading spinner and additional-content registrations |

## Other files

[`screenshots/`](screenshots/) holds the images used in the docs, and `native-integer-validation.json` holds the data behind the native shader instruction notes.
