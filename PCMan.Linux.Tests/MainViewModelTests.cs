using PCMan.Linux.Interfaces;
using PCMan.Linux.Models;
using PCMan.Linux.Services;
using PCMan.Linux.ViewModels;
using Xunit;

namespace PCMan.Linux.Tests;

public sealed class MainViewModelTests
{
    [Fact]
    public async Task MainViewModel_RefreshAllAndCommands_UpdateStateWithoutDispatcher()
    {
        var stub = new StubLinuxSystemService();
        var vm = new MainViewModel(stub, startTimer: false);

        await vm.RefreshAllCommand.ExecuteAsync(null);

        Assert.Contains("Ubuntu 24.04.1 LTS", vm.DistroBanner);
        Assert.Equal(85, vm.HealthScore);
        Assert.Equal("82.5 °C", vm.CpuTemp);
        Assert.Equal("4100 MHz", vm.CpuClock);
        Assert.Equal("1900 RPM", vm.CpuFan);
        Assert.Equal("2048 / 8192 MB", vm.GpuVram);
        Assert.Equal("10.0 / 16.0 GB", vm.RamUsage);
        Assert.Single(vm.TopProcesses);
        Assert.Single(vm.Games);
        Assert.Single(vm.Drives);

        await vm.SilentCoolCommand.ExecuteAsync(null);
        Assert.Equal("power-saver", stub.LastPowerMode);
        Assert.Equal(85, stub.LastCpuCap);

        await vm.GamingModeCommand.ExecuteAsync(null);
        Assert.Equal("performance", stub.LastPowerMode);
        Assert.Equal(100, stub.LastCpuCap);

        await vm.KillProcessCommand.ExecuteAsync(vm.TopProcesses[0]);
        Assert.Equal(9001, stub.LastKilledPid);

        vm.ScanLogsCommand.Execute(null);
        Assert.Equal("sanitized log output", vm.ScannedLogs);
    }

    [Fact]
    public async Task MainViewModel_V229ParityCommands_UpdateDnsSecurityAuditAndAccent()
    {
        var stub = new StubLinuxSystemService();
        var vm = new MainViewModel(stub, startTimer: false);

        await vm.RunDnsBenchmarkCommand.ExecuteAsync(null);
        Assert.Equal(2, vm.DnsBenchmarks.Count);
        Assert.Contains("Cloudflare", vm.DnsSummary);
        Assert.Contains("1.1.1.1", vm.DnsSummary);

        vm.RunSecurityAuditCommand.Execute(null);
        Assert.Equal(2, vm.SecurityChecks.Count);
        Assert.Contains("1/2 healthy", vm.SecuritySummary);

        await vm.ExportAuditMarkdownCommand.ExecuteAsync(null);
        Assert.Contains("audit.md", vm.StatusMessage);

        vm.CpuCapPercent = 80;
        vm.SwitchAccentCommand.Execute("#FF2A85");
        Assert.Equal("#FF2A85", vm.AccentHex);
        Assert.NotNull(stub.SavedSettings);
        Assert.Equal(80, stub.SavedSettings!.CpuCapPercent);
        Assert.Equal("#FF2A85", stub.SavedSettings.ThemeAccentHex);
    }

    [Fact]
    public void LinuxSystemService_SettingsPersistence_SavesAndClampsBounds()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"pcman_linux_test_{Guid.NewGuid():N}");
        string settingsFile = Path.Combine(tempDir, "settings.json");
        try
        {
            var svc = new LinuxSystemService(settingsFile);
            svc.SaveSettings(new LinuxSettings(CpuCapPercent: 150, AutoCoolGuard: true, AutoCoolTempC: 120, ThemeAccentHex: "#00FF9D"));
            Assert.True(File.Exists(settingsFile));

            LinuxSettings loaded = svc.LoadSettings();
            Assert.Equal(100, loaded.CpuCapPercent);
            Assert.Equal(95, loaded.AutoCoolTempC);
            Assert.Equal("#00FF9D", loaded.ThemeAccentHex);

            svc.SaveSettings(new LinuxSettings(CpuCapPercent: 10, AutoCoolGuard: false, AutoCoolTempC: 30, ThemeAccentHex: "#00E5FF"));
            LinuxSettings clampedLow = svc.LoadSettings();
            Assert.Equal(50, clampedLow.CpuCapPercent);
            Assert.Equal(65, clampedLow.AutoCoolTempC);
            Assert.False(clampedLow.AutoCoolGuard);
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void LinuxSystemService_KillProcess_RefusesProtectedInitAndSelfPids()
    {
        var service = new LinuxSystemService();

        string initResult = service.KillProcess(1);
        Assert.Contains("Refused", initResult);
        Assert.Contains("protected", initResult);

        string selfResult = service.KillProcess(Environment.ProcessId);
        Assert.Contains("Refused", selfResult);
        Assert.Contains("protected", selfResult);
    }

    [Fact]
    public async Task Cycle343_AtomicSettingsHexSanitizationAndInvalidPingHostGuard_WorkEndToEnd()
    {
        var stub = new StubLinuxSystemService();
        var vm = new MainViewModel(stub, startTimer: false);
        vm.SwitchAccentCommand.Execute("#FF2A85");
        Assert.Equal("#FF2A85", vm.AccentHex);
        vm.SwitchAccentCommand.Execute("not-a-hex;rm -rf");
        Assert.Equal("#FF2A85", vm.AccentHex);

        string tempDir = Path.Combine(Path.GetTempPath(), $"pcman_linux_c343_{Guid.NewGuid():N}");
        string settingsFile = Path.Combine(tempDir, "settings.json");
        try
        {
            Directory.CreateDirectory(tempDir);
            File.WriteAllText(settingsFile, """{"CpuCapPercent": 120, "AutoCoolTempC": 99, "ThemeAccentHex": "bad-hex"}""");
            var svc = new LinuxSystemService(settingsFile);
            LinuxSettings loaded = svc.LoadSettings();
            Assert.Equal(100, loaded.CpuCapPercent);
            Assert.Equal(95, loaded.AutoCoolTempC);
            Assert.Equal("#00E5FF", loaded.ThemeAccentHex);

            svc.SaveSettings(loaded with { ThemeAccentHex = "#00ff9d" });
            LinuxSettings reloaded = svc.LoadSettings();
            Assert.Equal("#00FF9D", reloaded.ThemeAccentHex);
            Assert.Empty(Directory.GetFiles(tempDir, "*.tmp"));

            Assert.Equal("Invalid ping host.", await svc.PingHostAsync("   "));
            Assert.Equal("Invalid ping host.", await svc.PingHostAsync("-c 1 127.0.0.1"));
            Assert.Equal("Invalid ping host.", await svc.PingHostAsync("127.0.0.1\nid"));
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }

    private sealed class StubLinuxSystemService : ILinuxSystemService
    {
        public string? LastPowerMode { get; private set; }
        public int? LastCpuCap { get; private set; }
        public int? LastKilledPid { get; private set; }
        public LinuxSettings? SavedSettings { get; private set; }

        public Task<LinuxSnapshot> GetSnapshotAsync()
            => Task.FromResult(new LinuxSnapshot(
                "Ubuntu 24.04.1 LTS", "6.8.0", false,
                "Ryzen 7", 35.0, 82.5, 4100, 1900,
                "RTX 4060", 25.0, 62.0, 2048, 8192,
                10.0, 16.0, 62.5, "85% (Discharging)", 85));

        public Task<string> ApplyPowerModeAsync(string mode)
        {
            LastPowerMode = mode;
            return Task.FromResult($"Applied '{mode}'");
        }

        public Task<string> SetCpuFrequencyCapPercentAsync(int percent)
        {
            LastCpuCap = percent;
            return Task.FromResult($"Capped to {percent}%");
        }

        public Task<string> CleanRamAndCachesAsync() => Task.FromResult("Cleaned 4 files");

        public Task<IReadOnlyList<LinuxProcessItem>> GetTopProcessesAsync(int maxCount = 20)
            => Task.FromResult<IReadOnlyList<LinuxProcessItem>>([new LinuxProcessItem(9001, "firefox", 420.5)]);

        public string KillProcess(int pid)
        {
            LastKilledPid = pid;
            return $"Terminated PID {pid}";
        }

        public IReadOnlyList<LinuxGameItem> ScanGames()
            => [new LinuxGameItem("Counter-Strike 2", "Steam", "/games/cs2", "steam://rungameid/730")];

        public void LaunchGame(LinuxGameItem game) { }

        public IReadOnlyList<LinuxDriveItem> GetDrives()
            => [new LinuxDriveItem("/", 120.0, 500.0, 24.0)];

        public Task<string> PingHostAsync(string host) => Task.FromResult($"{host}: 12 ms");

        public string ScanLinuxErrorLogs() => "sanitized log output";

        public Task<IReadOnlyList<LinuxDnsBenchmarkItem>> RunDnsBenchmarkAsync()
            => Task.FromResult<IReadOnlyList<LinuxDnsBenchmarkItem>>([
                new LinuxDnsBenchmarkItem("Cloudflare", "1.1.1.1", 11.4, true),
                new LinuxDnsBenchmarkItem("Google DNS", "8.8.8.8", 18.2, true)
            ]);

        public IReadOnlyList<LinuxSecurityCheckItem> RunLinuxSecurityAudit()
            => [
                new LinuxSecurityCheckItem("Firewall", "Active", true),
                new LinuxSecurityCheckItem("OpenSSH", "Running", false)
            ];

        public Task<string> ExportLinuxMarkdownAuditAsync(LinuxSnapshot snap)
            => Task.FromResult("/tmp/audit.md");

        public LinuxSettings LoadSettings() => SavedSettings ?? new LinuxSettings();

        public void SaveSettings(LinuxSettings settings) => SavedSettings = settings;
    }
}
