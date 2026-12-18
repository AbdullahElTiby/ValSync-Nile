# Changelog

All notable changes to VALSYNC Nile are documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [v1.2.0] - 2026-12-18

### Added

- **Voice-only mode**: pick **Off — voice only** under **Websites** to fix game
  voice chat without turning on the website bypass — aimed at gamers who only
  need voice working.
- **Diagnostics logging**: setup and service actions are written to
  `C:\ProgramData\ValSync-Nile\valsync.log`, with a **Logs** link in the app.
- **Built-in blacklist editor**: **Edit list** link for Mode 6 opens
  `egypt-blacklist.txt` directly from the app.
- **Update check**: clicking the version number in the app checks GitHub
  Releases and notifies you when a newer release is available.
- **Service auto-restart recovery**: `ValSync` and `ValSync-Voice` are
  configured to restart automatically if they stop unexpectedly.
- **Accurate multi-service status**: the app reports the real state of both
  services instead of trusting a single flag.
- **Cancelable, offline-aware auto-detect**: Auto mode can be cancelled mid-run
  and detects when the PC is offline instead of waiting through every test.
- **Single-instance window focus**: launching the app again focuses the
  existing window instead of opening a second copy.
- **DPI scaling & keyboard accessibility**: fixed font/control DPI scaling and
  added Tab focus, keyboard shortcuts, and screen-reader roles across the GUI.
- **EXE version metadata** on `VALSYNC-Nile.exe`.
- **Verification and release pipeline**: automated verification tests plus a
  GitHub Actions release workflow that builds the EXE, generates
  `SHA256SUMS.txt`, and publishes release assets.
- **License files**: MIT `LICENSE` for VALSYNC Nile's own code and
  `voice/licenses/LICENSE-cygwin.txt` covering the bundled Cygwin runtime
  (LGPLv3+ with the Cygwin linking exception), both embedded in the EXE.
- **Issue templates**: structured bug report and Egyptian ISP compatibility
  report templates.

### Changed

- **WinDivert 1.4 driver cleanup and safe upgrades**: stops `WinDivert`,
  `WinDivert1.4`, and `WinDivert14` drivers before upgrading extracted files,
  verifies extracted binary hashes under hardened `ProgramData` ACLs, and
  removes all three drivers cleanly on uninstall.
- **Batch script improvements**: added admin check to `quick_start.cmd`, live
  service status to `valsync_nile.cmd`, voice-only option, deletion wait,
  `sc failure`/`sc failureflag` recovery, and `sc create`/`sc start` error
  checks in `service_install.cmd`, plus `WinDivert1.4` cleanup in
  `service_remove.cmd`.
- `README.md` updated with voice-only mode, logs, edit list, update check,
  download verification with `SHA256SUMS.txt`, and an Egyptian ISP
  compatibility guide, in both English and Arabic.

## [v1.1.0] - 2026-10-25

### Added

- **VALSYNC Nile Windows setup GUI**: a single-file `VALSYNC-Nile.exe` that
  embeds GoodbyeDPI, zapret `winws`, WinDivert, the profile scripts, the
  blacklist, fonts, and license files.
- **Auto-detect**: automatically tests website modes against blocked sites and
  selects the first one that works.
- **English / Arabic UI** with full right-to-left (RTL) layout support.
- **Game voice chat levels**: Light (Discord voice, WhatsApp/Telegram calls)
  and Full (adds Valorant/Vivox and all UDP voice).
- **Service management** for `ValSync` and `ValSync-Voice`, including
  optional start with Windows and one-click uninstall.

## [v1.0.0] - 2026-10-25

### Added

- Initial release: batch scripts for Egyptian ISPs.
- **GoodbyeDPI 0.2.2** with 6 website profiles (including a blacklist-only
  Mode 6 using `egypt-blacklist.txt`).
- **zapret winws v72.13** with 2 voice profiles (Light and Full) plus its
  WinDivert 2.2 driver.
- Service installation and removal scripts, quick start, and profile
  configuration files.
