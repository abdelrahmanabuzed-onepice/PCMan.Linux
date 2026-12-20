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
    private readonly object _cpuStatLock = new();
    private long _prevIdle;
    private long _prevTotal;
    private double _lastCpuLoadPercent;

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
        if (TryRunCommandArgs("powerprofilesctl", out _, "set", safeMode))
        {
            return $"Applied powerprofilesctl '{safeMode}'.";
        }

        string tunedProfile = LinuxTelemetryHelper.MapPowerModeToTunedProfile(safeMode);
        if (TryRunCommandArgs("tuned-adm", out _, "profile", tunedProfile))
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

    public Task<string> CleanRamAndCachesAsync()
    {
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return CleanRamAndCachesCoreAsync([Path.Combine(home, ".cache", "thumbnails")], attemptDropCaches: true);
    }

    internal async Task<string> CleanRamAndCachesCoreAsync(IEnumerable<string> cacheDirs, bool attemptDropCaches)
    {
        long freedFiles = 0;
        foreach (string dir in cacheDirs.Distinct(StringComparer.Ordinal).Where(Directory.Exists))
        {
            freedFiles += LinuxTelemetryHelper.CleanDirectorySafeNoSymlinkFollow(dir);
        }

        bool dropped = attemptDropCaches && await RunPrivilegedShellAsync("sync && echo 3 > /proc/sys/vm/drop_caches");
        return $"Cleaned {freedFiles} user cache files" + (dropped ? " + dropped Linux pagecache/slab." : " (pagecache drop skipped without root/pkexec).");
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
                    if (LinuxTelemetryHelper.IsProtectedProcess(p.Id, Environment.ProcessId, p.ProcessName)) continue;
                    double mb = Math.Round(p.WorkingSet64 / (1024.0 * 1024.0), 1);
                    list.Add(new LinuxProcessItem(p.Id, p.ProcessName, mb));
                }
                catch (Exception ex)
                {
                    Trace.TraceWarning($"[PCMan.Linux] Skipping process entry: {ex.Message}");
                }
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
            if (LinuxTelemetryHelper.IsProtectedProcess(pid, Environment.ProcessId, name))
            {
                return $"Refused: '{name}' (PID {pid}) is a protected desktop/system process.";
            }
            p.Kill(true);
            return $"Terminated {name} (PID {pid}).";
        }
        catch (Exception ex)
        {
            return $"Failed to kill PID {pid}: {LinuxTelemetryHelper.SanitizeLinuxLogs(ex.Message, maxLines: 1)}";
        }
    }

    public IReadOnlyList<LinuxGameItem> ScanGames()
    {
        var games = new List<LinuxGameItem>();
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string[] baseSteamRoots =
        [
            Path.Combine(home, ".steam", "steam", "steamapps"),
            Path.Combine(home, ".local", "share", "Steam", "steamapps"),
            Path.Combine(home, ".var", "app", "com.valvesoftware.Steam", ".local", "share", "Steam", "steamapps")
        ];

        var steamAppDirs = new HashSet<string>(StringComparer.Ordinal);
        foreach (string root in baseSteamRoots)
        {
            steamAppDirs.Add(root);
            string vdfPath = Path.Combine(root, "libraryfolders.vdf");
            if (File.Exists(vdfPath) && !LinuxTelemetryHelper.HasSymlinkOrReparseInPath(vdfPath))
            {
                try
                {
                    string vdfText = LinuxTelemetryHelper.ReadSafeTextFile(vdfPath, maxBytes: 1024 * 1024);
                    foreach (string libPath in LinuxTelemetryHelper.ParseSteamLibraryPaths(vdfText))
                    {
                        steamAppDirs.Add(Path.Combine(libPath, "steamapps"));
                    }
                }
                catch (Exception ex)
                {
                    Trace.TraceWarning($"[PCMan.Linux] Unable to read libraryfolders.vdf: {ex.Message}");
                }
            }
        }

        foreach (string dir in steamAppDirs.Where(Directory.Exists))
        {
            if (LinuxTelemetryHelper.HasSymlinkOrReparseInPath(dir))
            {
                continue;
            }

            foreach (string acf in Directory.EnumerateFiles(dir, "appmanifest_*.acf"))
            {
                try
                {
                    if (LinuxTelemetryHelper.HasSymlinkOrReparseInPath(acf))
                    {
                        continue;
                    }

                    string txt = LinuxTelemetryHelper.ReadSafeTextFile(acf, maxBytes: 1024 * 1024);
                    LinuxGameItem? item = LinuxTelemetryHelper.ParseSteamAppManifest(txt, dir);
                    if (item is not null)
                    {
                        games.Add(item);
                    }
                }
                catch (Exception ex)
                {
                    Trace.TraceWarning($"[PCMan.Linux] Failed reading Steam manifest: {ex.Message}");
                }
            }
        }

        return games.DistinctBy(g => g.Title).OrderBy(g => g.Title).ToList();
    }

    public void LaunchGame(LinuxGameItem game) => _ = TryLaunchGame(game, out _);

    public bool TryLaunchGame(LinuxGameItem game, out string message)
    {
        if (string.IsNullOrWhiteSpace(game.LaunchUri) ||
            game.LaunchUri.IndexOfAny(['\r', '\n', '\0']) >= 0 ||
            !Uri.TryCreate(game.LaunchUri, UriKind.Absolute, out Uri? uri) ||
            uri.Scheme is not ("steam" or "lutris" or "heroic"))
        {
            message = $"Refused invalid launch URI for {game.Title}.";
            return false;
        }

        try
        {
            using Process? p = Process.Start(new ProcessStartInfo("xdg-open", uri.AbsoluteUri) { UseShellExecute = false });
            if (p is null)
            {
                message = $"Failed to launch {game.Title} (xdg-open did not start).";
                return false;
            }

            message = $"Launched {game.Title}.";
            return true;
        }
        catch (Exception ex)
        {
            message = LinuxTelemetryHelper.SanitizeLinuxLogs($"Failed to launch {game.Title}: {ex.Message}", maxLines: 1);
            return false;
        }
    }

    public IReadOnlyList<LinuxDriveItem> GetDrives()
    {
        var list = new List<LinuxDriveItem>();
        foreach (DriveInfo d in DriveInfo.GetDrives())
        {
            try
            {
                if (!d.IsReady || d.DriveType != DriveType.Fixed)
                    continue;
                if (LinuxTelemetryHelper.ShouldSkipMountPoint(d.Name))
                    continue;
                list.Add(LinuxTelemetryHelper.ComputeDriveItem(d.Name, d.TotalSize, d.AvailableFreeSpace));
            }
            catch (Exception ex)
            {
                Trace.TraceWarning($"[PCMan.Linux] Skipping inaccessible drive entry: {ex.Message}");
            }
        }
        return list;
    }

    public async Task<string> PingHostAsync(string host)
    {
        string trimmedHost = (host ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(trimmedHost) ||
            trimmedHost.Length > 255 ||
            trimmedHost.StartsWith('-') ||
            trimmedHost.Any(char.IsControl))
        {
            return "Invalid ping host.";
        }
        string safeHost = LinuxTelemetryHelper.SanitizeLinuxLogs(trimmedHost, maxLines: 1);
        try
        {
            using var ping = new Ping();
            PingReply reply = await ping.SendPingAsync(trimmedHost, 2000);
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

        bool ufwCliActive = TryRunCommand("ufw", "status", out string ufwOut) && ufwOut.Contains("Status: active", StringComparison.OrdinalIgnoreCase);
        bool ufwUnitActive = !ufwCliActive && TryRunCommandArgs("systemctl", out string ufwUnitOut, "is-active", "ufw") && ufwUnitOut.Trim() == "active";
        bool ufwConfEnabled = !ufwCliActive && !ufwUnitActive && File.Exists("/etc/ufw/ufw.conf") &&
                              LinuxTelemetryHelper.ParseUfwEnabledFromConf(LinuxTelemetryHelper.ReadSharedTextSafe("/etc/ufw/ufw.conf"));
        bool fwActive = TryRunCommand("firewall-cmd", "--state", out string fwOut) && fwOut.Contains("running", StringComparison.OrdinalIgnoreCase);

        string fwStatus = ufwCliActive || fwActive ? "Active"
            : (ufwUnitActive || ufwConfEnabled) ? "Active (ufw enabled)"
            : "Inactive / Unverified (may require root)";
        checks.Add(new LinuxSecurityCheckItem("Firewall (UFW / firewalld)", fwStatus, ufwCliActive || ufwUnitActive || ufwConfEnabled || fwActive));

        bool isRoot = CheckIsRoot();
        checks.Add(new LinuxSecurityCheckItem("Session Privilege", isRoot ? "Root (Elevated)" : "Standard User (Safer)", !isRoot));

        bool sshRunning =
            (TryRunCommandArgs("systemctl", out string sshdOut, "is-active", "sshd") && sshdOut.Trim() == "active") ||
            (TryRunCommandArgs("systemctl", out string sshOut, "is-active", "ssh") && sshOut.Trim() == "active");

        var sshDropIns = new List<string>();
        if (Directory.Exists("/etc/ssh/sshd_config.d"))
        {
            try
            {
                foreach (string conf in Directory.EnumerateFiles("/etc/ssh/sshd_config.d", "*.conf").OrderBy(p => p, StringComparer.Ordinal))
                {
                    string txt = LinuxTelemetryHelper.ReadSharedTextSafe(conf);
                    if (!string.IsNullOrEmpty(txt)) sshDropIns.Add(txt);
                }
            }
            catch (Exception ex) { Trace.TraceWarning($"[PCMan.Linux] sshd_config.d scan skipped: {ex.Message}"); }
        }
        string? mainSshConfig = null;
        if (File.Exists("/etc/ssh/sshd_config"))
        {
            string txt = LinuxTelemetryHelper.ReadSharedTextSafe("/etc/ssh/sshd_config");
            if (!string.IsNullOrEmpty(txt)) mainSshConfig = txt;
        }
        bool sshHardened = true;
        string sshPolicyStatus = "No sshd_config readable / default";
        if (sshDropIns.Count > 0 || mainSshConfig is not null)
        {
            (sshHardened, sshPolicyStatus) = LinuxTelemetryHelper.EvaluateSshdConfigSources(sshDropIns, mainSshConfig);
            checks.Add(new LinuxSecurityCheckItem("SSH Config Policy", sshPolicyStatus, sshHardened));
        }

        checks.Add(new LinuxSecurityCheckItem(
            "OpenSSH Daemon (sshd/ssh)",
            sshRunning ? (sshHardened ? "Running (Hardened)" : "Running (Review Keys/Config)") : "Stopped",
            !sshRunning || sshHardened));

        var (aslrOk, aslrStatus) = LinuxTelemetryHelper.EvaluateKernelAslr(
            LinuxTelemetryHelper.ReadSharedTextSafe("/proc/sys/kernel/randomize_va_space"));
        checks.Add(new LinuxSecurityCheckItem("Kernel ASLR", aslrStatus, aslrOk));

        if (File.Exists("/proc/sys/kernel/kptr_restrict"))
        {
            var (kptrOk, kptrStatus) = LinuxTelemetryHelper.EvaluateKernelKptrRestrict(LinuxTelemetryHelper.ReadSharedTextSafe("/proc/sys/kernel/kptr_restrict"));
            checks.Add(new LinuxSecurityCheckItem("Kernel Pointer Hide (kptr_restrict)", kptrStatus, kptrOk));
        }

        if (File.Exists("/proc/sys/kernel/yama/ptrace_scope"))
        {
            var (ptraceOk, ptraceStatus) = LinuxTelemetryHelper.EvaluateKernelPtraceScope(LinuxTelemetryHelper.ReadSharedTextSafe("/proc/sys/kernel/yama/ptrace_scope"));
            checks.Add(new LinuxSecurityCheckItem("Yama Ptrace Scope", ptraceStatus, ptraceOk));
        }

        if (File.Exists("/proc/sys/kernel/dmesg_restrict"))
        {
            var (dmesgOk, dmesgStatus) = LinuxTelemetryHelper.EvaluateKernelDmesgRestrict(LinuxTelemetryHelper.ReadSharedTextSafe("/proc/sys/kernel/dmesg_restrict"));
            checks.Add(new LinuxSecurityCheckItem("Kernel dmesg Restrict", dmesgStatus, dmesgOk));
        }

        if (File.Exists("/proc/sys/kernel/unprivileged_bpf_disabled"))
        {
            var (bpfOk, bpfStatus) = LinuxTelemetryHelper.EvaluateKernelUnprivilegedBpf(LinuxTelemetryHelper.ReadSharedTextSafe("/proc/sys/kernel/unprivileged_bpf_disabled"));
            checks.Add(new LinuxSecurityCheckItem("Unprivileged eBPF Guard", bpfStatus, bpfOk));
        }

        if (File.Exists("/proc/sys/fs/suid_dumpable"))
        {
            var (suidOk, suidStatus) = LinuxTelemetryHelper.EvaluateKernelSuidDumpable(LinuxTelemetryHelper.ReadSharedTextSafe("/proc/sys/fs/suid_dumpable"));
            checks.Add(new LinuxSecurityCheckItem("SUID Core Dump Guard (suid_dumpable)", suidStatus, suidOk));
        }

        var sudoSnippets = new List<string>();
        bool sudoersExists = File.Exists("/etc/sudoers");
        if (sudoersExists)
        {
            string txt = LinuxTelemetryHelper.ReadSharedTextSafe("/etc/sudoers");
            if (!string.IsNullOrEmpty(txt)) sudoSnippets.Add(txt);
        }
        if (Directory.Exists("/etc/sudoers.d"))
        {
            try
            {
                foreach (string f in Directory.EnumerateFiles("/etc/sudoers.d").OrderBy(p => p, StringComparer.Ordinal))
                {
                    string txt = LinuxTelemetryHelper.ReadSharedTextSafe(f);
                    if (!string.IsNullOrEmpty(txt)) sudoSnippets.Add(txt);
                }
            }
            catch (Exception ex) { Trace.TraceWarning($"[PCMan.Linux] sudoers.d scan skipped: {ex.Message}"); }
        }
        if (sudoSnippets.Count > 0)
        {
            var (sudoOk, sudoStatus) = LinuxTelemetryHelper.EvaluateSudoNopasswdRules(string.Join("\n", sudoSnippets));
            checks.Add(new LinuxSecurityCheckItem("Sudoers NOPASSWD Policy", sudoStatus, sudoOk));
        }
        else if (sudoersExists)
        {
            checks.Add(new LinuxSecurityCheckItem("Sudoers NOPASSWD Policy", "Unverified (requires root to inspect /etc/sudoers)", false));
        }

        if (File.Exists("/etc/ld.so.preload"))
        {
            try
            {
                var (ldOk, ldStatus) = LinuxTelemetryHelper.EvaluateLdPreloadFile(LinuxTelemetryHelper.ReadSharedTextSafe("/etc/ld.so.preload"));
                checks.Add(new LinuxSecurityCheckItem("Global LD_PRELOAD Hook Guard", ldStatus, ldOk));
            }
            catch (Exception ex) { Trace.TraceWarning($"[PCMan.Linux] ld.so.preload read skipped: {ex.Message}"); }
        }

        var persistenceSnippets = new List<string>();
        if (File.Exists("/etc/crontab"))
        {
            string cronTxt = LinuxTelemetryHelper.ReadSharedTextSafe("/etc/crontab");
            if (!string.IsNullOrEmpty(cronTxt)) persistenceSnippets.Add(cronTxt);
        }

        foreach (string cronDir in new[]
        {
            "/etc/cron.d", "/etc/cron.hourly", "/etc/cron.daily", "/etc/cron.weekly", "/etc/cron.monthly",
            "/var/spool/cron/crontabs"
        })
        {
            CollectSharedDirectoryFiles(cronDir, "*", checkSymlinks: false, persistenceSnippets);
        }

        CollectSharedDirectoryFiles("/etc/systemd/system", "*.service", checkSymlinks: false, persistenceSnippets);
        CollectSharedDirectoryFiles("/etc/systemd/system", "*.timer", checkSymlinks: false, persistenceSnippets);

        string userSystemdDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            ".config", "systemd", "user");
        CollectSharedDirectoryFiles(userSystemdDir, "*.service", checkSymlinks: true, persistenceSnippets);
        CollectSharedDirectoryFiles(userSystemdDir, "*.timer", checkSymlinks: true, persistenceSnippets);

        if (persistenceSnippets.Count > 0)
        {
            var (persistOk, persistStatus) = LinuxTelemetryHelper.EvaluateLinuxPersistenceRisks(string.Join("\n", persistenceSnippets));
            checks.Add(new LinuxSecurityCheckItem("Cron & Systemd Persistence", persistStatus, persistOk));
        }

        return checks;
    }

    private static void CollectSharedDirectoryFiles(string dir, string pattern, bool checkSymlinks, List<string> target)
    {
        if (!Directory.Exists(dir))
        {
            return;
        }

        try
        {
            foreach (string file in Directory.EnumerateFiles(dir, pattern))
            {
                if (checkSymlinks && LinuxTelemetryHelper.HasSymlinkOrReparseInPath(file))
                {
                    continue;
                }

                string txt = LinuxTelemetryHelper.ReadSharedTextSafe(file);
                if (!string.IsNullOrEmpty(txt))
                {
                    target.Add(txt);
                }
            }
        }
        catch (Exception ex)
        {
            Trace.TraceWarning($"[PCMan.Linux] Persistence scan skipped for '{dir}': {ex.Message}");
        }
    }

    public async Task<string> ExportLinuxMarkdownAuditAsync(LinuxSnapshot snap)
    {
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string desktop = Path.Combine(home, "Desktop");
        string outDir = Directory.Exists(desktop) ? desktop : home;
        string path = Path.GetFullPath(Path.Combine(outDir, $"PCMan_Linux_Audit_{DateTime.Now:yyyyMMdd_HHmmss}.md"));

        if (LinuxTelemetryHelper.HasSymlinkOrReparseInPath(path))
        {
            throw new UnauthorizedAccessException(
                LinuxTelemetryHelper.SanitizeLinuxLogs($"Refused symlink/reparse audit export path: {path}", maxLines: 1));
        }

        var secChecks = RunLinuxSecurityAudit();
        string markdown = LinuxTelemetryHelper.BuildLinuxAuditMarkdown(snap, secChecks, ScanLinuxErrorLogs());
        await LinuxTelemetryHelper.WriteAtomicUtf8TextAsync(path, markdown);
        return path;
    }

    public LinuxSettings LoadSettings()
    {
        try
        {
            string path = GetSettingsPath();
            if (File.Exists(path) && !LinuxTelemetryHelper.HasSymlinkOrReparseInPath(path))
            {
                string json = LinuxTelemetryHelper.ReadSafeTextFile(path, maxBytes: 1024 * 1024);
                var loaded = System.Text.Json.JsonSerializer.Deserialize<LinuxSettings>(json);
                if (loaded is not null)
                {
                    return loaded with
                    {
                        CpuCapPercent = Math.Clamp(loaded.CpuCapPercent, 50, 100),
                        AutoCoolTempC = Math.Clamp(loaded.AutoCoolTempC, 65, 95),
                        ThemeAccentHex = LinuxTelemetryHelper.SanitizeAccentHex(loaded.ThemeAccentHex)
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
            string path = Path.GetFullPath(GetSettingsPath());
            if (LinuxTelemetryHelper.HasSymlinkOrReparseInPath(path))
            {
                return;
            }
            var safe = settings with
            {
                CpuCapPercent = Math.Clamp(settings.CpuCapPercent, 50, 100),
                AutoCoolTempC = Math.Clamp(settings.AutoCoolTempC, 65, 95),
                ThemeAccentHex = LinuxTelemetryHelper.SanitizeAccentHex(settings.ThemeAccentHex)
            };
            var jsonOpts = new System.Text.Json.JsonSerializerOptions
            {
                WriteIndented = true,
                Encoder = System.Text.Encodings.Web.JavaScriptEncoder.Create(System.Text.Unicode.UnicodeRanges.All)
            };
            LinuxTelemetryHelper.WriteAtomicUtf8Text(path, System.Text.Json.JsonSerializer.Serialize(safe, jsonOpts));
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
            var lines = LinuxTelemetryHelper.ReadSharedLinesSafe("/etc/os-release");
            if (lines.Count > 0)
            {
                return LinuxTelemetryHelper.ParseOsReleasePrettyName(lines);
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
            var lines = LinuxTelemetryHelper.ReadSharedLinesSafe("/proc/cpuinfo");
            if (lines.Count > 0)
            {
                return LinuxTelemetryHelper.ParseCpuModelName(lines);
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
            lock (_cpuStatLock)
            {
                long prevTotalBefore = _prevTotal;
                double pct = LinuxTelemetryHelper.ParseProcStatCpuLoad(first, ref _prevIdle, ref _prevTotal);
                if (pct > 0 || _prevTotal > prevTotalBefore)
                {
                    _lastCpuLoadPercent = pct;
                }
                return _lastCpuLoadPercent;
            }
        }
        catch (Exception ex)
        {
            Trace.TraceWarning($"[PCMan.Linux] CPU load read failed: {ex.Message}");
            return _lastCpuLoadPercent;
        }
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
                    string capRaw = LinuxTelemetryHelper.ReadSharedTextSafe(Path.Combine(bat, "capacity")).Trim();
                    string stRaw = LinuxTelemetryHelper.ReadSharedTextSafe(Path.Combine(bat, "status")).Trim();
                    string cap = string.IsNullOrEmpty(capRaw) ? "?" : capRaw;
                    string st = string.IsNullOrEmpty(stRaw) ? "Unknown" : stRaw;
                    return $"{cap}% ({st})";
                }
            }
        }
        catch { }
        return "AC / Desktop";
    }

    private static bool TryRunCommandArgs(string exe, out string stdout, params string[] args)
    {
        var psi = new ProcessStartInfo
        {
            FileName = exe,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        foreach (string arg in args)
        {
            psi.ArgumentList.Add(arg);
        }

        return TryRunProcessCore(psi, timeoutMs: 3000, out stdout);
    }

    private static bool TryRunCommand(string exe, string args, out string stdout)
    {
        var psi = new ProcessStartInfo
        {
            FileName = exe,
            Arguments = args,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };

        return TryRunProcessCore(psi, timeoutMs: 3000, out stdout);
    }

    private static bool TryRunProcessCore(ProcessStartInfo psi, int timeoutMs, out string stdout)
    {
        stdout = string.Empty;
        try
        {
            using var p = new Process { StartInfo = psi };
            if (!p.Start())
            {
                return false;
            }

            // Drain both pipes asynchronously before WaitForExit so large stderr output cannot deadlock stdout.
            Task<string> outTask = p.StandardOutput.ReadToEndAsync();
            Task<string> errTask = p.StandardError.ReadToEndAsync();
            if (!p.WaitForExit(timeoutMs))
            {
                TryKillProcessTree(p);
                return false;
            }

            stdout = outTask.GetAwaiter().GetResult();
            _ = errTask.GetAwaiter().GetResult();
            return p.ExitCode == 0;
        }
        catch (Exception ex)
        {
            Trace.TraceWarning($"[PCMan.Linux] Process '{psi.FileName}' failed: {ex.Message}");
            return false;
        }
    }

    private static async Task<bool> RunPrivilegedShellAsync(string shellScript, int timeoutSeconds = 60)
    {
        bool isRoot = CheckIsRoot();
        var psi = new ProcessStartInfo
        {
            FileName = isRoot ? "/bin/sh" : "pkexec",
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        if (!isRoot)
        {
            psi.ArgumentList.Add("/bin/sh");
        }
        psi.ArgumentList.Add("-c");
        psi.ArgumentList.Add(shellScript);

        try
        {
            using var p = new Process { StartInfo = psi };
            if (!p.Start())
            {
                return false;
            }

            Task<string> outTask = p.StandardOutput.ReadToEndAsync();
            Task<string> errTask = p.StandardError.ReadToEndAsync();
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(Math.Max(1, timeoutSeconds)));
            try
            {
                await p.WaitForExitAsync(cts.Token);
            }
            catch (OperationCanceledException)
            {
                TryKillProcessTree(p);
                return false;
            }

            _ = await outTask;
            _ = await errTask;
            return p.ExitCode == 0;
        }
        catch (Exception ex)
        {
            Trace.TraceWarning($"[PCMan.Linux] Privileged shell command failed: {ex.Message}");
            return false;
        }
    }

    private static void TryKillProcessTree(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch
        {
            // Already exited or permission denied.
        }
    }
}
