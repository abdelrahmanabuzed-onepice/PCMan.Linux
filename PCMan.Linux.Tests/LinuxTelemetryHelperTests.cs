using PCMan.Linux.Helpers;
using PCMan.Linux.Models;
using Xunit;

namespace PCMan.Linux.Tests;

public sealed class LinuxTelemetryHelperTests
{
    [Theory]
    [InlineData(55.0, 40.0, 100)]
    [InlineData(75.0, 85.0, 100)]
    [InlineData(85.0, 50.0, 85)]   // tempPenalty = (85-75)*1.5 = 15
    [InlineData(105.0, 50.0, 65)]  // tempPenalty capped at 35
    [InlineData(50.0, 95.0, 80)]   // ramPenalty = (95-85)*2.0 = 20
    [InlineData(110.0, 100.0, 35)] // 100 - 35 - 30 = 35
    [InlineData(double.NaN, double.NaN, 100)]
    [InlineData(-5.0, -10.0, 100)]
    public void ComputeHealthScore_ReturnsExpectedClampedScore(double tempC, double ramPct, int expected)
    {
        Assert.Equal(expected, LinuxTelemetryHelper.ComputeHealthScore(tempC, ramPct));
    }

    [Theory]
    [InlineData(0.0, "COOL")]
    [InlineData(64.9, "COOL")]
    [InlineData(65.0, "WARM")]
    [InlineData(79.9, "WARM")]
    [InlineData(80.0, "HOT")]
    [InlineData(double.NaN, "COOL")]
    public void ClassifyThermalStatus_ClassifiesBoundaries(double tempC, string expected)
    {
        Assert.Equal(expected, LinuxTelemetryHelper.ClassifyThermalStatus(tempC));
    }

    [Fact]
    public void FormattingHelpers_FormatValuesAndFallbacksCleanly()
    {
        Assert.Equal("N/A", LinuxTelemetryHelper.FormatTemperature(0));
        Assert.Equal("71.3 °C", LinuxTelemetryHelper.FormatTemperature(71.3));

        Assert.Equal("N/A", LinuxTelemetryHelper.FormatClockMhz(0));
        Assert.Equal("3600 MHz", LinuxTelemetryHelper.FormatClockMhz(3600));

        Assert.Equal("Auto (EC)", LinuxTelemetryHelper.FormatFanRpm(0));
        Assert.Equal("1950 RPM", LinuxTelemetryHelper.FormatFanRpm(1950));

        Assert.Equal("Shared", LinuxTelemetryHelper.FormatVram(0, 0));
        Assert.Equal("1024 / 8192 MB", LinuxTelemetryHelper.FormatVram(1024, 8192));

        Assert.Equal("0.0 / 0.0 GB", LinuxTelemetryHelper.FormatRamUsage(0, 0));
        Assert.Equal("7.5 / 16.0 GB", LinuxTelemetryHelper.FormatRamUsage(7.5, 16.0));
    }

    [Fact]
    public void ParseOsReleaseAndCpuInfo_ExtractDistroAndModelName()
    {
        string[] osRelease =
        [
            "NAME=\"Ubuntu\"",
            "PRETTY_NAME=\"Ubuntu 24.04.1 LTS\"",
            "ID=ubuntu"
        ];
        Assert.Equal("Ubuntu 24.04.1 LTS", LinuxTelemetryHelper.ParseOsReleasePrettyName(osRelease));
        Assert.Equal("Linux", LinuxTelemetryHelper.ParseOsReleasePrettyName(Array.Empty<string>()));

        string[] cpuInfo =
        [
            "processor\t: 0",
            "vendor_id\t: AuthenticAMD",
            "model name\t: AMD Ryzen 7 7840U w/ Radeon 780M Graphics"
        ];
        Assert.Equal("AMD Ryzen 7 7840U w/ Radeon 780M Graphics", LinuxTelemetryHelper.ParseCpuModelName(cpuInfo));
        Assert.Equal("Linux Processor", LinuxTelemetryHelper.ParseCpuModelName(null));
    }

    [Fact]
    public void ParseProcStatCpuLoad_ComputesDeltaAcrossTwoSamples()
    {
        long prevIdle = 0, prevTotal = 0;
        double first = LinuxTelemetryHelper.ParseProcStatCpuLoad("cpu  1000 0 200 8800 0", ref prevIdle, ref prevTotal);
        Assert.Equal(12.0, first); // (1000+200)/10000 = 12%

        // Second tick: +200 user, +50 sys, +750 idle (total +1000 -> 25% busy)
        double second = LinuxTelemetryHelper.ParseProcStatCpuLoad("cpu  1200 0 250 9550 0", ref prevIdle, ref prevTotal);
        Assert.Equal(25.0, second);
    }

    [Fact]
    public void ParseProcMemInfo_ComputesUsedTotalAndPercent()
    {
        string[] meminfo =
        [
            "MemTotal:       16777216 kB", // 16.0 GB
            "MemFree:         2097152 kB",
            "MemAvailable:    8388608 kB"  // 8.0 GB available -> 8.0 GB used -> 50%
        ];

        var (used, total, pct) = LinuxTelemetryHelper.ParseProcMemInfo(meminfo);
        Assert.Equal(8.0, used);
        Assert.Equal(16.0, total);
        Assert.Equal(50.0, pct);

        Assert.Equal((0, 0, 0), LinuxTelemetryHelper.ParseProcMemInfo(Array.Empty<string>()));
    }

    [Fact]
    public void ParseNvidiaSmiCsv_ExtractsGpuMetrics()
    {
        string sample = "NVIDIA GeForce RTX 4060 Laptop GPU, 42, 64, 1850, 8188\n";
        var parsed = LinuxTelemetryHelper.ParseNvidiaSmiCsv(sample);

        Assert.NotNull(parsed);
        Assert.Equal("NVIDIA GeForce RTX 4060 Laptop GPU", parsed!.Value.Name);
        Assert.Equal(42, parsed.Value.Load);
        Assert.Equal(64, parsed.Value.Temp);
        Assert.Equal(1850, parsed.Value.VramUsedMb);
        Assert.Equal(8188, parsed.Value.VramTotalMb);

        Assert.Null(LinuxTelemetryHelper.ParseNvidiaSmiCsv("invalid"));
    }

    [Fact]
    public void ParseSteamAppManifest_ParsesGameAndSkipsProton()
    {
        const string gameAcf = """
            "AppState"
            {
                "appid"     "1091500"
                "name"      "Cyberpunk 2077"
                "installdir" "Cyberpunk 2077"
            }
            """;

        LinuxGameItem? item = LinuxTelemetryHelper.ParseSteamAppManifest(gameAcf, "/home/user/.steam/steam/steamapps");
        Assert.NotNull(item);
        Assert.Equal("Cyberpunk 2077", item!.Title);
        Assert.Equal("steam://rungameid/1091500", item.LaunchUri);

        const string protonAcf = """
            "AppState"
            {
                "appid"     "1493710"
                "name"      "Proton Experimental"
                "installdir" "Proton - Experimental"
            }
            """;
        Assert.Null(LinuxTelemetryHelper.ParseSteamAppManifest(protonAcf, "/home/user/.steam/steam/steamapps"));
    }

    [Fact]
    public void SanitizeLinuxLogs_RedactsHomePathsTokensAndPublicIpsAndCapsLines()
    {
        string raw = string.Join('\n', new[]
        {
            "line 1 old",
            "line 2 user=/home/nuns/.config/secret.json https://admin:Secret99@198.51.100.77/hook",
            "line 3 Kernel 6.8.0.45 Authorization: Bearer abcdef123456 --api-key mykey99 password=pass! 198.51.100.77 127.0.0.1"
        });

        string sanitized = LinuxTelemetryHelper.SanitizeLinuxLogs(raw, maxLines: 2);

        Assert.DoesNotContain("line 1 old", sanitized);
        Assert.Contains("/home/<USER>/.config/secret.json", sanitized);
        Assert.DoesNotContain("nuns", sanitized);
        Assert.DoesNotContain("admin:Secret99", sanitized);
        Assert.Contains("https://[REDACTED]@[REDACTED-IP]/hook", sanitized);
        Assert.Contains("Kernel 6.8.0.45", sanitized);
        Assert.Contains("Bearer [REDACTED]", sanitized);
        Assert.Contains("--api-key [REDACTED]", sanitized);
        Assert.Contains("password=[REDACTED]", sanitized);
        Assert.Contains("[REDACTED-IP]", sanitized);
        Assert.DoesNotContain("198.51.100.77", sanitized);
        Assert.Contains("127.0.0.1", sanitized);
    }

    [Fact]
    public void ParseProcCpuInfoAverageClockMhz_And_ParseHwmonMillidegrees_HandleMalformedInput()
    {
        string[] cpuInfo =
        [
            "processor\t: 0",
            "cpu MHz\t\t: 3200.000",
            "cpu MHz malformed without colon",
            "cpu MHz\t\t: 3600.000"
        ];
        Assert.Equal(3400, LinuxTelemetryHelper.ParseProcCpuInfoAverageClockMhz(cpuInfo));
        Assert.Equal(0, LinuxTelemetryHelper.ParseProcCpuInfoAverageClockMhz(null));

        Assert.Equal(54.32, LinuxTelemetryHelper.ParseHwmonMillidegreesCelsius("54320\n"));
        Assert.Null(LinuxTelemetryHelper.ParseHwmonMillidegreesCelsius("5000"));
        Assert.Null(LinuxTelemetryHelper.ParseHwmonMillidegreesCelsius("150000"));
        Assert.Null(LinuxTelemetryHelper.ParseHwmonMillidegreesCelsius("not-a-number"));
    }

    [Theory]
    [InlineData(1, 5000, true)]
    [InlineData(2, 5000, true)]
    [InlineData(5000, 5000, true)]
    [InlineData(5001, 5000, false)]
    public void IsProtectedPid_ProtectsKernelAndSelf(int pid, int selfPid, bool expected)
    {
        Assert.Equal(expected, LinuxTelemetryHelper.IsProtectedPid(pid, selfPid));
    }

    [Fact]
    public void DriveAndPowerHelpers_WorkDeterministically()
    {
        Assert.True(LinuxTelemetryHelper.ShouldSkipMountPoint("/snap/core22/123"));
        Assert.True(LinuxTelemetryHelper.ShouldSkipMountPoint("/boot/efi"));
        Assert.False(LinuxTelemetryHelper.ShouldSkipMountPoint("/"));

        long gb = 1024L * 1024L * 1024L;
        LinuxDriveItem drive = LinuxTelemetryHelper.ComputeDriveItem("/", 100 * gb, 25 * gb);
        Assert.Equal(75.0, drive.UsedGb);
        Assert.Equal(100.0, drive.TotalGb);
        Assert.Equal(75.0, drive.UsedPercent);

        Assert.Equal(50, LinuxTelemetryHelper.ClampCpuCapPercent(10));
        Assert.Equal(100, LinuxTelemetryHelper.ClampCpuCapPercent(150));
        Assert.Equal("powersave", LinuxTelemetryHelper.MapPowerModeToTunedProfile("power-saver"));
        Assert.Equal("performance", LinuxTelemetryHelper.MapPowerModeToEpp("performance"));
    }
}
