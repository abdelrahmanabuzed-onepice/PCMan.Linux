using System.Diagnostics;
using System.Globalization;
using System.Net.NetworkInformation;
using System.Text;
using PCMan.Linux.Helpers;
using PCMan.Linux.Interfaces;
using PCMan.Linux.Models;

namespace PCMan.Linux.Services;

/// <summary>
/// Cross-distro Linux hardware, thermal, power, game, and log intelligence service.
/// Supports Ubuntu, Debian, Fedora, Arch, Pop!_OS, openSUSE, and SteamOS with graceful fallbacks.
/// </summary>
public sealed class LinuxSystemService : ILinuxSystemService
{
    private readonly string? _customSettingsPath;
    private long _prevIdle;
    private long _prevTotal;

    public LinuxSystemService(string? customSettingsPath = null)
    {
        _customSettingsPath = customSettingsPath;
    }

    public async Task<LinuxSnapshot> GetSnapshotAsync()
    {
        return await Task.Run(() =>
        {
            string distro = ReadDistroName();
            string kernel = Environment.OSVersion.VersionString;
            bool isRoot = CheckIsRoot();

            string cpuName = ReadCpuModelName();
            double cpuLoad = ReadCpuLoadPercent();
            double cpuClock = ReadCpuClockMhz();
            (double cpuTemp, double fanRpm) = ReadHwmonAndThermal();
            (string gpuName, double gpuLoad, double gpuTemp, double vramUsed, double vramTotal) = ReadGpuTelemetry();
            (double ramUsed, double ramTotal, double ramPct) = ReadMemoryInfo();
            string battery = ReadBatterySummary();

            int score = LinuxTelemetryHelper.ComputeHealthScore(cpuTemp, ramPct);

            return new LinuxSnapshot(
                distro, kernel, isRoot,
                cpuName, cpuLoad, cpuTemp, cpuClock, fanRpm,
                gpuName, gpuLoad, gpuTemp, vramUsed, vramTotal,
                ramUsed, ramTotal, ramPct, battery, score);
        });
    }

    public async Task<string> ApplyPowerModeAsync(string mode)
    {
        string safeMode = mode is "power-saver" or "balanced" or "performance" ? mode : "balanced";
        if (TryRunCommand("powerprofilesctl", $"set {safeMode}", out _))
        {
            return $"Applied powerprofilesctl '{safeMode}'.";
        }

        string tunedProfile = LinuxTelemetryHelper.MapPowerModeToTunedProfile(safeMode);
        if (TryRunCommand("tuned-adm", $"profile {tunedProfile}", out _))
        {
            return $"Applied tuned-adm '{tunedProfile}'.";
        }

        string epp = LinuxTelemetryHelper.MapPowerModeToEpp(safeMode);
        string cmd = $"for f in /sys/devices/system/cpu/cpu*/cpufreq/energy_performance_preference; do [ -f \"$f\" ] && echo {epp} > \"$f\"; done";
        if (await RunPrivilegedShellAsync(cmd))
        {
            return $"Applied sysfs CPU EPP '{epp}'.";
        }

        return "Power profile tool not found (install power-profiles-daemon or run with pkexec/root).";
    }

    public async Task<string> SetCpuFrequencyCapPercentAsync(int percent)
    {
        int clamped = LinuxTelemetryHelper.ClampCpuCapPercent(percent);
        string script =
            $"for c in /sys/devices/system/cpu/cpu*/cpufreq; do " +
            $"[ -f \"$c/cpuinfo_max_freq\" ] && max=$(cat \"$c/cpuinfo_max_freq\") && " +
            $"target=$((max * {clamped} / 100)) && echo $target > \"$c/scaling_max_freq\"; done";

        bool ok = await RunPrivilegedShellAsync(script);
        return ok
            ? $"Capped Linux scaling_max_freq to {clamped}%."
            : "Requires pkexec/root or cpufreq sysfs driver.";
    }

    public async Task<string> CleanRamAndCachesAsync()
    {
        long freedFiles = 0;
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string[] dirs =
        [
            Path.Combine(home, ".cache", "thumbnails"),
            Path.Combine(home, ".local", "share", "Trash", "files")
        ];

        foreach (string dir in dirs.Where(Directory.Exists))
        {
            foreach (string file in Directory.EnumerateFiles(dir, "*", new EnumerationOptions { IgnoreInaccessible = true, RecurseSubdirectories = true }))
            {
                try
                {
                    File.Delete(file);
                    freedFiles++;
                }
                catch
                {
                    // Skip locked files.
                }
            }
        }

        bool dropped = await RunPrivilegedShellAsync("sync && echo 3 > /proc/sys/vm/drop_caches");
        return $"Cleaned {freedFiles} user cache/trash files" + (dropped ? " + dropped Linux pagecache/slab." : " (pagecache drop skipped without root/pkexec).");
    }

    public Task<IReadOnlyList<LinuxProcessItem>> GetTopProcessesAsync(int maxCount = 20)
    {
        return Task.Run<IReadOnlyList<LinuxProcessItem>>(() =>
        {
            var list = new List<LinuxProcessItem>();
            foreach (Process p in Process.GetProcesses())
            {
                try
                {
                    if (LinuxTelemetryHelper.IsProtectedPid(p.Id, Environment.ProcessId)) continue;
                    double mb = Math.Round(p.WorkingSet64 / (1024.0 * 1024.0), 1);
                    list.Add(new LinuxProcessItem(p.Id, p.ProcessName, mb));
                }
                catch { }
                finally { p.Dispose(); }
            }

            return list.OrderByDescending(x => x.MemoryMb).Take(maxCount).ToList();
        });
    }

    public string KillProcess(int pid)
    {
        if (LinuxTelemetryHelper.IsProtectedPid(pid, Environment.ProcessId))
        {
            return $"Refused: PID {pid} is protected (kernel/init or PCMan self-PID).";
        }

        try
        {
            using Process p = Process.GetProcessById(pid);
            string name = p.ProcessName;
            p.Kill(true);
            return $"Terminated {name} (PID {pid}).";
        }
        catch (Exception ex)
        {
            return $"Failed to kill PID {pid}: {ex.Message}";
        }
    }

    public IReadOnlyList<LinuxGameItem> ScanGames()
    {
        var games = new List<LinuxGameItem>();
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string[] steamRoots =
        [
            Path.Combine(home, ".steam", "steam", "steamapps"),
            Path.Combine(home, ".local", "share", "Steam", "steamapps"),
            Path.Combine(home, ".var", "app", "com.valvesoftware.Steam", ".local", "share", "Steam", "steamapps")
        ];

        foreach (string dir in steamRoots.Where(Directory.Exists))
        {
            foreach (string acf in Directory.EnumerateFiles(dir, "appmanifest_*.acf"))
            {
                try
                {
                    string txt = File.ReadAllText(acf);
                    LinuxGameItem? item = LinuxTelemetryHelper.ParseSteamAppManifest(txt, dir);
                    if (item is not null)
                    {
                        games.Add(item);
                    }
                }
                catch { }
            }
        }

        return games.DistinctBy(g => g.Title).OrderBy(g => g.Title).ToList();
    }

    public void LaunchGame(LinuxGameItem game)
    {
        if (string.IsNullOrWhiteSpace(game.LaunchUri) ||
            game.LaunchUri.IndexOfAny(['\r', '\n', '\0']) >= 0 ||
            !Uri.TryCreate(game.LaunchUri, UriKind.Absolute, out Uri? uri) ||
            uri.Scheme is not ("steam" or "lutris" or "heroic"))
        {
            return;
        }
        try
        {
            Process.Start(new ProcessStartInfo("xdg-open", uri.AbsoluteUri) { UseShellExecute = false });
        }
        catch { }
    }

    public IReadOnlyList<LinuxDriveItem> GetDrives()
    {
        var list = new List<LinuxDriveItem>();
        foreach (DriveInfo d in DriveInfo.GetDrives().Where(d => d.IsReady && d.DriveType == DriveType.Fixed))
        {
            if (LinuxTelemetryHelper.ShouldSkipMountPoint(d.Name))
                continue;
            list.Add(LinuxTelemetryHelper.ComputeDriveItem(d.Name, d.TotalSize, d.AvailableFreeSpace));
        }
        return list;
    }

    public async Task<string> PingHostAsync(string host)
    {
        if (string.IsNullOrWhiteSpace(host) || host.IndexOfAny(['\r', '\n', '\0']) >= 0)
        {
            return "Invalid ping host.";
        }
        string safeHost = LinuxTelemetryHelper.SanitizeLinuxLogs(host, maxLines: 1);
        try
        {
            using var ping = new Ping();
            PingReply reply = await ping.SendPingAsync(host, 2000);
            return reply.Status == IPStatus.Success ? $"{safeHost}: {reply.RoundtripTime} ms" : $"{safeHost}: {reply.Status}";
        }
        catch (Exception ex)
        {
            string safeErr = LinuxTelemetryHelper.SanitizeLinuxLogs(ex.Message, maxLines: 2);
            return $"{safeHost}: {safeErr}";
        }
    }

    public string ScanLinuxErrorLogs()
    {
        if (TryRunCommand("journalctl", "-p err -n 25 --no-pager", out string journal) && !string.IsNullOrWhiteSpace(journal))
        {
            return LinuxTelemetryHelper.SanitizeLinuxLogs(journal);
        }

        if (TryRunCommand("dmesg", "-l err -T", out string dmesg) && !string.IsNullOrWhiteSpace(dmesg))
        {
            return LinuxTelemetryHelper.SanitizeLinuxLogs(dmesg, maxLines: 25);
        }

        return "No error logs accessible (try running with sudo/pkexec for full journalctl access).";
    }

    public async Task<IReadOnlyList<LinuxDnsBenchmarkItem>> RunDnsBenchmarkAsync()
    {
        var providers = new (string Name, string Ip)[]
        {
            ("Cloudflare", "1.1.1.1"),
            ("Google DNS", "8.8.8.8"),
            ("Quad9", "9.9.9.9"),
            ("OpenDNS", "208.67.222.222")
        };

        var tasks = providers.Select(async p =>
        {
            var rtts = new List<long>();
            for (int i = 0; i < 3; i++)
            {
                try
                {
                    using var ping = new Ping();
                    PingReply reply = await ping.SendPingAsync(p.Ip, 1500);
                    if (reply.Status == IPStatus.Success) rtts.Add(reply.RoundtripTime);
                }
                catch { }
            }
            bool ok = rtts.Count > 0;
            return new LinuxDnsBenchmarkItem(p.Name, p.Ip, ok ? Math.Round(rtts.Average(), 1) : 9999, ok);
        });

        return (await Task.WhenAll(tasks)).OrderBy(x => x.AvgMs).ToList();
    }

    public IReadOnlyList<LinuxSecurityCheckItem> RunLinuxSecurityAudit()
    {
        var checks = new List<LinuxSecurityCheckItem>();

        bool ufwActive = TryRunCommand("ufw", "status", out string ufwOut) && ufwOut.Contains("Status: active", StringComparison.OrdinalIgnoreCase);
        bool fwActive = TryRunCommand("firewall-cmd", "--state", out string fwOut) && fwOut.Contains("running", StringComparison.OrdinalIgnoreCase);
        checks.Add(new LinuxSecurityCheckItem("Firewall (UFW / firewalld)", (ufwActive || fwActive) ? "Active" : "Inactive / Unverified", ufwActive || fwActive));

        bool isRoot = CheckIsRoot();
        checks.Add(new LinuxSecurityCheckItem("Session Privilege", isRoot ? "Root (Elevated)" : "Standard User (Safer)", !isRoot));

        bool sshRunning = TryRunCommand("systemctl", "is-active sshd", out string sshOut) && sshOut.Trim() == "active";
        checks.Add(new LinuxSecurityCheckItem("OpenSSH Daemon (sshd)", sshRunning ? "Running (Check Keys)" : "Stopped", !sshRunning));

        if (File.Exists("/etc/ssh/sshd_config"))
        {
            try
            {
                var (sshHardened, sshStatus) = LinuxTelemetryHelper.EvaluateSshdHardening(File.ReadAllText("/etc/ssh/sshd_config"));
                checks.Add(new LinuxSecurityCheckItem("SSH Config Policy", sshStatus, sshHardened));
            }
            catch { }
        }

        bool aslrOn = File.Exists("/proc/sys/kernel/randomize_va_space") && File.ReadAllText("/proc/sys/kernel/randomize_va_space").Trim() == "2";
        checks.Add(new LinuxSecurityCheckItem("Kernel ASLR", aslrOn ? "Full (2)" : "Partial / Off", aslrOn));

        if (File.Exists("/proc/sys/kernel/kptr_restrict"))
        {
            var (kptrOk, kptrStatus) = LinuxTelemetryHelper.EvaluateKernelKptrRestrict(File.ReadAllText("/proc/sys/kernel/kptr_restrict"));
            checks.Add(new LinuxSecurityCheckItem("Kernel Pointer Hide (kptr_restrict)", kptrStatus, kptrOk));
        }

        if (File.Exists("/proc/sys/kernel/yama/ptrace_scope"))
        {
            var (ptraceOk, ptraceStatus) = LinuxTelemetryHelper.EvaluateKernelPtraceScope(File.ReadAllText("/proc/sys/kernel/yama/ptrace_scope"));
            checks.Add(new LinuxSecurityCheckItem("Yama Ptrace Scope", ptraceStatus, ptraceOk));
        }

        if (File.Exists("/proc/sys/kernel/dmesg_restrict"))
        {
            var (dmesgOk, dmesgStatus) = LinuxTelemetryHelper.EvaluateKernelDmesgRestrict(File.ReadAllText("/proc/sys/kernel/dmesg_restrict"));
            checks.Add(new LinuxSecurityCheckItem("Kernel dmesg Restrict", dmesgStatus, dmesgOk));
        }

        if (File.Exists("/proc/sys/kernel/unprivileged_bpf_disabled"))
        {
            var (bpfOk, bpfStatus) = LinuxTelemetryHelper.EvaluateKernelUnprivilegedBpf(File.ReadAllText("/proc/sys/kernel/unprivileged_bpf_disabled"));
            checks.Add(new LinuxSecurityCheckItem("Unprivileged eBPF Guard", bpfStatus, bpfOk));
        }

        if (Directory.Exists("/etc/sudoers.d"))
        {
            try
            {
                var sudoText = string.Join(
                    "\n",
                    Directory.EnumerateFiles("/etc/sudoers.d").Select(f =>
                    {
                        try { return File.ReadAllText(f); }
                        catch { return string.Empty; }
                    }));
                var (sudoOk, sudoStatus) = LinuxTelemetryHelper.EvaluateSudoNopasswdRules(sudoText);
                checks.Add(new LinuxSecurityCheckItem("Sudoers NOPASSWD Policy", sudoStatus, sudoOk));
            }
            catch { }
        }

        if (File.Exists("/etc/ld.so.preload"))
        {
            try
            {
                var (ldOk, ldStatus) = LinuxTelemetryHelper.EvaluateLdPreloadFile(LinuxTelemetryHelper.ReadSharedTextSafe("/etc/ld.so.preload"));
                checks.Add(new LinuxSecurityCheckItem("Global LD_PRELOAD Hook Guard", ldStatus, ldOk));
            }
            catch { }
        }

        var persistenceSnippets = new List<string>();
        if (File.Exists("/etc/crontab"))
        {
            try { persistenceSnippets.Add(File.ReadAllText("/etc/crontab")); }
            catch { }
        }
        if (Directory.Exists("/etc/cron.d"))
        {
            try
            {
                foreach (string cronFile in Directory.EnumerateFiles("/etc/cron.d"))
                {
                    try { persistenceSnippets.Add(File.ReadAllText(cronFile)); }
                    catch { }
                }
            }
            catch { }
        }
        string userSystemdDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            ".config", "systemd", "user");
        if (Directory.Exists(userSystemdDir))
        {
            try
            {
                foreach (string unitFile in Directory.EnumerateFiles(userSystemdDir, "*.service"))
                {
                    try { persistenceSnippets.Add(File.ReadAllText(unitFile)); }
                    catch { }
                }
            }
            catch { }
        }
        if (persistenceSnippets.Count > 0)
        {
            var (persistOk, persistStatus) = LinuxTelemetryHelper.EvaluateLinuxPersistenceRisks(string.Join("\n", persistenceSnippets));
            checks.Add(new LinuxSecurityCheckItem("Cron & User Unit Persistence", persistStatus, persistOk));
        }

        return checks;
    }

    public async Task<string> ExportLinuxMarkdownAuditAsync(LinuxSnapshot snap)
    {
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string desktop = Path.Combine(home, "Desktop");
        string outDir = Directory.Exists(desktop) ? desktop : home;
        string path = Path.Combine(outDir, $"PCMan_Linux_Audit_{DateTime.Now:yyyyMMdd_HHmmss}.md");

        var sb = new StringBuilder();
        sb.AppendLine("# PCMan Cryo Pro (Linux) — System Audit Report");
        sb.AppendLine($"- **Generated**: {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
        sb.AppendLine($"- **Distro**: {snap.DistroName} (`{snap.KernelVersion}`)");
        sb.AppendLine($"- **CPU**: {snap.CpuName} (`{snap.CpuLoadPercent}%`, `{snap.CpuTempCelsius}°C`, `{snap.CpuClockMhz} MHz`, Fan `{snap.CpuFanRpm} RPM`)");
        sb.AppendLine($"- **GPU**: {snap.GpuName} (`{snap.GpuLoadPercent}%`, VRAM `{snap.GpuVramUsedMb}/{snap.GpuVramTotalMb} MB`)");
        sb.AppendLine($"- **RAM**: `{snap.RamUsedGb}/{snap.RamTotalGb} GB` (`{snap.RamLoadPercent}%`)");
        sb.AppendLine($"- **Battery**: {snap.BatterySummary} | **Health Score**: `{snap.HealthScore}/100`");
        sb.AppendLine();
        var secChecks = RunLinuxSecurityAudit();
        var (_, secSummary) = LinuxTelemetryHelper.ComputeLinuxSecuritySummary(secChecks);
        sb.AppendLine("## Security Audit");
        sb.AppendLine($"- **{secSummary}**");
        foreach (var c in secChecks) sb.AppendLine($"- **{c.Name}**: {c.Status}");
        sb.AppendLine();
        sb.AppendLine("## Recent System Errors");
        sb.AppendLine("```text");
        sb.AppendLine(ScanLinuxErrorLogs());
        sb.AppendLine("```");

        await File.WriteAllTextAsync(path, sb.ToString(), Encoding.UTF8);
        return path;
    }

    public LinuxSettings LoadSettings()
    {
        try
        {
            string path = GetSettingsPath();
            if (File.Exists(path))
            {
                var loaded = System.Text.Json.JsonSerializer.Deserialize<LinuxSettings>(File.ReadAllText(path));
                if (loaded is not null)
                {
                    return loaded with
                    {
                        CpuCapPercent = Math.Clamp(loaded.CpuCapPercent, 50, 100),
                        AutoCoolTempC = Math.Clamp(loaded.AutoCoolTempC, 65, 95)
                    };
                }
            }
        }
        catch { }
        return new LinuxSettings();
    }

    public void SaveSettings(LinuxSettings settings)
    {
        try
        {
            string path = GetSettingsPath();
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, System.Text.Json.JsonSerializer.Serialize(settings, new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
        }
        catch { }
    }

    private string GetSettingsPath()
    {
        if (!string.IsNullOrWhiteSpace(_customSettingsPath))
            return _customSettingsPath;
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return Path.Combine(home, ".config", "pcman", "settings.json");
    }

    private static string ReadDistroName()
    {
        try
        {
            if (File.Exists("/etc/os-release"))
            {
                return LinuxTelemetryHelper.ParseOsReleasePrettyName(File.ReadLines("/etc/os-release"));
            }
        }
        catch { }
        return "Linux";
    }

    private static bool CheckIsRoot()
    {
        return TryRunCommand("id", "-u", out string outStr) && outStr.Trim() == "0";
    }

    private static string ReadCpuModelName()
    {
        try
        {
            if (File.Exists("/proc/cpuinfo"))
            {
                return LinuxTelemetryHelper.ParseCpuModelName(File.ReadLines("/proc/cpuinfo"));
            }
        }
        catch { }
        return "Linux Processor";
    }

    private double ReadCpuLoadPercent()
    {
        try
        {
            var lines = LinuxTelemetryHelper.ReadSharedLinesSafe("/proc/stat");
            string first = lines.Count > 0 ? lines[0] : string.Empty;
            if (string.IsNullOrEmpty(first)) return 0;
            return LinuxTelemetryHelper.ParseProcStatCpuLoad(first, ref _prevIdle, ref _prevTotal);
        }
        catch { return 0; }
    }

    private static double ReadCpuClockMhz()
    {
        try
        {
            const string sysFreq = "/sys/devices/system/cpu/cpu0/cpufreq/scaling_cur_freq";
            string rawFreq = LinuxTelemetryHelper.ReadSharedTextSafe(sysFreq).Trim();
            if (!string.IsNullOrEmpty(rawFreq) && double.TryParse(rawFreq, out double khz))
                return Math.Round(khz / 1000.0, 0);

            var cpuLines = LinuxTelemetryHelper.ReadSharedLinesSafe("/proc/cpuinfo");
            if (cpuLines.Count > 0)
            {
                return LinuxTelemetryHelper.ParseProcCpuInfoAverageClockMhz(cpuLines);
            }
        }
        catch { }
        return 0;
    }

    private static (double TempC, double FanRpm) ReadHwmonAndThermal()
    {
        double tempC = 0;
        double fanRpm = 0;

        try
        {
            if (Directory.Exists("/sys/class/hwmon"))
            {
                foreach (string hwmon in Directory.EnumerateDirectories("/sys/class/hwmon"))
                {
                    string nameFile = Path.Combine(hwmon, "name");
                    string driver = LinuxTelemetryHelper.ReadSharedTextSafe(nameFile).Trim();

                    foreach (string f in Directory.EnumerateFiles(hwmon, "temp*_input"))
                    {
                        if (LinuxTelemetryHelper.ParseHwmonMillidegreesCelsius(LinuxTelemetryHelper.ReadSharedTextSafe(f)) is double c)
                        {
                            if (driver.Contains("k10temp", StringComparison.OrdinalIgnoreCase) ||
                                driver.Contains("coretemp", StringComparison.OrdinalIgnoreCase) ||
                                driver.Contains("zenpower", StringComparison.OrdinalIgnoreCase))
                            {
                                tempC = Math.Max(tempC, c);
                            }
                            else if (tempC <= 0)
                            {
                                tempC = c;
                            }
                        }
                    }

                    foreach (string fan in Directory.EnumerateFiles(hwmon, "fan*_input"))
                    {
                        if (double.TryParse(LinuxTelemetryHelper.ReadSharedTextSafe(fan).Trim(), out double rpm) && rpm > 0)
                            fanRpm = Math.Max(fanRpm, rpm);
                    }
                }
            }

            if (tempC <= 0 && Directory.Exists("/sys/class/thermal"))
            {
                foreach (string tz in Directory.EnumerateDirectories("/sys/class/thermal", "thermal_zone*"))
                {
                    string tf = Path.Combine(tz, "temp");
                    if (LinuxTelemetryHelper.ParseHwmonMillidegreesCelsius(LinuxTelemetryHelper.ReadSharedTextSafe(tf)) is double c)
                        tempC = Math.Max(tempC, c);
                }
            }
        }
        catch { }

        return (Math.Round(tempC, 1), Math.Round(fanRpm, 0));
    }

    private static (string Name, double Load, double Temp, double VramUsedMb, double VramTotalMb) ReadGpuTelemetry()
    {
        // 1. NVIDIA nvidia-smi
        if (TryRunCommand("nvidia-smi", "--query-gpu=name,utilization.gpu,temperature.gpu,memory.used,memory.total --format=csv,noheader,nounits", out string nv) &&
            LinuxTelemetryHelper.ParseNvidiaSmiCsv(nv) is var parsed && parsed.HasValue)
        {
            return parsed.Value;
        }

        // 2. AMD sysfs (amdgpu)
        try
        {
            if (Directory.Exists("/sys/class/drm"))
            {
                foreach (string card in Directory.EnumerateDirectories("/sys/class/drm", "card*"))
                {
                    string dev = Path.Combine(card, "device");
                    string busyFile = Path.Combine(dev, "gpu_busy_percent");
                    string busyRaw = LinuxTelemetryHelper.ReadSharedTextSafe(busyFile).Trim();
                    if (string.IsNullOrEmpty(busyRaw)) continue;

                    double.TryParse(busyRaw, NumberStyles.Any, CultureInfo.InvariantCulture, out double busy);
                    string vUsedFile = Path.Combine(dev, "mem_info_vram_used");
                    string vTotFile = Path.Combine(dev, "mem_info_vram_total");
                    double vUsed = double.TryParse(LinuxTelemetryHelper.ReadSharedTextSafe(vUsedFile).Trim(), NumberStyles.Any, CultureInfo.InvariantCulture, out double vu) ? Math.Round(vu / (1024.0 * 1024.0), 0) : 0;
                    double vTot = double.TryParse(LinuxTelemetryHelper.ReadSharedTextSafe(vTotFile).Trim(), NumberStyles.Any, CultureInfo.InvariantCulture, out double vt) ? Math.Round(vt / (1024.0 * 1024.0), 0) : 0;
                    return ("AMD Radeon (amdgpu)", busy, 0, vUsed, vTot);
                }
            }
        }
        catch { }

        return ("Integrated / OpenGL GPU", 0, 0, 0, 0);
    }

    private static (double UsedGb, double TotalGb, double Pct) ReadMemoryInfo()
    {
        try
        {
            var lines = LinuxTelemetryHelper.ReadSharedLinesSafe("/proc/meminfo");
            if (lines.Count == 0) return (0, 0, 0);
            return LinuxTelemetryHelper.ParseProcMemInfo(lines);
        }
        catch { return (0, 0, 0); }
    }

    private static string ReadBatterySummary()
    {
        try
        {
            if (Directory.Exists("/sys/class/power_supply"))
            {
                foreach (string bat in Directory.EnumerateDirectories("/sys/class/power_supply", "BAT*"))
                {
                    string cap = File.Exists(Path.Combine(bat, "capacity")) ? File.ReadAllText(Path.Combine(bat, "capacity")).Trim() : "?";
                    string st = File.Exists(Path.Combine(bat, "status")) ? File.ReadAllText(Path.Combine(bat, "status")).Trim() : "Unknown";
                    return $"{cap}% ({st})";
                }
            }
        }
        catch { }
        return "AC / Desktop";
    }

    private static bool TryRunCommand(string exe, string args, out string stdout)
    {
        stdout = string.Empty;
        try
        {
            using var p = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = exe,
                    Arguments = args,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                }
            };
            p.Start();
            stdout = p.StandardOutput.ReadToEnd();
            p.WaitForExit(3000);
            return p.ExitCode == 0;
        }
        catch { return false; }
    }

    private static async Task<bool> RunPrivilegedShellAsync(string shellScript)
    {
        string escaped = shellScript.Replace("\"", "\\\"");
        bool isRoot = CheckIsRoot();
        string exe = isRoot ? "/bin/sh" : "pkexec";
        string args = isRoot ? $"-c \"{escaped}\"" : $"/bin/sh -c \"{escaped}\"";

        try
        {
            using var p = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = exe,
                    Arguments = args,
                    UseShellExecute = false,
                    CreateNoWindow = true
                }
            };
            p.Start();
            await p.WaitForExitAsync();
            return p.ExitCode == 0;
        }
        catch { return false; }
    }
}
