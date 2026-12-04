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
