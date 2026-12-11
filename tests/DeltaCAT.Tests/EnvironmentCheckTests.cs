using DeltaCAT.Application;
using DeltaCAT.Domain;
using DeltaCAT.Infrastructure;

namespace DeltaCAT.Tests;

public sealed class EnvironmentCheckTests
{
    private sealed class StubEnvironmentProbe(EnvironmentSnapshot snapshot) : IEnvironmentProbe
    {
        public EnvironmentSnapshot Probe() => snapshot;
    }

    [Fact]
    public void EnvCheck_ReturnsBlocked_WhenWordIsMissing()
    {
        var probe = new StubEnvironmentProbe(new EnvironmentSnapshot(
            Status: EnvironmentStatus.Ready,
            CheckedAtUtc: DateTimeOffset.UtcNow,
            IsWindows: true,
            OsCaption: "Microsoft Windows 11",
            OsVersion: "10.0.26300",
            OsArchitecture: "X64",
            DotNetSdkAvailable: true,
            DotNetSdkVersion: "10.0.404",
            DotNetSdkPath: @"C:\Program Files\dotnet\sdk\10.0.404",
            WordAvailable: false,
            WordPath: null,
            WordVersion: null,
            BlockingReasons: []));

        var service = new EnvironmentCheckService(probe);
        EnvironmentSnapshot result = service.Execute();

        Assert.Equal(EnvironmentStatus.Blocked, result.Status);
        Assert.Contains(result.BlockingReasons, r => r.Contains("WINWORD.EXE", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void EnvCheck_ReturnsBlocked_WhenDotNetSdkIsMissing()
    {
        var probe = new StubEnvironmentProbe(new EnvironmentSnapshot(
            Status: EnvironmentStatus.Ready,
            CheckedAtUtc: DateTimeOffset.UtcNow,
            IsWindows: true,
            OsCaption: "Microsoft Windows 11",
            OsVersion: "10.0.26300",
            OsArchitecture: "X64",
            DotNetSdkAvailable: false,
            DotNetSdkVersion: null,
            DotNetSdkPath: null,
            WordAvailable: true,
            WordPath: @"C:\Program Files\Microsoft Office\root\Office16\WINWORD.EXE",
            WordVersion: "16.0.20625.20174",
            BlockingReasons: []));

        var service = new EnvironmentCheckService(probe);
        EnvironmentSnapshot result = service.Execute();

        Assert.Equal(EnvironmentStatus.Blocked, result.Status);
        Assert.Contains(result.BlockingReasons, r => r.Contains(".NET SDK", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void EnvCheck_ReturnsBlocked_WhenNotWindows()
    {
        var probe = new StubEnvironmentProbe(new EnvironmentSnapshot(
            Status: EnvironmentStatus.Ready,
            CheckedAtUtc: DateTimeOffset.UtcNow,
            IsWindows: false,
            OsCaption: "Linux",
            OsVersion: "6.8.0",
            OsArchitecture: "X64",
            DotNetSdkAvailable: true,
            DotNetSdkVersion: "10.0.404",
            DotNetSdkPath: "/usr/share/dotnet",
            WordAvailable: false,
            WordPath: null,
            WordVersion: null,
            BlockingReasons: []));

        var service = new EnvironmentCheckService(probe);
        EnvironmentSnapshot result = service.Execute();

        Assert.Equal(EnvironmentStatus.Blocked, result.Status);
        Assert.Contains(result.BlockingReasons, r => r.Contains("Windows", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void WindowsEnvironmentProbe_ReadsRealHostEnvironment()
    {
        var probe = new WindowsEnvironmentProbe();
        var service = new EnvironmentCheckService(probe);

        EnvironmentSnapshot snapshot = service.Execute();

        Assert.True(snapshot.IsWindows);
        Assert.False(string.IsNullOrWhiteSpace(snapshot.OsCaption));
        Assert.False(string.IsNullOrWhiteSpace(snapshot.OsVersion));
        Assert.True(snapshot.DotNetSdkAvailable);
        Assert.StartsWith("10.0.", snapshot.DotNetSdkVersion, StringComparison.Ordinal);
        Assert.True(snapshot.WordAvailable);
        Assert.False(string.IsNullOrWhiteSpace(snapshot.WordPath));
        Assert.True(File.Exists(snapshot.WordPath));
        Assert.False(string.IsNullOrWhiteSpace(snapshot.WordVersion));
        Assert.Equal(EnvironmentStatus.Ready, snapshot.Status);
        Assert.Empty(snapshot.BlockingReasons);
    }
}
