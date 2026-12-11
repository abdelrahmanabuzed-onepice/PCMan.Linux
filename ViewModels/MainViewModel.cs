using System.Collections.ObjectModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PCMan.Linux.Helpers;
using PCMan.Linux.Interfaces;
using PCMan.Linux.Models;
using PCMan.Linux.Services;

namespace PCMan.Linux.ViewModels;

public partial class MainViewModel : ObservableObject
{
    private readonly ILinuxSystemService _service;
    private readonly DispatcherTimer? _timer;

    [ObservableProperty] private string _distroBanner = "Detecting Linux distribution...";
    [ObservableProperty] private int _healthScore = 100;
    [ObservableProperty] private string _statusMessage = "Cryo Linux Engine Ready.";

    [ObservableProperty] private string _cpuName = "CPU";
    [ObservableProperty] private double _cpuLoad;
    [ObservableProperty] private string _cpuTemp = "-- °C";
    [ObservableProperty] private string _cpuClock = "-- MHz";
    [ObservableProperty] private string _cpuFan = "Auto (EC)";

    [ObservableProperty] private string _gpuName = "GPU";
    [ObservableProperty] private double _gpuLoad;
    [ObservableProperty] private string _gpuVram = "-- / -- MB";

    [ObservableProperty] private double _ramLoad;
    [ObservableProperty] private string _ramUsage = "-- / -- GB";
    [ObservableProperty] private string _batterySummary = "--";

    [ObservableProperty] private int _cpuCapPercent = 85;
    [ObservableProperty] private string _accentHex = "#00E5FF";
    [ObservableProperty] private string _dnsSummary = "Click DNS Benchmark";
    [ObservableProperty] private string _securitySummary = "Click Security Audit";
    [ObservableProperty] private string _pingResult = "Click Ping Test";
    [ObservableProperty] private string _scannedLogs = "Click Scan Logs to read journalctl / dmesg errors for any AI.";

    public ObservableCollection<LinuxProcessItem> TopProcesses { get; } = new();
    public ObservableCollection<LinuxGameItem> Games { get; } = new();
    public ObservableCollection<LinuxDriveItem> Drives { get; } = new();
    public ObservableCollection<LinuxDnsBenchmarkItem> DnsBenchmarks { get; } = new();
    public ObservableCollection<LinuxSecurityCheckItem> SecurityChecks { get; } = new();

    public MainViewModel() : this(new LinuxSystemService(), startTimer: true)
    {
    }

    public MainViewModel(ILinuxSystemService service, bool startTimer = true)
    {
        _service = service;
        if (startTimer)
        {
            _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
            _timer.Tick += async (_, _) => await RefreshTelemetryAsync();
            _timer.Start();
            _ = RefreshAllAsync();
        }
    }

    [RelayCommand]
    private async Task RefreshAllAsync()
    {
        await RefreshTelemetryAsync();

        var procs = await _service.GetTopProcessesAsync(15);
        TopProcesses.Clear();
        foreach (var p in procs) TopProcesses.Add(p);

        Games.Clear();
        foreach (var g in _service.ScanGames()) Games.Add(g);

        Drives.Clear();
        foreach (var d in _service.GetDrives()) Drives.Add(d);
    }

    [RelayCommand]
    private async Task RefreshTelemetryAsync()
    {
        LinuxSnapshot s = await _service.GetSnapshotAsync();
        DistroBanner = $"{s.DistroName} • {(s.IsRoot ? "Root" : "User (pkexec ready)")} • Battery: {s.BatterySummary}";
        HealthScore = s.HealthScore;

        CpuName = s.CpuName;
        CpuLoad = s.CpuLoadPercent;
        CpuTemp = LinuxTelemetryHelper.FormatTemperature(s.CpuTempCelsius);
        CpuClock = LinuxTelemetryHelper.FormatClockMhz(s.CpuClockMhz);
        CpuFan = LinuxTelemetryHelper.FormatFanRpm(s.CpuFanRpm);

        GpuName = s.GpuName;
        GpuLoad = s.GpuLoadPercent;
        GpuVram = LinuxTelemetryHelper.FormatVram(s.GpuVramUsedMb, s.GpuVramTotalMb);

        RamLoad = s.RamLoadPercent;
        RamUsage = LinuxTelemetryHelper.FormatRamUsage(s.RamUsedGb, s.RamTotalGb);
        BatterySummary = s.BatterySummary;
    }

    [RelayCommand]
    private async Task SilentCoolAsync()
    {
        string p = await _service.ApplyPowerModeAsync("power-saver");
        string c = await _service.SetCpuFrequencyCapPercentAsync(85);
        string m = await _service.CleanRamAndCachesAsync();
        StatusMessage = $"{p} | {c} | {m}";
    }

    [RelayCommand]
    private async Task GamingModeAsync()
    {
        string p = await _service.ApplyPowerModeAsync("performance");
        string c = await _service.SetCpuFrequencyCapPercentAsync(100);
        StatusMessage = $"{p} | {c}";
    }

    [RelayCommand]
    private async Task ApplyCpuCapAsync()
    {
        StatusMessage = await _service.SetCpuFrequencyCapPercentAsync(CpuCapPercent);
    }

    [RelayCommand]
    private async Task CleanCacheAsync()
    {
        StatusMessage = await _service.CleanRamAndCachesAsync();
        await RefreshAllAsync();
    }

    [RelayCommand]
    private async Task KillProcessAsync(LinuxProcessItem? item)
    {
        if (item is null) return;
        StatusMessage = _service.KillProcess(item.Pid);
        await RefreshAllAsync();
    }

    [RelayCommand]
    private void LaunchGame(LinuxGameItem? game)
    {
        if (game is null) return;
        _service.LaunchGame(game);
        StatusMessage = $"Launched {game.Title}.";
    }

    [RelayCommand]
    private async Task PingTestAsync()
    {
        string p1 = await _service.PingHostAsync("1.1.1.1");
        string p2 = await _service.PingHostAsync("8.8.8.8");
        PingResult = $"{p1}  |  {p2}";
    }

    [RelayCommand]
    private void ScanLogs()
    {
        ScannedLogs = _service.ScanLinuxErrorLogs();
        StatusMessage = "Scanned Linux journalctl / dmesg error logs.";
    }

    [RelayCommand]
    private async Task RunDnsBenchmarkAsync()
    {
        var list = await _service.RunDnsBenchmarkAsync();
        DnsBenchmarks.Clear();
        foreach (var item in list) DnsBenchmarks.Add(item);
        var best = list.FirstOrDefault(x => x.Reachable);
        DnsSummary = best is not null ? $"Fastest: {best.Provider} ({best.Ip}) {best.AvgMs} ms" : "DNS benchmark unavailable";
        StatusMessage = DnsSummary;
    }

    [RelayCommand]
    private void RunSecurityAudit()
    {
        var checks = _service.RunLinuxSecurityAudit();
        SecurityChecks.Clear();
        foreach (var c in checks) SecurityChecks.Add(c);
        int ok = checks.Count(c => c.IsHealthy);
        SecuritySummary = $"Linux Security: {ok}/{checks.Count} healthy";
        StatusMessage = SecuritySummary;
    }

    [RelayCommand]
    private async Task ExportAuditMarkdownAsync()
    {
        try
        {
            LinuxSnapshot snap = await _service.GetSnapshotAsync();
            string path = await _service.ExportLinuxMarkdownAuditAsync(snap);
            StatusMessage = string.IsNullOrWhiteSpace(path)
                ? "Export unavailable."
                : LinuxTelemetryHelper.SanitizeLinuxLogs($"Exported Linux Audit: {path}", maxLines: 1);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            StatusMessage = LinuxTelemetryHelper.SanitizeLinuxLogs($"Export blocked: {ex.Message}", maxLines: 1);
        }
    }

    [RelayCommand]
    private void SwitchAccent(string? hex)
    {
        if (string.IsNullOrWhiteSpace(hex)) return;
        string safeHex = LinuxTelemetryHelper.SanitizeAccentHex(hex, AccentHex);
        AccentHex = safeHex;
        var current = _service.LoadSettings();
        _service.SaveSettings(current with { CpuCapPercent = CpuCapPercent, ThemeAccentHex = safeHex });
        StatusMessage = $"Accent switched to {safeHex} and saved.";
    }
}
