# Changelog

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
