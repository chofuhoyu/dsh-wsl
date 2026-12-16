# Changelog

## [Unreleased]

### Changed

- Replace the tray's stock WinForms right-click menu with an owner-drawn modern flyout: grouped status and actions, vector icons, real toggle switches, an inline tools panel, Windows light/dark theme support, per-monitor DPI scaling, and full keyboard navigation.

### Fixed

- **Reopen while the tray is still running no longer leaves Edge spinning on `127.0.0.1`.** A closed Edge window now waits for its previous browser process to exit before a new one is launched; the new window opens at the position saved in its own Edge profile, is brought to the foreground (including a foreground-permission handoff from the desktop-shortcut second instance), and is checked for the loaded page title. A window stuck at the URL title is refreshed automatically. If DSH's Node event loop is wedged while its process still looks running, the tray's HTTP health check detects it, restarts the WSL service automatically (up to two recovery attempts) and opens the new URL. HTTP probes drain the full response so they can never wedge the server themselves.
- **No more hard-coded secondary-display placement or startup flash on the primary display.** The launcher no longer picks the largest secondary monitor or calls `SetWindowPos` on a newly created DSH window. Instead it passes Edge's own saved app-window placement (`browser.app_window_placement`) at launch via `--window-position` and `--window-size`, so the window is created directly at the user's last chosen position and size on any display; when no usable saved placement exists, Windows/Edge chooses the initial position. The startup card picks the same display as that placement (falling back to the primary display), so it stays with the Edge window wherever the user normally keeps it.
- Eliminate the one-frame flicker in the lower half of the tray menu when expanding or collapsing “工具与日志”: each frame (including rounded corners and shadow) is now composited offscreen and swapped in atomically through a single layered-window update.
- Disable Edge's page-translation offer in the dedicated app profile, so DSH no longer triggers a "translate this page to Chinese?" bubble on opening.
- Replace the low-resolution 64 px icon with a high-resolution, multi-size icon derived from the DeepSeek Harness desktop app's 1024 px artwork, decorated with an orange `WSL` badge.

### Added

- `scripts/render-icon.py` to regenerate the badged `.ico` from the bundled desktop artwork.
- Immediate, non-activating startup feedback card: it acknowledges a double-click right away with “正在启动 WSL 中的 DSH”, reports each startup stage while WSL prepares and launches DSH, stays visible while the Edge window is being created, then dismisses itself. It appears on the display where the next DSH window will open (its last saved placement, or the primary display when there is none), follows the Windows light/dark theme and per-monitor DPI, and turns into a click-to-dismiss error card with the failure reason if startup fails. `--background` startup does not show it.

## [0.1.0] - 2026-12-15

### Added

- Self-contained Windows WinForms tray application for DeepSeek Harness running in WSL2.
- Single desktop shortcut and single-instance tray with DSH icon; clicking the tray opens or focuses the DSH window.
- Tray menu for opening, restarting, stopping, updating, and exiting DSH, plus startup-in-background, logs/settings, and desktop shortcut recreation.
- Edge `--app` window with an isolated Edge profile, so DSH opens without tabs, favorites, or extensions.
- WSL-side helper that installs a managed Node.js (official archive with SHA256 verification), npm-installed DSH, and pnpm under `~/.local/share/dsh-wsl`, without sudo.
- Automatic "latest DSH" check before launch, with offline fallback to the installed version, plus explicit update checks that restart the service when needed.
- Process supervision using a PID file and process start-time verification; stops only the DSH process launched by this app.
- Dashboard-free control commands: `--background`, `--show`, `--stop`, `--restart`, `--update`, `--exit`, plus shortcut maintenance commands.
- `install.ps1` with install, optional autostart, and uninstall support.
- GitHub Actions workflow that builds the single-file exe and publishes releases for `v*` tags.
