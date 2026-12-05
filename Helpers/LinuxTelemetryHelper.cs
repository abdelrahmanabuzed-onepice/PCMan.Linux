using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using PCMan.Linux.Models;

namespace PCMan.Linux.Helpers;

/// <summary>
/// Pure, deterministic Linux telemetry parsing, health scoring, formatting, and log sanitization helpers.
/// Testable on both Linux and Windows runners without requiring /proc, sysfs, or pkexec.
/// </summary>
public static partial class LinuxTelemetryHelper
{
    [GeneratedRegex("\"appid\"\\s+\"(\\d+)\"", RegexOptions.IgnoreCase)]
    private static partial Regex SteamAppIdRegex();

    [GeneratedRegex("\"name\"\\s+\"([^\"]+)\"", RegexOptions.IgnoreCase)]
    private static partial Regex SteamNameRegex();

    [GeneratedRegex("\"installdir\"\\s+\"([^\"]+)\"", RegexOptions.IgnoreCase)]
    private static partial Regex SteamInstallDirRegex();

    [GeneratedRegex(@"(/home/)([^/\r\n\s""']+)")]
    private static partial Regex LinuxHomePathRegex();

    [GeneratedRegex(@"--api-key\s+(\S+)", RegexOptions.IgnoreCase)]
    private static partial Regex ApiKeyFlagRegex();

    [GeneratedRegex(@"(Bearer\s+)[A-Za-z0-9._\-~+/=]+", RegexOptions.IgnoreCase)]
    private static partial Regex BearerTokenRegex();

    [GeneratedRegex(@"((?:api[_-]?key|password|passwd|pwd|secret|token)\s*[:=]\s*)([^\s,;""']+)", RegexOptions.IgnoreCase)]
    private static partial Regex KeyValueSecretRegex();

    [GeneratedRegex(@"([A-Za-z0-9+.-]+://)([^:\s/@]+):([^@\s/]+)@")]
    private static partial Regex UrlUserInfoRegex();

    [GeneratedRegex(@"(?<![A-Za-z0-9._-])\b(?:(?:25[0-5]|2[0-4]\d|1?\d?\d)\.){3}(?:25[0-5]|2[0-4]\d|1?\d?\d)\b(?![A-Za-z0-9._-])")]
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

    public static bool IsProtectedPid(int pid, int currentProcessId)
        => pid <= 2 || pid == currentProcessId;

    public static bool ShouldSkipMountPoint(string? mountPoint)
        => string.IsNullOrWhiteSpace(mountPoint) ||
           mountPoint.StartsWith("/snap", StringComparison.Ordinal) ||
           mountPoint.StartsWith("/boot", StringComparison.Ordinal);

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
        long total = user + nice + sys + idle + iowait;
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

        if (totalKb <= 0)
        {
            return (0, 0, 0);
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

        double.TryParse(cols[1].Trim(), NumberStyles.Any, CultureInfo.InvariantCulture, out double load);
        double.TryParse(cols[2].Trim(), NumberStyles.Any, CultureInfo.InvariantCulture, out double temp);
        double.TryParse(cols[3].Trim(), NumberStyles.Any, CultureInfo.InvariantCulture, out double vUsed);
        double.TryParse(cols[4].Trim(), NumberStyles.Any, CultureInfo.InvariantCulture, out double vTotal);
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
        joined = UrlUserInfoRegex().Replace(joined, "$1[REDACTED]@");
        joined = ApiKeyFlagRegex().Replace(joined, "--api-key [REDACTED]");
        joined = BearerTokenRegex().Replace(joined, "$1[REDACTED]");
        joined = KeyValueSecretRegex().Replace(joined, "$1[REDACTED]");
        joined = Ipv4Regex().Replace(joined, m =>
        {
            if (m.Value is "127.0.0.1" or "0.0.0.0")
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
}
