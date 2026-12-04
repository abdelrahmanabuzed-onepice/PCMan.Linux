using System.Diagnostics;
using System.Globalization;
using System.Net.NetworkInformation;
using System.Text;
using System.Text.RegularExpressions;
using PCMan.Linux.Models;

namespace PCMan.Linux.Services;

/// <summary>
/// Cross-distro Linux hardware, thermal, power, game, and log intelligence service.
/// Supports Ubuntu, Debian, Fedora, Arch, Pop!_OS, openSUSE, and SteamOS with graceful fallbacks.
/// </summary>
public sealed partial class LinuxSystemService
{
    private long _prevIdle;
    private long _prevTotal;

    [GeneratedRegex("\"appid\"\\s+\"(\\d+)\"", RegexOptions.IgnoreCase)]
    private static partial Regex SteamAppIdRegex();

    [GeneratedRegex("\"name\"\\s+\"([^\"]+)\"", RegexOptions.IgnoreCase)]
    private static partial Regex SteamNameRegex();

    [GeneratedRegex("\"installdir\"\\s+\"([^\"]+)\"", RegexOptions.IgnoreCase)]
    private static partial Regex SteamInstallDirRegex();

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

            int tempPenalty = cpuTemp > 75 ? (int)Math.Min(35, (cpuTemp - 75) * 1.5) : 0;
            int ramPenalty = ramPct > 85 ? (int)Math.Min(30, (ramPct - 85) * 2.0) : 0;
            int score = Math.Clamp(100 - tempPenalty - ramPenalty, 25, 100);

            return new LinuxSnapshot(
                distro, kernel, isRoot,
                cpuName, cpuLoad, cpuTemp, cpuClock, fanRpm,
                gpuName, gpuLoad, gpuTemp, vramUsed, vramTotal,
                ramUsed, ramTotal, ramPct, battery, score);
        });
    }

    public async Task<string> ApplyPowerModeAsync(string mode)
    {
        // Mode: "power-saver" | "balanced" | "performance"
        if (TryRunCommand("powerprofilesctl", $"set {mode}", out _))
        {
            return $"Applied powerprofilesctl '{mode}'.";
        }

        string tunedProfile = mode switch
        {
            "power-saver" => "powersave",
            "performance" => "throughput-performance",
            _ => "balanced"
        };
        if (TryRunCommand("tuned-adm", $"profile {tunedProfile}", out _))
        {
            return $"Applied tuned-adm '{tunedProfile}'.";
        }

        string epp = mode switch
        {
            "power-saver" => "power",
            "performance" => "performance",
            _ => "balance_performance"
        };
        string cmd = $"for f in /sys/devices/system/cpu/cpu*/cpufreq/energy_performance_preference; do [ -f \"$f\" ] && echo {epp} > \"$f\"; done";
        if (await RunPrivilegedShellAsync(cmd))
        {
            return $"Applied sysfs CPU EPP '{epp}'.";
        }

        return "Power profile tool not found (install power-profiles-daemon or run with pkexec/root).";
    }

    public async Task<string> SetCpuFrequencyCapPercentAsync(int percent)
    {
        int clamped = Math.Clamp(percent, 50, 100);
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
                    if (p.Id <= 2 || p.Id == Environment.ProcessId) continue;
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
                    string appId = SteamAppIdRegex().Match(txt).Groups[1].Value;
                    string name = SteamNameRegex().Match(txt).Groups[1].Value;
                    string install = SteamInstallDirRegex().Match(txt).Groups[1].Value;
                    if (!string.IsNullOrWhiteSpace(name) && !name.Contains("Proton", StringComparison.OrdinalIgnoreCase))
                    {
                        games.Add(new LinuxGameItem(name, "Steam", Path.Combine(dir, "common", install), $"steam://rungameid/{appId}"));
                    }
                }
                catch { }
            }
        }

        return games.DistinctBy(g => g.Title).OrderBy(g => g.Title).ToList();
    }

    public void LaunchGame(LinuxGameItem game)
    {
        try
        {
            Process.Start(new ProcessStartInfo("xdg-open", game.LaunchUri) { UseShellExecute = false });
        }
        catch { }
    }

    public IReadOnlyList<LinuxDriveItem> GetDrives()
    {
        var list = new List<LinuxDriveItem>();
        foreach (DriveInfo d in DriveInfo.GetDrives().Where(d => d.IsReady && d.DriveType == DriveType.Fixed))
        {
            if (d.Name.StartsWith("/snap", StringComparison.Ordinal) || d.Name.StartsWith("/boot", StringComparison.Ordinal))
                continue;
            double total = Math.Round(d.TotalSize / (1024.0 * 1024.0 * 1024.0), 1);
            double free = Math.Round(d.AvailableFreeSpace / (1024.0 * 1024.0 * 1024.0), 1);
            double used = Math.Round(total - free, 1);
            double pct = total > 0 ? Math.Round((used / total) * 100.0, 1) : 0;
            list.Add(new LinuxDriveItem(d.Name, used, total, pct));
        }
        return list;
    }

    public async Task<string> PingHostAsync(string host)
    {
        try
        {
            using var ping = new Ping();
            PingReply reply = await ping.SendPingAsync(host, 2000);
            return reply.Status == IPStatus.Success ? $"{host}: {reply.RoundtripTime} ms" : $"{host}: {reply.Status}";
        }
        catch (Exception ex)
        {
            return $"{host}: {ex.Message}";
        }
    }

    public string ScanLinuxErrorLogs()
    {
        if (TryRunCommand("journalctl", "-p err -n 25 --no-pager", out string journal) && !string.IsNullOrWhiteSpace(journal))
        {
            return journal;
        }

        if (TryRunCommand("dmesg", "-l err -T | tail -n 25", out string dmesg) && !string.IsNullOrWhiteSpace(dmesg))
        {
            return dmesg;
        }

        return "No error logs accessible (try running with sudo/pkexec for full journalctl access).";
    }

    private static string ReadDistroName()
    {
        try
        {
            if (File.Exists("/etc/os-release"))
            {
                foreach (string line in File.ReadAllLines("/etc/os-release"))
                {
                    if (line.StartsWith("PRETTY_NAME=", StringComparison.Ordinal))
                        return line["PRETTY_NAME=".Length..].Trim('"');
                }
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
                foreach (string line in File.ReadAllLines("/proc/cpuinfo"))
                {
                    if (line.StartsWith("model name", StringComparison.OrdinalIgnoreCase))
                        return line.Split(':', 2)[1].Trim();
                }
            }
        }
        catch { }
        return "Linux Processor";
    }

    private double ReadCpuLoadPercent()
    {
        try
        {
            if (!File.Exists("/proc/stat")) return 0;
            string first = File.ReadLines("/proc/stat").FirstOrDefault() ?? string.Empty;
            var parts = first.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 5) return 0;

            long user = long.Parse(parts[1], CultureInfo.InvariantCulture);
            long nice = long.Parse(parts[2], CultureInfo.InvariantCulture);
            long sys = long.Parse(parts[3], CultureInfo.InvariantCulture);
            long idle = long.Parse(parts[4], CultureInfo.InvariantCulture);
            long iowait = parts.Length > 5 ? long.Parse(parts[5], CultureInfo.InvariantCulture) : 0;

            long total = user + nice + sys + idle + iowait;
            long diffTotal = total - _prevTotal;
            long diffIdle = idle - _prevIdle;
            _prevTotal = total;
            _prevIdle = idle;

            if (diffTotal <= 0) return 0;
            return Math.Round((1.0 - ((double)diffIdle / diffTotal)) * 100.0, 1);
        }
        catch { return 0; }
    }

    private static double ReadCpuClockMhz()
    {
        try
        {
            const string sysFreq = "/sys/devices/system/cpu/cpu0/cpufreq/scaling_cur_freq";
            if (File.Exists(sysFreq) && double.TryParse(File.ReadAllText(sysFreq).Trim(), out double khz))
                return Math.Round(khz / 1000.0, 0);

            if (File.Exists("/proc/cpuinfo"))
            {
                var clocks = File.ReadAllLines("/proc/cpuinfo")
                    .Where(l => l.StartsWith("cpu MHz", StringComparison.OrdinalIgnoreCase))
                    .Select(l => double.TryParse(l.Split(':', 2)[1].Trim(), NumberStyles.Any, CultureInfo.InvariantCulture, out double v) ? v : 0)
                    .Where(v => v > 0)
                    .ToList();
                if (clocks.Count > 0) return Math.Round(clocks.Average(), 0);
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
                    string driver = File.Exists(nameFile) ? File.ReadAllText(nameFile).Trim() : string.Empty;

                    foreach (string f in Directory.EnumerateFiles(hwmon, "temp*_input"))
                    {
                        if (double.TryParse(File.ReadAllText(f).Trim(), out double milli) && milli > 10000 && milli < 120000)
                        {
                            double c = milli / 1000.0;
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
                        if (double.TryParse(File.ReadAllText(fan).Trim(), out double rpm) && rpm > 0)
                            fanRpm = Math.Max(fanRpm, rpm);
                    }
                }
            }

            if (tempC <= 0 && Directory.Exists("/sys/class/thermal"))
            {
                foreach (string tz in Directory.EnumerateDirectories("/sys/class/thermal", "thermal_zone*"))
                {
                    string tf = Path.Combine(tz, "temp");
                    if (File.Exists(tf) && double.TryParse(File.ReadAllText(tf).Trim(), out double milli) && milli > 10000 && milli < 120000)
                        tempC = Math.Max(tempC, milli / 1000.0);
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
            !string.IsNullOrWhiteSpace(nv))
        {
            var cols = nv.Split('\n')[0].Split(',');
            if (cols.Length >= 5)
            {
                double.TryParse(cols[1].Trim(), NumberStyles.Any, CultureInfo.InvariantCulture, out double load);
                double.TryParse(cols[2].Trim(), NumberStyles.Any, CultureInfo.InvariantCulture, out double temp);
                double.TryParse(cols[3].Trim(), NumberStyles.Any, CultureInfo.InvariantCulture, out double vUsed);
                double.TryParse(cols[4].Trim(), NumberStyles.Any, CultureInfo.InvariantCulture, out double vTotal);
                return (cols[0].Trim(), load, temp, vUsed, vTotal);
            }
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
                    if (!File.Exists(busyFile)) continue;

                    double.TryParse(File.ReadAllText(busyFile).Trim(), out double busy);
                    string vUsedFile = Path.Combine(dev, "mem_info_vram_used");
                    string vTotFile = Path.Combine(dev, "mem_info_vram_total");
                    double vUsed = File.Exists(vUsedFile) && double.TryParse(File.ReadAllText(vUsedFile).Trim(), out double vu) ? Math.Round(vu / (1024 * 1024), 0) : 0;
                    double vTot = File.Exists(vTotFile) && double.TryParse(File.ReadAllText(vTotFile).Trim(), out double vt) ? Math.Round(vt / (1024 * 1024), 0) : 0;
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
            if (!File.Exists("/proc/meminfo")) return (0, 0, 0);
            double totalKb = 0, availKb = 0;
            foreach (string line in File.ReadAllLines("/proc/meminfo"))
            {
                if (line.StartsWith("MemTotal:", StringComparison.Ordinal))
                    double.TryParse(line.Split(':', StringSplitOptions.RemoveEmptyEntries)[1].Replace("kB", "").Trim(), out totalKb);
                else if (line.StartsWith("MemAvailable:", StringComparison.Ordinal))
                    double.TryParse(line.Split(':', StringSplitOptions.RemoveEmptyEntries)[1].Replace("kB", "").Trim(), out availKb);
            }

            if (totalKb <= 0) return (0, 0, 0);
            double totalGb = Math.Round(totalKb / (1024.0 * 1024.0), 1);
            double usedGb = Math.Round((totalKb - availKb) / (1024.0 * 1024.0), 1);
            double pct = Math.Round((usedGb / totalGb) * 100.0, 1);
            return (usedGb, totalGb, pct);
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
        string exe = CheckIsRoot() ? "/bin/sh" : "pkexec";
        string args = CheckIsRoot() ? $"-c \"{escaped}\"" : $"/bin/sh -c \"{escaped}\"";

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
