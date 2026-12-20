using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using PCMan.Linux.Models;

namespace PCMan.Linux.Helpers;

/// <summary>
/// Pure, deterministic Linux telemetry parsing, health scoring, formatting, and log sanitization helpers.
/// Testable on both Linux and Windows runners without requiring /proc, sysfs, or pkexec.
/// </summary>
public static partial class LinuxTelemetryHelper
{
    [GeneratedRegex("\"path\"\\s+\"([^\"]+)\"", RegexOptions.IgnoreCase)]
    private static partial Regex SteamPathRegex();

    [GeneratedRegex("\"appid\"\\s+\"(\\d+)\"", RegexOptions.IgnoreCase)]
    private static partial Regex SteamAppIdRegex();

    [GeneratedRegex("\"name\"\\s+\"([^\"]+)\"", RegexOptions.IgnoreCase)]
    private static partial Regex SteamNameRegex();

    [GeneratedRegex("\"installdir\"\\s+\"([^\"]+)\"", RegexOptions.IgnoreCase)]
    private static partial Regex SteamInstallDirRegex();

    [GeneratedRegex(@"(/home/)(?!(?:<USER>|linuxbrew|\[REDACTED-USER\])(?:/|$|[\]}""',;)\s]))([^/\r\n\s""';<>\]\}),]+)")]
    private static partial Regex LinuxHomePathRegex();

    [GeneratedRegex(@"([A-Za-z]:[\\/]+Users[\\/]+)(?!(?:Public|Default(?:\s+User)?|All Users|<USER>|\[REDACTED-USER\])(?:[\\/\]}""',;)\s]|$))([^\\/:*?""<>|\r\n';\]\}),]+)", RegexOptions.IgnoreCase)]
    private static partial Regex WindowsUserPathRegex();

    [GeneratedRegex(@"--api-key(?:\s+|=)(?!\[REDACTED\b)([^\s&,;""'\}\])]+)", RegexOptions.IgnoreCase)]
    private static partial Regex ApiKeyFlagRegex();

    [GeneratedRegex(@"(?i)(\b(?:proxy-authorization|authorization)[""']?\s*:\s*[""']?(?:(?:bearer|basic|token|apikey|api-key)\s+)?|(?<!-)\b(?:x-auth-token|x-csrf-token|x-xsrf-token|x-goog-api-key|x-api-key|api-key)[""']?\s*:\s*[""']?(?:(?:bearer|basic|token|apikey|api-key)\s+)?|(?<!-)\bbearer\s+|(?<=-)\bbearer\s+(?=(?-i:[A-Za-z0-9._\-~+/=]*(?:[\d_~+/=]|[a-z][A-Z]|[A-Z]{2,}[a-z0-9])|[A-Za-z0-9]{12,}))|(?<!-)\b(?:basic|token|apikey|api-key)\s+(?=(?-i:[A-Za-z0-9._\-~+/=]*(?:[\d_~+/=]|[a-z][A-Z]|[A-Z]{2,}[a-z0-9])|[A-Za-z0-9]{12,})))(?!(?:bearer|basic|token|apikey|api-key)\s+\[REDACTED\b)(?!\[REDACTED\b)([^\s&,;""'\}\])]+)")]
    private static partial Regex BearerTokenRegex();

    [GeneratedRegex(@"(?i)((?:^|(?<=[\s(\[{,;""'=]))--?(?:api[_-]?key|password|passwd|pwd|client[_-]?secret|secret[_-]?key|private[_-]?key|secret|x-goog-api-key|x-auth-token|x-csrf-token|x?[_-]?csrftoken|x?[_-]?xsrf[_-]?token|auth[_-]?token|access[_-]?token|refresh[_-]?token|session[_-]?token|id[_-]?token|csrf[_-]?token|proxy[_-]?pass(?:word)?|smtp[_-]?pass(?:word)?|db[_-]?password|token|auth)\s*(?:=|\s+)\s*[""']?|(?<![A-Za-z0-9_-])(?:api[_-]?key|password|passwd|pwd|client[_-]?secret|secret[_-]?key|private[_-]?key|secret|x-goog-api-key|x-auth-token|x-csrf-token|x?[_-]?csrftoken|x?[_-]?xsrf[_-]?token|auth[_-]?token|access[_-]?token|refresh[_-]?token|session[_-]?token|id[_-]?token|csrf[_-]?token|proxy[_-]?pass(?:word)?|smtp[_-]?pass(?:word)?|db[_-]?password|token|auth)[""']?\s*[:=]\s*[""']?|(?<=-)(?<!\bnon-)\b(?:api[_-]?key|password|passwd|pwd|client[_-]?secret|secret[_-]?key|private[_-]?key|secret|x-goog-api-key|x-auth-token|x-csrf-token|x?[_-]?csrftoken|x?[_-]?xsrf[_-]?token|auth[_-]?token|access[_-]?token|refresh[_-]?token|session[_-]?token|id[_-]?token|csrf[_-]?token|proxy[_-]?pass(?:word)?|smtp[_-]?pass(?:word)?|db[_-]?password|token|auth)[""']?\s*[:=]\s*[""']?(?=(?-i:[^\s&,;""'\}\])]*(?:[\d_~+/=]|[a-z][A-Z]|[A-Z]{2,}[a-z0-9])|[A-Za-z0-9]{12,})))(?!(?:bearer|basic|token|apikey|api-key)\s+\[REDACTED\b)(?!\[REDACTED\b)([^\s&,;""'\}\])]+)")]
    private static partial Regex KeyValueSecretRegex();

    [GeneratedRegex(@"^#(?:[0-9A-Fa-f]{6}|[0-9A-Fa-f]{8})$")]
    private static partial Regex HexAccentRegex();

    [GeneratedRegex(@"\b(?:sk-(?:ant-|proj-|live-|test-)?[A-Za-z0-9_-]{12,}|gsk_[A-Za-z0-9_-]{12,}|pplx-[A-Za-z0-9_-]{12,}|nvapi-[A-Za-z0-9_-]{12,}|hf_[A-Za-z0-9_-]{12,}|csk-[A-Za-z0-9_-]{12,}|AQ\.[A-Za-z0-9_-]{12,}|SG\.(?:[A-Za-z0-9_-]{12,}(?:\.[A-Za-z0-9_-]+)?|[A-Za-z0-9_-]{8,}\.[A-Za-z0-9_-]{4,})|gh[pousr]_[A-Za-z0-9_-]{12,}|github_pat_[A-Za-z0-9_]{12,}|xox[baprs]-[A-Za-z0-9-]{10,}|AIza[A-Za-z0-9_-]{16,}|AKIA[0-9A-Z]{16})\b")]
    private static partial Regex ProviderApiTokenRegex();

    [GeneratedRegex(@"([A-Za-z0-9+.-]+://)([^@\s/]+)@")]
    private static partial Regex UrlUserInfoRegex();

    [GeneratedRegex(@"(?i)(nonnumeric port:\s*'?)((?!\[REDACTED\b)[^/'""@\s]+@)")]
    private static partial Regex NonnumericPortUserinfoRegex();

    [GeneratedRegex(@"(?:(?:curl|wget)\b[^\r\n|]*\|\s*(?:/usr/bin/|/bin/)?(?:ba?sh|dash|zsh|python3?|perl|php|ruby)\b|\beval\s+[""']?\$\(\s*(?:curl|wget)\b)", RegexOptions.IgnoreCase)]
    private static partial Regex CronPipeToShellRegex();

    [GeneratedRegex(@"(?:/dev/(?:tcp|udp)/[^\s]+|\b(?:nc|ncat|netcat)\b[^\r\n]*(?:\s-e\s|\s-c\s)|\bsocat\b[^\r\n]*(?:exec:|system:)|\bmkfifo\s+/(?:tmp|dev/shm|var/tmp)/[^\r\n]+\b(?:nc|ncat|netcat|sh|bash)\b)", RegexOptions.IgnoreCase)]
    private static partial Regex CronReverseShellRegex();

    [GeneratedRegex(@"\bbase64\s+(?:-d|--decode)\b", RegexOptions.IgnoreCase)]
    private static partial Regex CronEncodedExecRegex();

    [GeneratedRegex(@"(?:^|[\s;|&""'=])(?:/tmp/|/dev/shm/|/var/tmp/)[A-Za-z0-9._-]+", RegexOptions.IgnoreCase)]
    private static partial Regex CronVolatilePathRegex();

    [GeneratedRegex(@"\bpython3?\b[^\r\n]*(?:\s-c\s+)[^\r\n]*(?:socket|urllib|requests|pty\.spawn|subprocess|os\.(?:system|dup2)|exec\s*\()", RegexOptions.IgnoreCase)]
    private static partial Regex CronPythonOneLinerRegex();

    [GeneratedRegex(@"(?:\bLD_(?:PRELOAD|LIBRARY_PATH)=|/etc/ld\.so\.preload)", RegexOptions.IgnoreCase)]
    private static partial Regex LdPreloadHijackRegex();

    [GeneratedRegex(@"(?:\bPROMPT_COMMAND=|authorized_keys[^\r\n]*\bcommand=)", RegexOptions.IgnoreCase)]
    private static partial Regex ShellHookPersistenceRegex();

    [GeneratedRegex(@"(?:\bufw\s+disable\b|\bsystemctl\s+(?:disable|stop|mask)\s+(?:firewalld|ufw|apparmor|auditd)\b|\bsetenforce\s+0\b|\biptables\s+(?:-F|--flush|-P\s+(?:INPUT|OUTPUT|FORWARD)\s+ACCEPT)\b|\bnft\s+flush\s+ruleset\b|\bsysctl\s+-w\s+kernel\.(?:kptr_restrict|dmesg_restrict|yama\.ptrace_scope|randomize_va_space)\s*=\s*0\b|\becho\s+0\s*>\s*/proc/sys/kernel/randomize_va_space\b|\brm\s+-rf\s+/var/log/audit\b|>\s*/var/log/(?:auth\.log|secure|wtmp|btmp|syslog)\b|\binsmod\s+(?:/tmp/|/dev/shm/))", RegexOptions.IgnoreCase)]
    private static partial Regex KernelOrFirewallTamperRegex();

    [GeneratedRegex(@"(?:\btee\s+-a\s+/etc/sudoers(?:\.d/[^\s]+)?\b|>>\s*/etc/sudoers(?:\.d/[^\s]+)?\b|\bNOPASSWD:\s*ALL\b|>>\s*[^\r\n]*/\.ssh/authorized_keys\b|\bchmod\s+(?:4755|\+s)\s+/|\busermod\s+-aG\s+(?:sudo|wheel|root)\b|\bgpasswd\s+-a\s+\S+\s+(?:sudo|wheel|root)\b|\bpasswd\s+-d\s+root\b|\|\s*(?:/usr/sbin/)?chpasswd\b|\buseradd\b[^\r\n]*(?:-o\s+-u\s*0|-u\s*0\s+-o)\b)", RegexOptions.IgnoreCase)]
    private static partial Regex SshKeyOrSudoBackdoorRegex();

    [GeneratedRegex(@"\[([0-9A-Fa-f:.]{2,45})(?:%[A-Za-z0-9_.-]+)?\]")]
    private static partial Regex BracketedIpv6Regex();

    [GeneratedRegex(@"(?<![A-Za-z0-9:.])((?:[0-9A-Fa-f]{0,4}:){2,7}[0-9A-Fa-f:.]{0,15})(?:%[A-Za-z0-9_.-]+)?(?![A-Za-z0-9:.%])")]
    private static partial Regex BareIpv6Regex();

    [GeneratedRegex(@"(?<!\d)(?<!\d\.)(\d{1,3}(?:\.\d{1,3}){3})(?!\d|\.\d)")]
    private static partial Regex Ipv4Regex();

    [GeneratedRegex(@"(?:^|[\s(\[,;])(?:v|ver|version|build|kernel|bios|driver|release)\s*[:=#-]?\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex VersionPrefixRegex();

    [GeneratedRegex(@"[\x00-\x08\x0B\x0C\x0E-\x1F\x7F]")]
    private static partial Regex ControlCharRegex();

    public static int ComputeHealthScore(double cpuTempCelsius, double ramLoadPercent)
    {
        double safeTemp = double.IsFinite(cpuTempCelsius) ? Math.Max(0, cpuTempCelsius) : 0;
        double safeRam = double.IsFinite(ramLoadPercent) ? Math.Clamp(ramLoadPercent, 0, 100) : 0;

        int tempPenalty = safeTemp > 75 ? (int)Math.Min(35, (safeTemp - 75) * 1.5) : 0;
        int ramPenalty = safeRam > 85 ? (int)Math.Min(30, (safeRam - 85) * 2.0) : 0;
        return Math.Clamp(100 - tempPenalty - ramPenalty, 25, 100);
    }

    public static string ClassifyThermalStatus(double cpuTempCelsius)
    {
        if (!double.IsFinite(cpuTempCelsius))
        {
            return "COOL";
        }

        return cpuTempCelsius >= 80 ? "HOT" : cpuTempCelsius >= 65 ? "WARM" : "COOL";
    }

    public static string FormatTemperature(double tempCelsius)
        => double.IsFinite(tempCelsius) && tempCelsius > 0
            ? string.Create(CultureInfo.InvariantCulture, $"{tempCelsius:0.0} °C")
            : "N/A";

    public static string FormatClockMhz(double clockMhz)
        => double.IsFinite(clockMhz) && clockMhz > 0
            ? string.Create(CultureInfo.InvariantCulture, $"{clockMhz:0} MHz")
            : "N/A";

    public static string FormatFanRpm(double rpm)
        => double.IsFinite(rpm) && rpm > 0
            ? string.Create(CultureInfo.InvariantCulture, $"{rpm:0} RPM")
            : "Auto (EC)";

    public static string FormatVram(double usedMb, double totalMb)
        => double.IsFinite(totalMb) && totalMb > 0
            ? string.Create(CultureInfo.InvariantCulture, $"{Math.Max(0, usedMb):0} / {totalMb:0} MB")
            : "Shared";

    public static string FormatRamUsage(double usedGb, double totalGb)
        => double.IsFinite(totalGb) && totalGb > 0
            ? string.Create(CultureInfo.InvariantCulture, $"{Math.Max(0, usedGb):0.0} / {totalGb:0.0} GB")
            : "0.0 / 0.0 GB";

    public static int ClampCpuCapPercent(int percent)
        => Math.Clamp(percent, 50, 100);

    public static string MapPowerModeToTunedProfile(string mode) => mode switch
    {
        "power-saver" => "powersave",
        "performance" => "throughput-performance",
        _ => "balanced"
    };

    public static string MapPowerModeToEpp(string mode) => mode switch
    {
        "power-saver" => "power",
        "performance" => "performance",
        _ => "balance_performance"
    };

    public static readonly IReadOnlySet<string> ProtectedLinuxProcessNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "systemd", "init", "kthreadd", "dbus-daemon", "dbus-broker",
        "gnome-shell", "kwin_wayland", "kwin_x11", "plasmashell",
        "Xorg", "Xwayland", "wayland", "sway", "hyprland",
        "pipewire", "wireplumber", "pulseaudio", "polkitd",
        "gdm", "gdm3", "sddm", "lightdm", "login", "sshd", "PCMan"
    };

    public static bool IsProtectedPid(int pid, int currentProcessId)
        => pid <= 2 || pid == currentProcessId;

    public static bool IsProtectedProcess(int pid, int currentProcessId, string? processName = null)
        => IsProtectedPid(pid, currentProcessId) ||
           (!string.IsNullOrWhiteSpace(processName) && ProtectedLinuxProcessNames.Contains(processName.Trim()));

    public static bool ShouldSkipMountPoint(string? mountPoint)
        => string.IsNullOrWhiteSpace(mountPoint) ||
           mountPoint.StartsWith("/snap", StringComparison.Ordinal) ||
           mountPoint.StartsWith("/boot", StringComparison.Ordinal) ||
           mountPoint.StartsWith("/proc", StringComparison.Ordinal) ||
           mountPoint.StartsWith("/sys", StringComparison.Ordinal) ||
           mountPoint.StartsWith("/dev", StringComparison.Ordinal) ||
           mountPoint.StartsWith("/run", StringComparison.Ordinal);

    public static LinuxDriveItem ComputeDriveItem(string mountPoint, long totalBytes, long availableFreeBytes)
    {
        if (totalBytes <= 0)
        {
            return new LinuxDriveItem(mountPoint, 0, 0, 0);
        }

        long clampedFree = Math.Clamp(availableFreeBytes, 0, totalBytes);
        double total = Math.Round(totalBytes / (1024.0 * 1024.0 * 1024.0), 1);
        double free = Math.Round(clampedFree / (1024.0 * 1024.0 * 1024.0), 1);
        double used = Math.Round(Math.Max(0, total - free), 1);
        double pct = total > 0 ? Math.Round((used / total) * 100.0, 1) : 0;
        return new LinuxDriveItem(mountPoint, used, total, pct);
    }

    public static string ParseOsReleasePrettyName(IEnumerable<string>? lines)
    {
        if (lines is null)
        {
            return "Linux";
        }

        foreach (string line in lines)
        {
            if (line.StartsWith("PRETTY_NAME=", StringComparison.Ordinal))
            {
                string val = line["PRETTY_NAME=".Length..].Trim().Trim('"');
                return string.IsNullOrWhiteSpace(val) ? "Linux" : val;
            }
        }

        return "Linux";
    }

    public static string ParseCpuModelName(IEnumerable<string>? lines)
    {
        if (lines is null)
        {
            return "Linux Processor";
        }

        foreach (string line in lines)
        {
            if (line.StartsWith("model name", StringComparison.OrdinalIgnoreCase))
            {
                string[] parts = line.Split(':', 2);
                if (parts.Length == 2 && !string.IsNullOrWhiteSpace(parts[1]))
                {
                    return parts[1].Trim();
                }
            }
        }

        return "Linux Processor";
    }

    public static double ParseProcStatCpuLoad(string? procStatFirstLine, ref long prevIdle, ref long prevTotal)
    {
        if (string.IsNullOrWhiteSpace(procStatFirstLine))
        {
            return 0;
        }

        var parts = procStatFirstLine.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 5)
        {
            return 0;
        }

        if (!long.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out long user) ||
            !long.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out long nice) ||
            !long.TryParse(parts[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out long sys) ||
            !long.TryParse(parts[4], NumberStyles.Integer, CultureInfo.InvariantCulture, out long idle))
        {
            return 0;
        }

        long iowait = parts.Length > 5 && long.TryParse(parts[5], NumberStyles.Integer, CultureInfo.InvariantCulture, out long io) ? io : 0;
        long irq = parts.Length > 6 && long.TryParse(parts[6], NumberStyles.Integer, CultureInfo.InvariantCulture, out long ir) ? ir : 0;
        long softirq = parts.Length > 7 && long.TryParse(parts[7], NumberStyles.Integer, CultureInfo.InvariantCulture, out long sir) ? sir : 0;
        long steal = parts.Length > 8 && long.TryParse(parts[8], NumberStyles.Integer, CultureInfo.InvariantCulture, out long st) ? st : 0;
        long total = user + nice + sys + idle + iowait + irq + softirq + steal;
        long diffTotal = total - prevTotal;
        long diffIdle = idle - prevIdle;
        prevTotal = total;
        prevIdle = idle;

        if (diffTotal <= 0)
        {
            return 0;
        }

        return Math.Clamp(Math.Round((1.0 - ((double)diffIdle / diffTotal)) * 100.0, 1), 0, 100);
    }

    public static (double UsedGb, double TotalGb, double Pct) ParseProcMemInfo(IEnumerable<string>? lines)
    {
        if (lines is null)
        {
            return (0, 0, 0);
        }

        double totalKb = 0, availKb = 0;
        foreach (string line in lines)
        {
            if (line.StartsWith("MemTotal:", StringComparison.Ordinal))
            {
                string raw = line.Split(':', 2)[1].Replace("kB", string.Empty, StringComparison.OrdinalIgnoreCase).Trim();
                double.TryParse(raw, NumberStyles.Any, CultureInfo.InvariantCulture, out totalKb);
            }
            else if (line.StartsWith("MemAvailable:", StringComparison.Ordinal))
            {
                string raw = line.Split(':', 2)[1].Replace("kB", string.Empty, StringComparison.OrdinalIgnoreCase).Trim();
                double.TryParse(raw, NumberStyles.Any, CultureInfo.InvariantCulture, out availKb);
            }
        }

        if (!double.IsFinite(totalKb) || totalKb <= 0)
        {
            return (0, 0, 0);
        }

        if (!double.IsFinite(availKb))
        {
            availKb = 0;
        }
        double clampedAvail = Math.Clamp(availKb, 0, totalKb);
        double totalGb = Math.Round(totalKb / (1024.0 * 1024.0), 1);
        double usedGb = Math.Round((totalKb - clampedAvail) / (1024.0 * 1024.0), 1);
        double pct = totalGb > 0 ? Math.Round((usedGb / totalGb) * 100.0, 1) : 0;
        return (usedGb, totalGb, pct);
    }

    public static (string Name, double Load, double Temp, double VramUsedMb, double VramTotalMb)? ParseNvidiaSmiCsv(string? output)
    {
        if (string.IsNullOrWhiteSpace(output))
        {
            return null;
        }

        string firstLine = output.Split('\n', StringSplitOptions.RemoveEmptyEntries)[0];
        var cols = firstLine.Split(',');
        if (cols.Length < 5)
        {
            return null;
        }

        static double ParseFiniteNonNeg(string s)
            => double.TryParse(s.Trim(), NumberStyles.Any, CultureInfo.InvariantCulture, out double v) && double.IsFinite(v)
                ? Math.Max(0, v)
                : 0;

        double load = ParseFiniteNonNeg(cols[1]);
        double temp = ParseFiniteNonNeg(cols[2]);
        double vUsed = ParseFiniteNonNeg(cols[3]);
        double vTotal = ParseFiniteNonNeg(cols[4]);
        return (cols[0].Trim(), load, temp, vUsed, vTotal);
    }

    public static LinuxGameItem? ParseSteamAppManifest(string? acfContent, string steamAppsDir)
    {
        if (string.IsNullOrWhiteSpace(acfContent))
        {
            return null;
        }

        string appId = SteamAppIdRegex().Match(acfContent).Groups[1].Value;
        string name = SteamNameRegex().Match(acfContent).Groups[1].Value;
        string install = SteamInstallDirRegex().Match(acfContent).Groups[1].Value;

        if (string.IsNullOrWhiteSpace(name) ||
            name.Contains("Proton", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("Steamworks Common Redistributables", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        return new LinuxGameItem(name, "Steam", Path.Combine(steamAppsDir, "common", install), $"steam://rungameid/{appId}");
    }

    public static IReadOnlyList<string> ParseSteamLibraryPaths(string? vdfContent)
    {
        if (string.IsNullOrWhiteSpace(vdfContent))
        {
            return Array.Empty<string>();
        }

        var list = new List<string>();
        foreach (Match match in SteamPathRegex().Matches(vdfContent))
        {
            string folder = match.Groups[1].Value.Replace(@"\\", @"\").Trim();
            if (!string.IsNullOrWhiteSpace(folder))
            {
                list.Add(folder);
            }
        }

        return list;
    }

    public static bool ParseUfwEnabledFromConf(string? ufwConfText)
    {
        if (string.IsNullOrWhiteSpace(ufwConfText))
        {
            return false;
        }

        foreach (string rawLine in ufwConfText.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'))
        {
            string line = rawLine.Trim();
            if (line.Length == 0 || line.StartsWith('#'))
            {
                continue;
            }

            if (line.StartsWith("ENABLED=", StringComparison.OrdinalIgnoreCase))
            {
                string val = line["ENABLED=".Length..].Trim().Trim('"', '\'');
                return val.Equals("yes", StringComparison.OrdinalIgnoreCase) || val == "1";
            }
        }

        return false;
    }

    public static double ParseProcCpuInfoAverageClockMhz(IEnumerable<string>? lines)
    {
        if (lines is null)
        {
            return 0;
        }

        var clocks = new List<double>();
        foreach (string line in lines)
        {
            if (!line.StartsWith("cpu MHz", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            string[] parts = line.Split(':', 2);
            if (parts.Length == 2 &&
                double.TryParse(parts[1].Trim(), NumberStyles.Any, CultureInfo.InvariantCulture, out double mhz) &&
                double.IsFinite(mhz) &&
                mhz > 0)
            {
                clocks.Add(mhz);
            }
        }

        return clocks.Count > 0 ? Math.Round(clocks.Average(), 0) : 0;
    }

    public static double? ParseHwmonMillidegreesCelsius(string? rawMillidegrees)
    {
        if (string.IsNullOrWhiteSpace(rawMillidegrees))
        {
            return null;
        }

        if (double.TryParse(rawMillidegrees.Trim(), NumberStyles.Any, CultureInfo.InvariantCulture, out double milli) &&
            double.IsFinite(milli) &&
            milli > 10000 &&
            milli < 120000)
        {
            return milli / 1000.0;
        }

        return null;
    }

    public static string SanitizeLinuxLogs(string? rawLogs, int maxLines = 25)
    {
        if (string.IsNullOrWhiteSpace(rawLogs))
        {
            return string.Empty;
        }

        var lines = rawLogs
            .Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace('\r', '\n')
            .Split('\n', StringSplitOptions.RemoveEmptyEntries);

        var selected = maxLines > 0 && lines.Length > maxLines
            ? lines.Skip(lines.Length - maxLines)
            : lines;

        string joined = string.Join('\n', selected);
        joined = ControlCharRegex().Replace(joined, string.Empty);
        joined = LinuxHomePathRegex().Replace(joined, "$1<USER>");
        joined = WindowsUserPathRegex().Replace(joined, "$1<USER>");
        joined = UrlUserInfoRegex().Replace(joined, "$1[REDACTED]@");
        joined = NonnumericPortUserinfoRegex().Replace(joined, "$1[REDACTED]@");
        joined = ApiKeyFlagRegex().Replace(joined, "--api-key [REDACTED]");
        joined = BearerTokenRegex().Replace(joined, "$1[REDACTED]");
        joined = KeyValueSecretRegex().Replace(joined, "$1[REDACTED]");
        joined = ProviderApiTokenRegex().Replace(joined, "[REDACTED]");
        joined = BracketedIpv6Regex().Replace(joined, m =>
        {
            if (!IPAddress.TryParse(m.Groups[1].Value, out IPAddress? addr)) return m.Value;
            return IsLocalIpAddress(addr) ? m.Value : "[REDACTED-IP]";
        });
        joined = BareIpv6Regex().Replace(joined, m =>
        {
            if (!IPAddress.TryParse(m.Groups[1].Value, out IPAddress? addr)) return m.Value;
            return IsLocalIpAddress(addr) ? m.Value : "[REDACTED-IP]";
        });
        joined = Ipv4Regex().Replace(joined, m =>
        {
            string ipTok = m.Groups[1].Value;
            if (!IPAddress.TryParse(ipTok, out IPAddress? v4) || v4.AddressFamily != AddressFamily.InterNetwork)
            {
                return m.Value;
            }
            if (IsPrivateOrLoopbackIpv4(ipTok))
            {
                return m.Value;
            }

            string prefix = joined[..m.Index];
            if (VersionPrefixRegex().IsMatch(prefix))
            {
                return m.Value;
            }

            return "[REDACTED-IP]";
        });
        return joined.Trim();
    }

    private static bool IsLocalIpAddress(IPAddress addr)
    {
        if (addr.Equals(IPAddress.IPv6Any) || addr.Equals(IPAddress.Any))
        {
            return true;
        }
        if (addr.AddressFamily == AddressFamily.InterNetwork)
        {
            byte[] b = addr.GetAddressBytes();
            return IsLocalIpv4Bytes(b);
        }
        if (addr.AddressFamily != AddressFamily.InterNetworkV6)
            return false;
        if (addr.IsIPv4MappedToIPv6)
            return IsLocalIpv4Bytes(addr.MapToIPv4().GetAddressBytes());
        if (IPAddress.IsLoopback(addr) || addr.IsIPv6LinkLocal)
            return true;
        byte[] bytes = addr.GetAddressBytes();
        return (bytes[0] & 0xFE) == 0xFC;
    }

    private static bool IsPrivateOrLoopbackIpv4(string ip)
    {
        if (!IPAddress.TryParse(ip, out var addr) ||
            addr.AddressFamily != AddressFamily.InterNetwork)
        {
            return false;
        }

        return IsLocalIpv4Bytes(addr.GetAddressBytes());
    }

    private static bool IsLocalIpv4Bytes(byte[] b)
        => b[0] == 0
            || b[0] == 10
            || b[0] == 127
            || (b[0] == 169 && b[1] == 254)
            || (b[0] == 172 && b[1] >= 16 && b[1] <= 31)
            || (b[0] == 192 && b[1] == 168);

    public static (bool Hardened, string Status) EvaluateSshdHardening(string? sshdConfigText)
    {
        if (string.IsNullOrWhiteSpace(sshdConfigText))
        {
            return (true, "No sshd_config readable / default");
        }

        string? permitRoot = null;
        string? passwordAuth = null;
        string? emptyPasswords = null;
        string? permitUserEnv = null;
        string? hostbasedAuth = null;
        string? kbdInteractive = null;
        string? challengeResp = null;

        foreach (string rawLine in sshdConfigText.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'))
        {
            string line = rawLine.Trim();
            if (line.Length == 0 || line.StartsWith('#'))
            {
                continue;
            }

            string[] parts = line.Split((char[]?)null, 2, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2)
            {
                continue;
            }

            string key = parts[0].ToLowerInvariant();
            string val = parts[1].Split('#', 2)[0].Trim().ToLowerInvariant();
            if (key == "permitrootlogin" && permitRoot is null)
            {
                permitRoot = val;
            }
            else if (key == "passwordauthentication" && passwordAuth is null)
            {
                passwordAuth = val;
            }
            else if (key == "permitemptypasswords" && emptyPasswords is null)
            {
                emptyPasswords = val;
            }
            else if (key == "permituserenvironment" && permitUserEnv is null)
            {
                permitUserEnv = val;
            }
            else if (key == "hostbasedauthentication" && hostbasedAuth is null)
            {
                hostbasedAuth = val;
            }
            else if (key == "kbdinteractiveauthentication" && kbdInteractive is null)
            {
                kbdInteractive = val;
            }
            else if (key == "challengeresponseauthentication" && challengeResp is null)
            {
                challengeResp = val;
            }
        }

        bool rootWeak = permitRoot == "yes";
        bool passWeak = passwordAuth == "yes";
        bool emptyWeak = emptyPasswords == "yes";
        bool envWeak = permitUserEnv == "yes";
        bool hostAuthWeak = hostbasedAuth == "yes";
        bool kbdWeak = kbdInteractive == "yes";
        bool challWeak = challengeResp == "yes";
        if (rootWeak || passWeak || emptyWeak || envWeak || hostAuthWeak || kbdWeak || challWeak)
        {
            var issues = new List<string>();
            if (rootWeak) issues.Add("PermitRootLogin yes");
            if (passWeak) issues.Add("PasswordAuthentication yes");
            if (emptyWeak) issues.Add("PermitEmptyPasswords yes");
            if (envWeak) issues.Add("PermitUserEnvironment yes");
            if (hostAuthWeak) issues.Add("HostbasedAuthentication yes");
            if (kbdWeak) issues.Add("KbdInteractiveAuthentication yes");
            if (challWeak) issues.Add("ChallengeResponseAuthentication yes");
            return (false, "Weak: " + string.Join(", ", issues));
        }

        return (true, $"Hardened (Root={permitRoot ?? "default"}, PassAuth={passwordAuth ?? "default"})");
    }

    /// <summary>
    /// Evaluates OpenSSH hardening across ordered drop-in overrides (/etc/ssh/sshd_config.d/*.conf)
    /// followed by main /etc/ssh/sshd_config, honoring OpenSSH first-match-wins precedence.
    /// </summary>
    public static (bool Hardened, string Status) EvaluateSshdConfigSources(IEnumerable<string>? dropInConfigs, string? mainSshdConfig)
    {
        var parts = new List<string>();
        if (dropInConfigs is not null)
        {
            foreach (string cfg in dropInConfigs)
            {
                if (!string.IsNullOrWhiteSpace(cfg))
                {
                    parts.Add(cfg);
                }
            }
        }

        if (!string.IsNullOrWhiteSpace(mainSshdConfig))
        {
            parts.Add(mainSshdConfig);
        }

        return EvaluateSshdHardening(string.Join("\n", parts));
    }

    public static (bool Hardened, string Status) EvaluateKernelKptrRestrict(string? rawValue)
        => int.TryParse((rawValue ?? string.Empty).Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int v) && v >= 1
            ? (true, $"Restricted ({v})")
            : (false, $"Exposed ({(string.IsNullOrWhiteSpace(rawValue) ? "unavailable" : rawValue.Trim())})");

    public static (bool Hardened, string Status) EvaluateKernelPtraceScope(string? rawValue)
        => int.TryParse((rawValue ?? string.Empty).Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int v) && v >= 1
            ? (true, $"Restricted ({v})")
            : (false, $"Unrestricted ({(string.IsNullOrWhiteSpace(rawValue) ? "unavailable" : rawValue.Trim())})");

    public static (bool Hardened, string Status) EvaluateKernelDmesgRestrict(string? rawValue)
        => int.TryParse((rawValue ?? string.Empty).Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int v) && v >= 1
            ? (true, $"Restricted ({v})")
            : (false, $"Unrestricted ({(string.IsNullOrWhiteSpace(rawValue) ? "unavailable" : rawValue.Trim())})");

    public static (bool Hardened, string Status) EvaluateKernelUnprivilegedBpf(string? rawValue)
        => int.TryParse((rawValue ?? string.Empty).Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int v) && v >= 1
            ? (true, $"Disabled for non-root ({v})")
            : (false, $"Allowed ({(string.IsNullOrWhiteSpace(rawValue) ? "unavailable" : rawValue.Trim())})");

    public static (bool Hardened, string Status) EvaluateKernelSuidDumpable(string? rawValue)
        => int.TryParse((rawValue ?? string.Empty).Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int v) && v == 0
            ? (true, "Disabled (0)")
            : (false, $"Allowed ({(string.IsNullOrWhiteSpace(rawValue) ? "unavailable" : rawValue.Trim())})");

    public static (bool Hardened, string Status) EvaluateKernelAslr(string? rawValue)
        => int.TryParse((rawValue ?? string.Empty).Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int v) && v >= 2
            ? (true, $"Full ASLR ({v})")
            : (false, $"Weak/Disabled ASLR ({(string.IsNullOrWhiteSpace(rawValue) ? "unavailable" : rawValue.Trim())})");

    public static string SanitizeAccentHex(string? hex, string fallback = "#00E5FF")
    {
        if (string.IsNullOrWhiteSpace(hex))
        {
            return fallback;
        }

        string trimmed = hex.Trim();
        return HexAccentRegex().IsMatch(trimmed) ? trimmed.ToUpperInvariant() : fallback;
    }

    public static (bool Hardened, string Status) EvaluateSudoNopasswdRules(string? sudoersText)
    {
        if (string.IsNullOrWhiteSpace(sudoersText))
        {
            return (true, "No passwordless sudo rules found");
        }

        int hits = 0;
        bool wildcardAll = false;
        foreach (string rawLine in sudoersText.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'))
        {
            string line = rawLine.Trim();
            if (line.Length == 0 || line.StartsWith('#'))
            {
                continue;
            }
            if (line.StartsWith("Defaults", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            if (line.Contains("NOPASSWD:", StringComparison.OrdinalIgnoreCase))
            {
                hits++;
                if (line.Contains("ALL", StringComparison.OrdinalIgnoreCase))
                {
                    wildcardAll = true;
                }
            }
        }

        if (hits == 0)
        {
            return (true, "No passwordless sudo rules found");
        }

        return wildcardAll
            ? (false, $"High risk: {hits} NOPASSWD ALL rule(s) active")
            : (false, $"Caution: {hits} NOPASSWD rule(s) active");
    }

    public static (int Score, string Summary) ComputeLinuxSecuritySummary(IEnumerable<LinuxSecurityCheckItem> checks)
    {
        var list = checks.ToList();
        if (list.Count == 0)
        {
            return (0, "Security Score: 0/100 (0/0 checks hardened)");
        }

        int passed = list.Count(c => c.IsHealthy);
        int score = (int)Math.Round((passed / (double)list.Count) * 100.0);
        return (score, $"Security Score: {score}/100 ({passed}/{list.Count} checks hardened)");
    }

    /// <summary>
    /// Scans cron and user systemd unit definitions for pipe-to-shell, reverse shells,
    /// decoded payloads, or execution directly out of volatile staging paths.
    /// </summary>
    public static (bool Hardened, string Status) EvaluateLinuxPersistenceRisks(string? rawPersistenceText)
    {
        if (string.IsNullOrWhiteSpace(rawPersistenceText))
        {
            return (true, "No suspicious cron/systemd persistence rules detected");
        }

        int hits = 0;
        bool hasHigh = false;
        var flags = new HashSet<string>(StringComparer.Ordinal);

        foreach (string rawLine in rawPersistenceText.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'))
        {
            string line = rawLine.Trim();
            if (line.Length == 0 || line.StartsWith('#'))
            {
                continue;
            }

            bool matched = false;
            if (CronPipeToShellRegex().IsMatch(line))
            {
                hasHigh = true;
                matched = true;
                flags.Add("pipe-to-shell");
            }
            if (CronReverseShellRegex().IsMatch(line))
            {
                hasHigh = true;
                matched = true;
                flags.Add("reverse-shell");
            }
            if (CronEncodedExecRegex().IsMatch(line))
            {
                matched = true;
                flags.Add("base64-decode");
            }
            if (CronVolatilePathRegex().IsMatch(line))
            {
                matched = true;
                flags.Add("volatile-staging-path");
            }
            if (CronPythonOneLinerRegex().IsMatch(line))
            {
                hasHigh = true;
                matched = true;
                flags.Add("python-cradle");
            }
            if (LdPreloadHijackRegex().IsMatch(line))
            {
                hasHigh = true;
                matched = true;
                flags.Add("ld-preload-hijack");
            }
            if (ShellHookPersistenceRegex().IsMatch(line))
            {
                matched = true;
                flags.Add("shell-hook");
            }
            if (KernelOrFirewallTamperRegex().IsMatch(line))
            {
                hasHigh = true;
                matched = true;
                flags.Add("defense-tamper");
            }
            if (SshKeyOrSudoBackdoorRegex().IsMatch(line))
            {
                hasHigh = true;
                matched = true;
                flags.Add("privilege-backdoor");
            }

            if (matched)
            {
                hits++;
            }
        }

        if (hits == 0)
        {
            return (true, "No suspicious cron/systemd persistence rules detected");
        }

        string severity = hasHigh ? "HIGH" : "MEDIUM";
        return (false, $"Alert ({severity}): {hits} suspicious cron/systemd rule(s) ({string.Join(", ", flags)})");
    }

    public static (bool Hardened, string Status) EvaluateLdPreloadFile(string? rawContent)
    {
        if (string.IsNullOrWhiteSpace(rawContent))
        {
            return (true, "No global /etc/ld.so.preload entries");
        }

        var entries = rawContent.Replace("\r\n", "\n", StringComparison.Ordinal)
            .Split('\n')
            .Select(l => l.Trim())
            .Where(l => l.Length > 0 && !l.StartsWith('#'))
            .ToList();
        if (entries.Count == 0)
        {
            return (true, "No active /etc/ld.so.preload entries");
        }

        string preview = SanitizeLinuxLogs(string.Join(", ", entries.Take(3)), maxLines: 1);
        return (false, $"Alert (HIGH): {entries.Count} /etc/ld.so.preload library hook(s): {preview}");
    }

    /// <summary>
    /// Neutralizes spreadsheet formula injection prefixes while preserving signed numeric values.
    /// </summary>
    public static string SanitizeCsvCell(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }

        string safeValue = SanitizeLinuxLogs(value, maxLines: 0)
            .Replace("\r\n", " ", StringComparison.Ordinal)
            .Replace('\r', ' ')
            .Replace('\n', ' ');
        string trimmedStart = safeValue.TrimStart(' ', '\t');
        if (safeValue.Length > 0 && (safeValue[0] == '\t' || (trimmedStart.Length > 0 && trimmedStart[0] is '=' or '+' or '-' or '@')))
        {
            if (trimmedStart.Length > 0 && trimmedStart[0] is '+' or '-' &&
                double.TryParse(trimmedStart, NumberStyles.Float, CultureInfo.InvariantCulture, out _))
            {
                return safeValue;
            }

            return "'" + safeValue;
        }

        return safeValue;
    }

    /// <summary>
    /// Reads dynamic virtual files (/proc, /sys) using FileShare.ReadWrite | FileShare.Delete
    /// with a hard byte ceiling so kernel updates or oversized files never exhaust memory.
    /// </summary>
    public static string ReadSharedTextSafe(string path, int maxBytes = 1024 * 1024)
    {
        if (string.IsNullOrWhiteSpace(path) || maxBytes <= 0 || !File.Exists(path))
        {
            return string.Empty;
        }

        try
        {
            using var fs = new FileStream(
                path,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete,
                bufferSize: 4096,
                FileOptions.SequentialScan);
            return ReadBoundedUtf8FromStream(fs, maxBytes, throwOnExceed: false);
        }
        catch
        {
            return string.Empty;
        }
    }

    public static IReadOnlyList<string> ReadSharedLinesSafe(string path, int maxBytes = 1024 * 1024)
    {
        string text = ReadSharedTextSafe(path, maxBytes);
        if (string.IsNullOrEmpty(text))
        {
            return Array.Empty<string>();
        }

        return text.Split(new[] { "\r\n", "\n" }, StringSplitOptions.None);
    }

    /// <summary>
    /// Safely reads a UTF-8 text file after failing closed on symlink/reparse ancestors and enforcing a strict byte limit.
    /// </summary>
    public static string ReadSafeTextFile(string? path, int maxBytes = 1024 * 1024)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxBytes);
        if (HasSymlinkOrReparseInPath(path))
        {
            throw new UnauthorizedAccessException(
                SanitizeLinuxLogs($"Refused symlink/reparse or invalid file path: {path}", maxLines: 1));
        }

        string fullPath = Path.GetFullPath(path!);
        using var fs = new FileStream(
            fullPath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read | FileShare.Delete,
            bufferSize: 4096,
            FileOptions.SequentialScan);
        if (HasSymlinkOrReparseInPath(fullPath))
        {
            throw new UnauthorizedAccessException(
                SanitizeLinuxLogs($"Refused symlink/reparse or invalid file path: {fullPath}", maxLines: 1));
        }
        if (fs.CanSeek && fs.Length > maxBytes)
        {
            throw new InvalidDataException($"File exceeds {maxBytes} byte safety cap.");
        }
        return ReadBoundedUtf8FromStream(fs, maxBytes, throwOnExceed: true);
    }

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    /// <summary>
    /// Atomically writes UTF-8 text via a temporary sibling file after fail-closed symlink/reparse ancestor checks
    /// and a pre-move TOCTOU validation.
    /// </summary>
    public static void WriteAtomicUtf8Text(string? targetPath, string content)
    {
        (string fullPath, string tmpPath) = PrepareAtomicWriteTempPath(targetPath);
        try
        {
            File.WriteAllText(tmpPath, content, Utf8NoBom);
            CommitAtomicTempFile(fullPath, tmpPath);
            tmpPath = string.Empty;
        }
        finally
        {
            TryDeleteTempFile(tmpPath);
        }
    }

    /// <summary>
    /// Async variant of <see cref="WriteAtomicUtf8Text"/> sharing the same symlink/TOCTOU guards and cleanup.
    /// </summary>
    public static async Task WriteAtomicUtf8TextAsync(
        string? targetPath,
        string content,
        CancellationToken cancellationToken = default)
    {
        (string fullPath, string tmpPath) = PrepareAtomicWriteTempPath(targetPath);
        try
        {
            await File.WriteAllTextAsync(tmpPath, content, Utf8NoBom, cancellationToken).ConfigureAwait(false);
            CommitAtomicTempFile(fullPath, tmpPath);
            tmpPath = string.Empty;
        }
        finally
        {
            TryDeleteTempFile(tmpPath);
        }
    }

    private static (string FullPath, string TmpPath) PrepareAtomicWriteTempPath(string? targetPath)
    {
        if (HasSymlinkOrReparseInPath(targetPath))
        {
            throw new UnauthorizedAccessException(
                SanitizeLinuxLogs($"Refused symlink/reparse target path: {targetPath}", maxLines: 1));
        }

        string fullPath = Path.GetFullPath(targetPath!);
        string? parentDir = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(parentDir))
        {
            Directory.CreateDirectory(parentDir);
            if (HasSymlinkOrReparseInPath(fullPath))
            {
                throw new UnauthorizedAccessException(
                    SanitizeLinuxLogs($"Refused symlink/reparse target path: {fullPath}", maxLines: 1));
            }
        }

        string tmpPath = $"{fullPath}.{Guid.NewGuid():N}.tmp";
        return (fullPath, tmpPath);
    }

    private static void CommitAtomicTempFile(string fullPath, string tmpPath)
    {
        if (HasSymlinkOrReparseInPath(fullPath))
        {
            throw new UnauthorizedAccessException(
                SanitizeLinuxLogs($"Refused symlink/reparse target path: {fullPath}", maxLines: 1));
        }

        File.Move(tmpPath, fullPath, overwrite: true);
    }

    private static void TryDeleteTempFile(string tmpPath)
    {
        if (string.IsNullOrWhiteSpace(tmpPath))
        {
            return;
        }

        try
        {
            if (File.Exists(tmpPath))
            {
                File.Delete(tmpPath);
            }
        }
        catch
        {
        }
    }

    private static string ReadBoundedUtf8FromStream(Stream stream, int maxBytes, bool throwOnExceed)
    {
        int initialCapacity = stream.CanSeek && stream.Length > 0 && stream.Length <= maxBytes
            ? (int)stream.Length
            : 4096;
        using var ms = new MemoryStream(initialCapacity);
        byte[] buffer = new byte[4096];
        int total = 0;

        while (true)
        {
            int remaining = (maxBytes - total) + 1;
            int toRead = Math.Min(buffer.Length, remaining);
            int read = stream.Read(buffer, 0, toRead);
            if (read <= 0)
            {
                break;
            }

            if (total + read > maxBytes)
            {
                if (throwOnExceed)
                {
                    throw new InvalidDataException($"File exceeds maximum safe byte limit of {maxBytes} bytes.");
                }

                int keep = maxBytes - total;
                if (keep > 0)
                {
                    ms.Write(buffer, 0, keep);
                }
                break;
            }

            ms.Write(buffer, 0, read);
            total += read;
        }

        ms.Position = 0;
        using var reader = new StreamReader(ms, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd();
    }

    private static string SafeMdInline(string? value) =>
        (value ?? string.Empty)
            .Replace("\r", " ", StringComparison.Ordinal)
            .Replace("\n", " ", StringComparison.Ordinal)
            .Replace("`", "'", StringComparison.Ordinal)
            .Trim();

    /// <summary>
    /// Formats a sanitized, Markdown-injection-safe Linux audit report with code-fence & IP/secret protection.
    /// </summary>
    public static string BuildLinuxAuditMarkdown(
        LinuxSnapshot snap,
        IEnumerable<LinuxSecurityCheckItem> secChecks,
        string? errorLogs)
    {
        var inv = CultureInfo.InvariantCulture;
        var sb = new System.Text.StringBuilder();
        sb.AppendLine("# PCMan Cryo Pro (Linux) — System Audit Report");
        sb.AppendLine($"- **Generated**: {DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", inv)}");
        sb.AppendLine($"- **Distro**: {SafeMdInline(snap.DistroName)} (`{SafeMdInline(snap.KernelVersion)}`)");
        sb.AppendLine($"- **CPU**: {SafeMdInline(snap.CpuName)} (`{snap.CpuLoadPercent.ToString("0.0", inv)}%`, `{snap.CpuTempCelsius.ToString("0.0", inv)}°C`, `{snap.CpuClockMhz.ToString("0", inv)} MHz`, Fan `{snap.CpuFanRpm.ToString("0", inv)} RPM`)");
        sb.AppendLine($"- **GPU**: {SafeMdInline(snap.GpuName)} (`{snap.GpuLoadPercent.ToString("0.0", inv)}%`, VRAM `{snap.GpuVramUsedMb.ToString("0", inv)}/{snap.GpuVramTotalMb.ToString("0", inv)} MB`)");
        sb.AppendLine($"- **RAM**: `{snap.RamUsedGb.ToString("0.00", inv)}/{snap.RamTotalGb.ToString("0.00", inv)} GB` (`{snap.RamLoadPercent.ToString("0.0", inv)}%`)");
        sb.AppendLine($"- **Battery**: {SafeMdInline(snap.BatterySummary)} | **Health Score**: `{snap.HealthScore}/100`");
        sb.AppendLine();
        var checkList = secChecks as IReadOnlyList<LinuxSecurityCheckItem> ?? secChecks.ToList();
        var (_, secSummary) = ComputeLinuxSecuritySummary(checkList);
        sb.AppendLine("## Security Audit");
        sb.AppendLine($"- **{SafeMdInline(secSummary)}**");
        foreach (var c in checkList)
        {
            sb.AppendLine($"- **{SafeMdInline(c.Name)}**: {SafeMdInline(c.Status)}");
        }
        sb.AppendLine();
        sb.AppendLine("## Recent System Errors");
        sb.AppendLine("```text");
        string safeErrors = SanitizeLinuxLogs(errorLogs ?? string.Empty, maxLines: 25)
            .Replace("```", "'''", StringComparison.Ordinal);
        sb.AppendLine(safeErrors);
        sb.AppendLine("```");

        return SanitizeLinuxLogs(sb.ToString(), maxLines: 0);
    }

    internal static bool IsAllowedOstreeHomeLink(string fullPath, string? linkTarget, bool isLinux)
    {
        if (!isLinux || string.IsNullOrWhiteSpace(linkTarget))
        {
            return false;
        }

        string cleanPath = fullPath.TrimEnd('/');
        if (!string.Equals(cleanPath, "/home", StringComparison.Ordinal))
        {
            return false;
        }

        string cleanTarget = linkTarget.Trim().TrimEnd('/');
        return string.Equals(cleanTarget, "var/home", StringComparison.Ordinal) ||
               string.Equals(cleanTarget, "/var/home", StringComparison.Ordinal);
    }

    /// <summary>
    /// Returns true if the path is invalid/blank, contains control characters, or if the target file or
    /// any existing ancestor directory is a symbolic link or NTFS reparse point (fail-closed).
    /// Allows the standard Linux ostree <c>/home -&gt; /var/home</c> system link on immutable distros.
    /// </summary>
    public static bool HasSymlinkOrReparseInPath(string? fullPath)
    {
        if (string.IsNullOrWhiteSpace(fullPath) || fullPath.Any(char.IsControl))
            return true;

        try
        {
            string normalized = Path.GetFullPath(fullPath);
            var leafFileInfo = new FileInfo(normalized);
            if (leafFileInfo.LinkTarget is not null ||
                ((int)leafFileInfo.Attributes != -1 && (leafFileInfo.Attributes & FileAttributes.ReparsePoint) != 0))
            {
                return true;
            }

            DirectoryInfo? dir = Directory.Exists(normalized)
                ? new DirectoryInfo(normalized)
                : new DirectoryInfo(Path.GetDirectoryName(normalized) ?? string.Empty);

            bool isLinux = OperatingSystem.IsLinux();
            while (dir is not null && dir.Parent is not null)
            {
                if (dir.Exists && (dir.LinkTarget is not null || (dir.Attributes & FileAttributes.ReparsePoint) != 0))
                {
                    if (!IsAllowedOstreeHomeLink(dir.FullName, dir.LinkTarget, isLinux))
                        return true;
                }
                dir = dir.Parent;
            }
        }
        catch
        {
            return true;
        }

        return false;
    }

    /// <summary>
    /// Recursively deletes files inside cache/trash directories while refusing to traverse into
    /// symlinks or NTFS reparse points (deletes only the link itself without touching targets).
    /// </summary>
    public static long CleanDirectorySafeNoSymlinkFollow(string rootDir)
    {
        if (string.IsNullOrWhiteSpace(rootDir) || !Directory.Exists(rootDir))
        {
            return 0;
        }

        try
        {
            var rootInfo = new DirectoryInfo(rootDir);
            if ((rootInfo.Attributes & FileAttributes.ReparsePoint) != 0 || rootInfo.LinkTarget is not null)
            {
                return 0;
            }
        }
        catch
        {
            return 0;
        }

        long cleaned = 0;
        var stack = new Stack<string>();
        stack.Push(rootDir);
        var emptyDirsToDelete = new List<string>();

        while (stack.Count > 0)
        {
            string current = stack.Pop();
            IEnumerable<string> entries;
            try
            {
                entries = Directory.EnumerateFileSystemEntries(current);
            }
            catch
            {
                continue;
            }

            foreach (string entry in entries)
            {
                try
                {
                    FileAttributes attrs = File.GetAttributes(entry);
                    bool isDir = (attrs & FileAttributes.Directory) != 0;
                    bool isReparse = (attrs & FileAttributes.ReparsePoint) != 0;
                    if (!isReparse)
                    {
                        FileSystemInfo fsi = isDir ? new DirectoryInfo(entry) : new FileInfo(entry);
                        isReparse = fsi.LinkTarget is not null;
                    }

                    if (isReparse)
                    {
                        if (isDir)
                        {
                            Directory.Delete(entry, recursive: false);
                        }
                        else
                        {
                            File.Delete(entry);
                        }
                        cleaned++;
                    }
                    else if (isDir)
                    {
                        stack.Push(entry);
                        emptyDirsToDelete.Add(entry);
                    }
                    else
                    {
                        File.Delete(entry);
                        cleaned++;
                    }
                }
                catch
                {
                    // Skip locked or inaccessible entries safely.
                }
            }
        }

        for (int i = emptyDirsToDelete.Count - 1; i >= 0; i--)
        {
            try
            {
                string dir = emptyDirsToDelete[i];
                if (Directory.Exists(dir) && !Directory.EnumerateFileSystemEntries(dir).Any())
                {
                    Directory.Delete(dir, recursive: false);
                }
            }
            catch
            {
            }
        }

        return cleaned;
    }
}
