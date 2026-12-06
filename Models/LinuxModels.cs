namespace PCMan.Linux.Models;

public sealed record LinuxSnapshot(
    string DistroName,
    string KernelVersion,
    bool IsRoot,
    string CpuName,
    double CpuLoadPercent,
    double CpuTempCelsius,
    double CpuClockMhz,
    double CpuFanRpm,
    string GpuName,
    double GpuLoadPercent,
    double GpuTempCelsius,
    double GpuVramUsedMb,
    double GpuVramTotalMb,
    double RamUsedGb,
    double RamTotalGb,
    double RamLoadPercent,
    string BatterySummary,
    int HealthScore);

public sealed record LinuxProcessItem(int Pid, string Name, double MemoryMb);

public sealed record LinuxGameItem(string Title, string Platform, string InstallPath, string LaunchUri);

public sealed record LinuxDriveItem(string MountPoint, double UsedGb, double TotalGb, double UsedPercent);

public sealed record LinuxDnsBenchmarkItem(string Provider, string Ip, double AvgMs, bool Reachable);

public sealed record LinuxSecurityCheckItem(string Name, string Status, bool IsHealthy);

public sealed record LinuxSettings(
    int CpuCapPercent = 85,
    bool AutoCoolGuard = true,
    double AutoCoolTempC = 82.0,
    string ThemeAccentHex = "#00E5FF");
