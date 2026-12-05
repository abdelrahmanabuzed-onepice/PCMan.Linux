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

    private sealed class StubLinuxSystemService : ILinuxSystemService
    {
        public string? LastPowerMode { get; private set; }
        public int? LastCpuCap { get; private set; }
        public int? LastKilledPid { get; private set; }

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
    }
}
