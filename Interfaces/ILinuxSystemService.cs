using PCMan.Linux.Models;

namespace PCMan.Linux.Interfaces;

public interface ILinuxSystemService
{
    Task<LinuxSnapshot> GetSnapshotAsync();
    Task<string> ApplyPowerModeAsync(string mode);
    Task<string> SetCpuFrequencyCapPercentAsync(int percent);
    Task<string> CleanRamAndCachesAsync();
    Task<IReadOnlyList<LinuxProcessItem>> GetTopProcessesAsync(int maxCount = 20);
    string KillProcess(int pid);
    IReadOnlyList<LinuxGameItem> ScanGames();
    void LaunchGame(LinuxGameItem game);
    bool TryLaunchGame(LinuxGameItem game, out string message)
    {
        LaunchGame(game);
        message = $"Launched {game.Title}.";
        return true;
    }
    IReadOnlyList<LinuxDriveItem> GetDrives();
    Task<string> PingHostAsync(string host);
    string ScanLinuxErrorLogs();
    Task<IReadOnlyList<LinuxDnsBenchmarkItem>> RunDnsBenchmarkAsync() => Task.FromResult<IReadOnlyList<LinuxDnsBenchmarkItem>>(Array.Empty<LinuxDnsBenchmarkItem>());
    IReadOnlyList<LinuxSecurityCheckItem> RunLinuxSecurityAudit() => Array.Empty<LinuxSecurityCheckItem>();
    Task<string> ExportLinuxMarkdownAuditAsync(LinuxSnapshot snap) => Task.FromResult(string.Empty);
    LinuxSettings LoadSettings() => new();
    void SaveSettings(LinuxSettings settings) { }
}
