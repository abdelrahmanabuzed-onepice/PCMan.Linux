# PCMan Cryo Pro — Linux Edition (.NET 8 + Avalonia UI, v1.24.2)

Cross-distribution Linux hardware telemetry, thermal/power governor control, RAM/cache cleaner, Steam game launcher, and `journalctl` / `dmesg` log diagnostics built with **.NET 8** and **Avalonia UI 11**.

- **Companion Windows WPF Edition:** **[PCMan (`v1.25.0`)](https://github.com/abdelrahmanabuzed-onepice/PCMan)**
- **Linux Edition Version:** `v1.24.2` (`PCMan.Linux.csproj`)
- **System Design & Guardrails:** See [ARCHITECTURE.md](ARCHITECTURE.md) (and Windows [PCMan Architecture](https://github.com/abdelrahmanabuzed-onepice/PCMan/blob/main/ARCHITECTURE.md))

## Key Features

- **Live Telemetry (`/proc`, `/sys/class/hwmon`, DRM/NVIDIA):** CPU model, per-core load, clock frequency, `hwmon` thermal sensors & fan RPM, GPU load/VRAM, RAM usage, battery status, and real-time Health Score (`25–100`).
- **Power & Thermal Controls:** Integrates with `powerprofilesctl`, `tuned-adm`, and sysfs `cpufreq` (`scaling_max_freq` / `energy_performance_preference`) with `pkexec` privilege elevation when needed.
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
