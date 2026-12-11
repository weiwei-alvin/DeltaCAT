using DeltaCAT.Domain;

namespace DeltaCAT.Application;

public sealed class EnvironmentCheckService(IEnvironmentProbe probe)
{
    public EnvironmentSnapshot Execute()
    {
        EnvironmentSnapshot raw = probe.Probe();
        var reasons = new List<string>(raw.BlockingReasons);

        if (!raw.IsWindows)
        {
            AddReasonIfMissing(reasons, "Windows host is required for native Microsoft Word verification.");
        }

        if (!raw.DotNetSdkAvailable || string.IsNullOrWhiteSpace(raw.DotNetSdkVersion))
        {
            AddReasonIfMissing(reasons, ".NET SDK prerequisite is missing or unavailable.");
        }

        if (!raw.WordAvailable || string.IsNullOrWhiteSpace(raw.WordPath) || string.IsNullOrWhiteSpace(raw.WordVersion))
        {
            AddReasonIfMissing(reasons, "Microsoft Word (WINWORD.EXE) prerequisite is missing.");
        }

        var status = reasons.Count > 0 ? EnvironmentStatus.Blocked : EnvironmentStatus.Ready;
        return raw with
        {
            Status = status,
            BlockingReasons = reasons
        };
    }

    private static void AddReasonIfMissing(List<string> reasons, string message)
    {
        if (!reasons.Any(r => string.Equals(r, message, StringComparison.OrdinalIgnoreCase)))
        {
            reasons.Add(message);
        }
    }
}
