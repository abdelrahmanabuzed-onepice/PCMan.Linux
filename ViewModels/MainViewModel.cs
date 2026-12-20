using System.Collections.ObjectModel;
using Avalonia.Media;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PCMan.Linux.Helpers;
using PCMan.Linux.Interfaces;
using PCMan.Linux.Models;
using PCMan.Linux.Services;

namespace PCMan.Linux.ViewModels;

public partial class MainViewModel : ObservableObject, IDisposable
{
    private const double ThermalGuardReleaseHysteresisCelsius = 6.0;
    private readonly ILinuxSystemService _service;
    private readonly DispatcherTimer? _timer;
    private bool _isRefreshing;
    private bool _autoCoolTriggered;
    private bool _disposed;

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
    [ObservableProperty] private string _gpuTemp = "N/A";
    [ObservableProperty] private string _gpuVram = "-- / -- MB";

    [ObservableProperty] private double _ramLoad;
    [ObservableProperty] private string _ramUsage = "-- / -- GB";
    [ObservableProperty] private string _batterySummary = "--";

    [ObservableProperty] private int _cpuCapPercent = 85;
    [ObservableProperty] private bool _autoCoolGuardEnabled = true;
    [ObservableProperty] private double _autoCoolThresholdCelsius = 82.0;
    [ObservableProperty] private string _accentHex = "#00E5FF";
    [ObservableProperty] private IBrush _accentBrush = new SolidColorBrush(Color.Parse("#00E5FF"));
    [ObservableProperty] private string _dnsSummary = "Click DNS Ping (ICMP)";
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

        LinuxSettings saved = _service.LoadSettings();
        CpuCapPercent = LinuxTelemetryHelper.ClampCpuCapPercent(saved.CpuCapPercent);
        AutoCoolGuardEnabled = saved.AutoCoolGuard;
        AutoCoolThresholdCelsius = Math.Clamp(saved.AutoCoolTempC, 65.0, 95.0);
        AccentHex = LinuxTelemetryHelper.SanitizeAccentHex(saved.ThemeAccentHex);
        AccentBrush = new SolidColorBrush(Color.Parse(AccentHex));

        if (startTimer)
        {
            _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
            _timer.Tick += OnPollTimerTick;
            _timer.Start();
            _ = RefreshAllAsync();
        }
    }

    partial void OnAccentHexChanged(string value)
    {
        string safeHex = LinuxTelemetryHelper.SanitizeAccentHex(value);
        if (Color.TryParse(safeHex, out Color color))
        {
            AccentBrush = new SolidColorBrush(color);
        }
    }

    private async void OnPollTimerTick(object? sender, EventArgs e)
    {
        try
        {
            await RefreshTelemetryAsync();
        }
        catch (Exception ex)
        {
            StatusMessage = LinuxTelemetryHelper.SanitizeLinuxLogs($"Telemetry refresh failed: {ex.Message}", maxLines: 1);
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (_timer is not null)
        {
            _timer.Stop();
            _timer.Tick -= OnPollTimerTick;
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
        if (_isRefreshing || _disposed)
        {
            return;
        }

        _isRefreshing = true;
        try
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
            GpuTemp = LinuxTelemetryHelper.FormatTemperature(s.GpuTempCelsius);
            GpuVram = LinuxTelemetryHelper.FormatVram(s.GpuVramUsedMb, s.GpuVramTotalMb);

            RamLoad = s.RamLoadPercent;
            RamUsage = LinuxTelemetryHelper.FormatRamUsage(s.RamUsedGb, s.RamTotalGb);
            BatterySummary = s.BatterySummary;

            double hottestC = Math.Max(s.CpuTempCelsius, s.GpuTempCelsius);
            if (AutoCoolGuardEnabled)
            {
                if (!_autoCoolTriggered && hottestC >= AutoCoolThresholdCelsius)
                {
                    _autoCoolTriggered = true;
                    string capMsg = await _service.SetCpuFrequencyCapPercentAsync(85);
                    StatusMessage = $"Thermal Guard ({hottestC:0.0}°C) -> {capMsg}";
                }
                else if (_autoCoolTriggered && hottestC > 0 && hottestC <= AutoCoolThresholdCelsius - ThermalGuardReleaseHysteresisCelsius)
                {
                    _autoCoolTriggered = false;
                    string relMsg = await _service.SetCpuFrequencyCapPercentAsync(CpuCapPercent);
                    StatusMessage = $"Thermal Guard released ({hottestC:0.0}°C) -> {relMsg}";
                }
            }
            else if (_autoCoolTriggered)
            {
                _autoCoolTriggered = false;
                string relMsg = await _service.SetCpuFrequencyCapPercentAsync(CpuCapPercent);
                StatusMessage = $"Thermal Guard disabled -> {relMsg}";
            }
        }
        finally
        {
            _isRefreshing = false;
        }
    }

    [RelayCommand]
    private async Task SilentCoolAsync()
    {
        string p = await _service.ApplyPowerModeAsync("power-saver");
        string c = await _service.SetCpuFrequencyCapPercentAsync(85);
        StatusMessage = $"{p} | {c}";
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
        int clamped = LinuxTelemetryHelper.ClampCpuCapPercent(CpuCapPercent);
        CpuCapPercent = clamped;
        StatusMessage = await _service.SetCpuFrequencyCapPercentAsync(clamped);
        var current = _service.LoadSettings();
        _service.SaveSettings(current with { CpuCapPercent = clamped, AutoCoolGuard = AutoCoolGuardEnabled, AutoCoolTempC = AutoCoolThresholdCelsius, ThemeAccentHex = AccentHex });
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
        _service.TryLaunchGame(game, out string msg);
        StatusMessage = msg;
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
