namespace DeltaCAT.Domain;

public enum EnvironmentStatus
{
    Ready,
    Blocked
}

public sealed record EnvironmentSnapshot(
    EnvironmentStatus Status,
    DateTimeOffset CheckedAtUtc,
    bool IsWindows,
    string OsCaption,
    string OsVersion,
    string OsArchitecture,
    bool DotNetSdkAvailable,
    string? DotNetSdkVersion,
    string? DotNetSdkPath,
    bool WordAvailable,
    string? WordPath,
    string? WordVersion,
    IReadOnlyList<string> BlockingReasons);
