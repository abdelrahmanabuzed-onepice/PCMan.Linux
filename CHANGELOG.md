# Changelog — PCMan Cryo Pro (Linux Edition)

All notable changes to `PCMan.Linux` (`.NET 8` + `Avalonia UI 11`) are documented here.

## [v2.31.0] — 2026-12-20

### What Was Fixed / ما تم حله

#### Critical Safety Fix (`P0-1`)
- **Removed Silent Trash Deletion**: Removed `~/.local/share/Trash/files` from `LinuxSystemService.CleanRamAndCachesAsync()` and removed automatic `CleanRamAndCachesAsync()` invocation from `MainViewModel.SilentCoolAsync()`. Cooling presets (`Silent Cool 85%`) now touch only power profiles and CPU frequency caps, and cache cleanup targets `~/.cache/thumbnails` safely without following symlinks. Added xUnit regression test proving Trash files and `.trashinfo` metadata remain untouched.

#### UI Wiring, Packaging & Persistence (`P1`)
- **Bound Unwired Collections & Telemetry in `MainWindow.axaml`**: Added `ItemsControl` panels for `SecurityChecks` and `DnsBenchmarks`, displayed `UsedGb / TotalGb (UsedPercent%)` on storage bars, bound `GpuTemp`, added an `Auto Thermal Guard` toggle, added 4 accent theme buttons (`Cyan`, `Gold`, `Crimson`, `Emerald`), and labeled the ICMP resolver test honestly as `DNS Ping (ICMP)`.
- **True Standalone Single-File `linux-x64` Binary**: Added `<IncludeNativeLibrariesForSelfExtract>true</IncludeNativeLibrariesForSelfExtract>` and `<EnableCompressionInSingleFile>true</EnableCompressionInSingleFile>` to `PCMan.Linux.csproj`, bundling `libSkiaSharp.so` and `libHarfBuzzSharp.so` inside the single `PCMan` executable (`~43.5 MB`).
- **Startup Settings Load & Auto Thermal Guard**: Updated `MainViewModel` to load `LinuxSettings` (`CpuCapPercent`, `AutoCoolGuard`, `AutoCoolTempC`, `ThemeAccentHex`) on startup, persist `CpuCapPercent` when applied, and run `AutoCoolGuard` with `6 °C` cooldown hysteresis.
- **Ostree `/home -> /var/home` & Steam `libraryfolders.vdf`**: Allowed Linux `ostree` `/home -> /var/home` symlinks in `HasSymlinkOrReparseInPath` (preventing `$HOME` breakage on Fedora Atomic / SteamOS) and added `libraryfolders.vdf` parsing in `ScanGames()`.

#### Audit, Concurrency & Process Hardening (`P1` / `P2`)
- **Expanded Non-Root Linux Security Audit**: Added non-root UFW detection (`systemctl is-active ufw` + `/etc/ufw/ufw.conf`), Ubuntu/Debian `ssh.service` support alongside `sshd`, explicit `"Unverified (requires root)"` reporting when `/etc/sudoers` cannot be read, and persistence scans across `/etc/cron.{hourly,daily,weekly,monthly}`, `/var/spool/cron/crontabs`, `/etc/systemd/system/*.service|*.timer`, and `~/.config/systemd/user/*.timer`.
- **Child Process Pipe & Timeout Safety**: Drained both `StandardOutput` and `StandardError` asynchronously with timeouts and process-tree termination on timeout across `TryRunCommand`, `TryRunCommandArgs`, and `RunPrivilegedShellAsync`.
- **Dispatcher Reentrancy, CPU Stat Locking & Desktop Session Guard**: Guarded `DispatcherTimer` ticks against concurrent overlap and unhandled `async void` exceptions, synchronized `/proc/stat` deltas (including `irq`, `softirq`, `steal` jiffies), handled per-drive exceptions in `GetDrives()` while skipping `/proc`, `/sys`, `/dev`, `/run`, `/snap`, `/boot`, returned real `xdg-open` launch status from `TryLaunchGame`, and protected desktop compositors/session daemons (`gnome-shell`, `kwin_wayland`, `Xorg`, `pipewire`, etc.) in `KillProcess`.
- **Documentation & Version Alignment**: Reconciled versions across `PCMan.Linux.csproj`, `app.manifest`, `README.md`, and `ARCHITECTURE.md` to `v2.31.0`, and aligned `README.md` strictly with verified features.

**ملخص بالعربية:** يغلق التحديث **v2.31.0** ثغرة حذف سلة المحذوفات أثناء التبريد أو تنظيف الكاش، ويربط جداول فحص الأمان وقياس ICMP للـ DNS وحرارة المعالج الرسومي والأقراص والثيمات داخل واجهة `Avalonia UI`، ويُحمّل الإعدادات المحفوظة عند الإقلاع، ويدمج مكتبات `SkiaSharp` الأصلية داخل ملف تنفيذي واحد لنظام لينكس، ويحسّن التوافق مع توزيعات `ostree` ومكتبات Steam الإضافية مع اجتياز **52** اختبار `xUnit`.

## [v2.29.0] — 2026-12-15
- Added Linux security/persistence audits, atomic Markdown report export, DNS ICMP probe, `LinuxSettings` persistence, and 50 passing xUnit tests.
