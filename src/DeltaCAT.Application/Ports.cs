using DeltaCAT.Domain;

namespace DeltaCAT.Application;

public sealed record FileIntegritySnapshot(
    string Sha256,
    long ByteSize,
    DateTime LastWriteTimeUtc);

public interface IFileHasher
{
    string ComputeSha256(string filePath);
    FileIntegritySnapshot CaptureSnapshot(string filePath);
}

public interface IDocxSafetyInspector
{
    SafetyValidationResult Inspect(string filePath);
}

public interface IDocxInventoryReader
{
    DocxStructureInventory ReadInventory(string filePath);
}

public interface IRevisionProjector
{
    RevisionProjectionResult ProjectRevisions(string filePath);
}

public interface IDocxPatcher
{
    PatchExecutionResult ApplyPatches(PatchPlan plan);
}

public interface ITableInventoryReader
{
    DocxTableInventoryReport ReadTables(string filePath);
}

public interface IImageInventoryReader
{
    DocxImageInventoryReport ReadImages(string filePath);
}

public sealed record AuditEventRecord(
    Guid Id,
    Guid ProjectId,
    Guid EntityId,
    string Action,
    string Actor,
    DateTimeOffset TimeUtc,
    string? BeforeHash,
    string? AfterHash);

public sealed record ProjectPersistencePaths(
    string ManifestPath,
    string DatabasePath);

public interface IProjectRepository
{
    ProjectPersistencePaths SaveProject(ProjectManifest manifest, Guid batchId);
    ProjectManifest? LoadManifest(string workspacePath);
    IReadOnlyList<AuditEventRecord> GetAuditEvents(string workspacePath, Guid projectId);
}

public interface IEnvironmentProbe
{
    EnvironmentSnapshot Probe();
}
