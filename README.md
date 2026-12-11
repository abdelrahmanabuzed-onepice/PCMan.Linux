# PCMan Cryo Pro — Linux Edition (.NET 8 + Avalonia UI, v2.29.0)

[![.NET 8](https://img.shields.io/badge/.NET-8.0-512bd4)](https://dotnet.microsoft.com/)
[![Avalonia UI 11](https://img.shields.io/badge/UI-Avalonia_11-8b44ac)](https://avaloniaui.net/)
[![License: MIT](https://img.shields.io/badge/License-MIT-green.svg)](LICENSE)
[![Portfolio Hub](https://img.shields.io/badge/Portfolio-PCMan.Linux-0ea5e9)](https://abdelrahmanabuzed-onepice.github.io/#pcman-linux)

Cross-distribution Linux hardware telemetry, thermal/power governor control, RAM/cache cleaner, Steam game launcher, and `journalctl` / `dmesg` log diagnostics built with **.NET 8** and **Avalonia UI 11**.

- **Companion Windows WPF Edition:** **[PCMan (`v2.30.0`)](https://github.com/abdelrahmanabuzed-onepice/PCMan)**
- **Linux Edition Version:** `2.29.0` (`PCMan.Linux.csproj`)
- **Pre-built binary:** `PCMan_v1.24.2_Standalone_linux-x64` ships inside the [PCMan release](https://github.com/abdelrahmanabuzed-onepice/PCMan/releases/latest); this repo has no separate release yet.
- **System Design & Guardrails:** See [ARCHITECTURE.md](ARCHITECTURE.md) (and Windows [PCMan Architecture](https://github.com/abdelrahmanabuzed-onepice/PCMan/blob/main/ARCHITECTURE.md))

## Key Features

- **Live Telemetry (`/proc`, `/sys/class/hwmon`, DRM/NVIDIA):** CPU model, per-core load, clock frequency, `hwmon` thermal sensors & fan RPM, GPU load/VRAM, RAM usage, battery status, and real-time Health Score (`25–100`).
- **Power & Thermal Controls:** Integrates with `powerprofilesctl`, `tuned-adm`, and sysfs `cpufreq` (`scaling_max_freq` / `energy_performance_preference`) with `pkexec` privilege elevation when needed.
- **Security & Persistence Auditing:** Inspects OpenSSH `sshd_config`, kernel hardening (`dmesg_restrict`, unprivileged BPF), sudoers `NOPASSWD` entries, and `/etc/cron*` / systemd persistence risks (`curl | bash`, `python -c` cradles), while scrubbing IPv4/IPv6 literals as `[REDACTED-IP]` and preventing CSV formula injection.
- **RAM & Cache Cleaner:** Cleans user thumbnail caches & trash, and optionally drops Linux pagecache/slab (`/proc/sys/vm/drop_caches`) via `pkexec`.
- **Process & Storage Inspector:** Lists top memory-consuming processes with safe PID protection (`pid > 2`, self-PID protected) and fixed drive usage bars.
- **Games Library:** Auto-discovers local Steam manifests (`.acf`) and launches titles directly.
- **Network & Log Scanner:** Live ICMP latency checks (`1.1.1.1`, `8.8.8.8`) and sanitized `journalctl` / `dmesg` error extraction formatted for rapid AI troubleshooting.

## Download Pre-Built Binary

Grab `PCMan_v1.24.2_Standalone_linux-x64` from the **[PCMan v1.25.0 / v1.24.2 Releases page](https://github.com/abdelrahmanabuzed-onepice/PCMan/releases/latest)**:

```bash
chmod +x PCMan_v1.24.2_Standalone_linux-x64
./PCMan_v1.24.2_Standalone_linux-x64
```

## Build & Test from Source

Requires the **.NET 8 SDK**:

```bash
dotnet restore PCMan.Linux.sln
dotnet build PCMan.Linux.sln --no-restore -c Release
dotnet test PCMan.Linux.sln --no-build -c Release
dotnet publish PCMan.Linux.csproj -c Release -r linux-x64 --self-contained true -p:PublishSingleFile=true
```

## License

MIT — see [LICENSE](LICENSE).

## Author, Portfolio & Bilingual Summary (نبذة عربية)

Built by **Abdelrahman Abouzed** — [GitHub `@abdelrahmanabuzed-onepice`](https://github.com/abdelrahmanabuzed-onepice) • [PCMan.Linux Portfolio Overview](https://abdelrahmanabuzed-onepice.github.io/#pcman-linux) • [PCMan Windows Edition](https://github.com/abdelrahmanabuzed-onepice/PCMan).

**بالعربية:** إصدار **PCMan.Linux** المخصص لأنظمة لينكس بواجهة **Avalonia UI 11** لمراقبة حرارة المعالج والعتاد وإدارة حاكم الطاقة، مع فحص أمان SSH والـ Cron وحماية الخصوصية وتنقية العناوين تلقائياً.
