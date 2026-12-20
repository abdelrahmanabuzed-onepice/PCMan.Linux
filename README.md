# PCMan Cryo Pro — Linux Edition (.NET 8 + Avalonia UI 11, v2.31.0)

[![.NET 8](https://img.shields.io/badge/.NET-8.0-512bd4)](https://dotnet.microsoft.com/)
[![Avalonia UI 11](https://img.shields.io/badge/UI-Avalonia_11-8b44ac)](https://avaloniaui.net/)
[![License: MIT](https://img.shields.io/badge/License-MIT-green.svg)](LICENSE)
[![Portfolio Hub](https://img.shields.io/badge/Portfolio-PCMan.Linux-0ea5e9)](https://abdelrahmanabuzed-onepice.github.io/#pcman-linux)

Cross-distribution Linux hardware telemetry, thermal/power governor control, safe thumbnail/pagecache cleaner, Steam game launcher, security/persistence auditor, and `journalctl` / `dmesg` log diagnostics built with **.NET 8** and **Avalonia UI 11**.

- **Companion Windows WPF-UI Edition:** **[PCMan (`v2.31.0`)](https://github.com/abdelrahmanabuzed-onepice/PCMan)**
- **Linux Edition Version:** `v2.31.0` (`PCMan.Linux.csproj`)
- **System Design & Guardrails:** See [ARCHITECTURE.md](ARCHITECTURE.md) and [CHANGELOG.md](CHANGELOG.md)

## Architecture Overview

```mermaid
flowchart LR
    UI["MainWindow.axaml\n(Avalonia UI 11 • Dark Theme)"] --> VM["MainViewModel\n(Settings, Auto-Cool Guard, RelayCommands)"]
    VM --> SVC["LinuxSystemService\n(/proc, hwmon, drm, pkexec, systemctl)"]
    VM --> HELPER["LinuxTelemetryHelper\n(Parsers, Redaction, Security Rules)"]
    SVC --> HELPER
```

> **Environment Note:** Pure telemetry parsers, security rule evaluators, log/IP redaction (`[REDACTED-IP]`), settings persistence, ViewModel commands, and single-file `linux-x64` publishing are verified via **52 cross-platform xUnit tests**. Live Linux desktop UI rendering (X11/Wayland) and hardware/elevation probes (`hwmon`, `nvidia-smi`, `powerprofilesctl`, `tuned-adm`, `pkexec`, `journalctl`, `systemctl`) require a Linux runtime environment.

## Key Features (Verified Against Source)

- **Live Telemetry (`/proc`, `/sys/class/hwmon`, DRM/NVIDIA):** CPU model, aggregate `/proc/stat` CPU utilization (`user/nice/sys/idle/iowait/irq/softirq/steal`), clock frequency, `hwmon` / `thermal_zone` temperatures & fan RPM, GPU load/temp/VRAM (`nvidia-smi` or `amdgpu` sysfs), RAM usage, battery status, and Health Score (`25–100`).
- **Power & Thermal Controls:** Integrates with `powerprofilesctl`, `tuned-adm`, and sysfs `cpufreq` (`scaling_max_freq` / `energy_performance_preference`) via `pkexec` when needed, plus persisted `LinuxSettings` (`~/.config/pcman/settings.json`) and configurable **Auto Thermal Guard** with `6 °C` cooldown hysteresis.
- **Security & Persistence Auditing (Visible in UI + `.md` Export):** Inspects UFW / `firewalld` (including non-root `systemctl`/`ufw.conf` fallback), OpenSSH (`sshd`/`ssh` + `sshd_config` / `sshd_config.d`), kernel sysctls (`ASLR`, `kptr_restrict`, `yama/ptrace_scope`, `dmesg_restrict`, `unprivileged_bpf_disabled`, `suid_dumpable`), `/etc/sudoers` (`NOPASSWD` or honest unverified notice when non-root), `/etc/ld.so.preload`, and `/etc/cron*` + `/etc/systemd/system` + user systemd units.
- **Safe RAM & Thumbnail Cache Cleaner:** Cleans `~/.cache/thumbnails` without following symlinks (**never touches user Trash** `~/.local/share/Trash`), and optionally drops Linux pagecache/slab (`/proc/sys/vm/drop_caches`) via `pkexec`.
- **Process & Storage Inspector:** Lists top memory-consuming processes with desktop/session/init PID protection (`pid <= 2`, self-PID, `gnome-shell`, `kwin_wayland`, `Xorg`, `pipewire`, etc.), virtual/pseudo mount filtering, and per-drive `Used / Total GB` usage bars.
- **Steam Games Library:** Discovers local Steam `.acf` manifests across primary Steam roots and `libraryfolders.vdf` libraries (including secondary SSDs / microSD cards), validates `steam://` / `lutris://` / `heroic://` URIs, and reports actual `xdg-open` launch status.
- **Network Latency & AI Log Scanner:** Live ICMP ping tests, ICMP latency probes to public DNS resolvers (`1.1.1.1`, `8.8.8.8`, `9.9.9.9`, `208.67.222.222`), live UI accent themes (`Cyan`, `Gold`, `Crimson`, `Emerald`), and sanitized `journalctl` / `dmesg` error extraction with `[REDACTED-IP]` / secret scrubbing.

## Build, Test & Standalone Single-File Publish

Requires the **.NET 8 SDK**:

```bash
dotnet restore PCMan.Linux.sln
dotnet build PCMan.Linux.sln --no-restore -c Release
dotnet test PCMan.Linux.sln --no-build -c Release
dotnet publish PCMan.Linux.csproj -c Release -r linux-x64 --self-contained true -p:PublishSingleFile=true
```

Because `PCMan.Linux.csproj` enables `<IncludeNativeLibrariesForSelfExtract>true</IncludeNativeLibrariesForSelfExtract>` and `<EnableCompressionInSingleFile>true</EnableCompressionInSingleFile>`, `dotnet publish` produces a single self-contained `PCMan` binary (~43.5 MB) with `libSkiaSharp.so` and `libHarfBuzzSharp.so` bundled inside (no loose `.so` sidecars):

```bash
chmod +x PCMan
./PCMan
```

## What Was Fixed / ما تم حله (`v2.31.0`)

- **P0-1 — Protected User Trash:** Removed `~/.local/share/Trash/files` deletion from both `SilentCoolAsync` and `CleanRamAndCachesAsync()` so clicking cooling/cache actions never wipes user Trash or corrupts `.trashinfo` files (enforced by xUnit sandbox test).
- **P1 — Wired UI & Startup Settings:** Bound `SecurityChecks`, `DnsBenchmarks`, `GpuTemp`, `UsedGb`/`TotalGb` drive capacity labels, Auto Thermal Guard toggle, and 4 accent theme buttons in `MainWindow.axaml`; loaded persisted `LinuxSettings` on startup in `MainViewModel`.
- **P1 — True Single-File Packaging:** Added `IncludeNativeLibrariesForSelfExtract` and `EnableCompressionInSingleFile` to `PCMan.Linux.csproj` so `linux-x64` publish emits one standalone `PCMan` executable without loose `.so` sidecars.
- **P1/P2 — Ostree, Steam `libraryfolders.vdf`, Pipe & Audit Hardening:** Allowed Linux ostree `/home -> /var/home` system links in `HasSymlinkOrReparseInPath`, parsed `libraryfolders.vdf`, drained stdout/stderr asynchronously with timeouts in process runners, fixed non-root UFW / Debian `ssh.service` / `/etc/sudoers` / `/etc/cron*` + systemd auditing, added `irq/softirq/steal` jiffies + thread-safe CPU load caching, protected desktop compositor processes in `KillProcess`, and removed inaccurate `per-core load` / CSV-export README claims.

**بالعربية:** تم في إصدار **v2.31.0** إزالة حذف سلة المحذوفات (`Trash`) نهائياً من أزرار التبريد وتنظيف الكاش، وربط نتائج فحص الأمان وبنك DNS وحرارة كارت الشاشة وتفاصيل الأقراص والثيمات في واجهة **Avalonia UI**، وتحميل الإعدادات المحفوظة عند بدء التشغيل، وحزم مكتبات `SkiaSharp` و`HarfBuzzSharp` داخل ملف تنفيذي واحد مستقل لنظام لينكس، ودعم أنظمة `ostree` ومكتبات Steam الثانوية.

## License

MIT — see [LICENSE](LICENSE).

## Author & Portfolio

Built by **Abdelrahman Abouzed** — [GitHub `@abdelrahmanabuzed-onepice`](https://github.com/abdelrahmanabuzed-onepice) • [PCMan Windows Edition](https://github.com/abdelrahmanabuzed-onepice/PCMan).
