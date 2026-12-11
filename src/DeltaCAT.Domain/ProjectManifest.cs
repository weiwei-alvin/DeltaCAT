namespace DeltaCAT.Domain;

public sealed record ProjectManifest(
    Guid ProjectId,
    string Name,
    string Locale,
    string WorkspacePath,
    OfflinePolicy OfflinePolicy,
    DateTimeOffset CreatedAtUtc,
    IReadOnlyList<SourceVersion> Sources,
    bool LoweredAlignmentConfidence = false,
    IReadOnlyList<string>? Warnings = null)
{
    public IReadOnlyList<string> Warnings { get; init; } = Warnings ?? [];
}
