# PCMan.Linux Architecture (Avalonia UI — v2.31.0)

> Companion Windows WPF-UI edition: **[PCMan](https://github.com/abdelrahmanabuzed-onepice/PCMan)** (`v2.31.0`)

## 1. Solution & MVVM Structure

`PCMan.Linux.sln` targets **.NET 8** (`net8.0`) with **Avalonia UI 11** and `CommunityToolkit.Mvvm`, enabling cross-distribution desktop execution and cross-platform CI testing:

```
PCMan.Linux/
├── Program.cs                      # Avalonia desktop entry point
├── App.axaml(.cs)                  # Application lifecycle & MainWindow/MainViewModel wiring
├── MainWindow.axaml(.cs)           # Cyan/Obsidian dashboard UI with compiled bindings
├── Models/LinuxModels.cs           # Immutable records (LinuxSnapshot, LinuxProcessItem, LinuxGameItem, LinuxDriveItem)
├── Interfaces/ILinuxSystemService.cs # Service contract for decoupled ViewModel unit testing
├── Services/LinuxSystemService.cs  # /proc, /sys, hwmon, DRM/NVIDIA, powerprofilesctl, Steam, journalctl/dmesg
├── Helpers/LinuxTelemetryHelper.cs # Pure parsers, health score, thermal status, formatting & log sanitization
├── ViewModels/MainViewModel.cs     # Observable telemetry state & RelayCommands (2s DispatcherTimer)
└── PCMan.Linux.Tests/              # xUnit test suite (net8.0) covering helpers & MainViewModel on Linux/Windows CI
```

---

## 2. Linux Telemetry Pipeline (`/proc`, `hwmon`, & GPU)

`LinuxSystemService.GetSnapshotAsync()` aggregates telemetry with graceful cross-distro fallbacks:

1. **Distribution & Privileges**:
   - Reads `PRETTY_NAME` from `/etc/os-release` (`LinuxTelemetryHelper.ParseOsReleasePrettyName`).
   - Checks root status via `id -u`.
- **CPU Load, Model & Clock**:
  - Reads model string from `/proc/cpuinfo` (`ParseCpuModelName`).
  - Computes aggregate CPU load from `/proc/stat` deltas including `user`, `nice`, `sys`, `idle`, `iowait`, `irq`, `softirq`, and `steal` under `_cpuStatLock` (`ParseProcStatCpuLoad`).
  - Reads live frequency from `/sys/devices/system/cpu/cpu0/cpufreq/scaling_cur_freq` (kHz -> MHz), falling back to `/proc/cpuinfo` `cpu MHz` average.
3. **Thermals & Fans (`hwmon` -> `thermal_zone` fallback)**:
   - Scans `/sys/class/hwmon/hwmon*/temp*_input` (millidegrees C -> °C, `10–120 °C` range), prioritizing `k10temp`, `coretemp`, and `zenpower` CPU drivers, and scans `fan*_input` for RPM.
   - Falls back to `/sys/class/thermal/thermal_zone*/temp` if no `hwmon` sensor reports a temperature.
4. **GPU Telemetry**:
   - Primary: `nvidia-smi --query-gpu=...` CSV output (`ParseNvidiaSmiCsv`).
   - Secondary: `/sys/class/drm/card*/device/gpu_busy_percent`, `mem_info_vram_used`, and `mem_info_vram_total` (`amdgpu`).
   - Fallback: `"Integrated / OpenGL GPU"`.
5. **Memory, Battery & Storage**:
   - Parses `MemTotal` and `MemAvailable` from `/proc/meminfo` (`ParseProcMemInfo`).
   - Reads `/sys/class/power_supply/BAT*/capacity` and `status`.
   - Enumerates fixed drives while skipping `/snap` and `/boot` mounts (`ShouldSkipMountPoint`).

On Windows (`PCMan` `v2.31.0`), telemetry instead uses `LibreHardwareMonitorLib` with WMI/PerformanceCounter ACPI fallbacks (see `PCMan/ARCHITECTURE.md`).

---

## 3. Power Controls & Safety Guardrails

- **Power Mode Fallback Chain**: `ApplyPowerModeAsync` tries `powerprofilesctl` first, falls back to `tuned-adm`, and finally writes `/sys/devices/system/cpu/cpu*/cpufreq/energy_performance_preference` via `pkexec`.
- **Least-Privilege Elevation (`pkexec`)**: The app runs as a standard unprivileged user (`app.manifest` has no Windows UAC requirement) and invokes `pkexec` (or `/bin/sh` if already root) only for privileged sysfs writes or `/proc/sys/vm/drop_caches`.
- **CPU Frequency Cap Clamping**: `ClampCpuCapPercent` bounds `scaling_max_freq` scaling to `50%–100%`.
- **Protected PID & Desktop Session Guard (`IsProtectedPid` / `IsProtectedProcess`)**: Enforced in both `GetTopProcessesAsync` and `KillProcess`, refusing termination of kernel/init PIDs (`pid <= 2`), the `PCMan` process itself (`Environment.ProcessId`), and critical desktop/session services (`systemd`, `gnome-shell`, `kwin_wayland`, `kwin_x11`, `plasmashell`, `Xorg`, `Xwayland`, `pipewire`, `dbus-daemon`, `polkitd`, display managers).
- **Ostree-Aware Symlink Safety (`HasSymlinkOrReparseInPath`)**: Fails closed on symlink/reparse ancestors and blocks arbitrary symlinks during thumbnail cache cleaning while allowing Linux `ostree` `/home -> /var/home` system links on immutable distributions (Fedora Atomic / SteamOS). Never deletes `~/.local/share/Trash`.
- **Log Sanitization (`SanitizeLinuxLogs`)**: Caps `journalctl` / `dmesg` error output to the latest 25 lines and redacts `/home/<USER>`, URL userinfo (`scheme://[REDACTED]@`), `--api-key` flags, `Bearer` tokens, key-value secrets, and non-loopback IPv4 addresses (`[REDACTED-IP]`, preserving version-prefixed quadruples like `Kernel 6.8.0.45`) before displaying or sharing with an AI assistant.
