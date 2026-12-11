using DeltaCAT.Domain;

namespace DeltaCAT.Application;

public sealed record DocxInspectionOutcome(
    bool Succeeded,
    string Status,
    DocxStructureInventory? Inventory,
    RevisionProjectionResult? Projection,
    string PreSha256,
    string PostSha256,
    IReadOnlyList<BlockReason> BlockReasons,
    IReadOnlyList<string> Errors);

public sealed class InspectDocxUseCase(
    IFileHasher hasher,
    IDocxSafetyInspector safetyInspector,
    IDocxInventoryReader inventoryReader,
    IRevisionProjector revisionProjector)
{
    public DocxInspectionOutcome Execute(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
        {
            return new DocxInspectionOutcome(
                Succeeded: false,
                Status: "BLOCKED",
                Inventory: null,
                Projection: null,
                PreSha256: string.Empty,
                PostSha256: string.Empty,
                BlockReasons: [BlockReason.FileNotFound],
                Errors: [$"File not found: {filePath}"]);
        }

        string fullPath = Path.GetFullPath(filePath);
        FileIntegritySnapshot preSnap = hasher.CaptureSnapshot(fullPath);

        SafetyValidationResult safety = safetyInspector.Inspect(fullPath);
        if (!safety.IsSafe)
        {
            FileIntegritySnapshot postBlockedSnap = hasher.CaptureSnapshot(fullPath);
            return new DocxInspectionOutcome(
                Succeeded: false,
                Status: "BLOCKED",
                Inventory: null,
                Projection: null,
                PreSha256: preSnap.Sha256,
                PostSha256: postBlockedSnap.Sha256,
                BlockReasons: safety.BlockReasons,
                Errors: safety.Details);
        }

        DocxStructureInventory inventory = inventoryReader.ReadInventory(fullPath);
        RevisionProjectionResult projection = revisionProjector.ProjectRevisions(fullPath);

        FileIntegritySnapshot postSnap = hasher.CaptureSnapshot(fullPath);
        if (!string.Equals(preSnap.Sha256, postSnap.Sha256, StringComparison.Ordinal) ||
            preSnap.LastWriteTimeUtc != postSnap.LastWriteTimeUtc)
        {
            return new DocxInspectionOutcome(
                Succeeded: false,
                Status: "BLOCKED",
                Inventory: null,
                Projection: null,
                PreSha256: preSnap.Sha256,
                PostSha256: postSnap.Sha256,
                BlockReasons: [BlockReason.SourceHashDrift],
                Errors: [$"Input file mutated during inspection: pre={preSnap.Sha256}, post={postSnap.Sha256}."]);
        }

        return new DocxInspectionOutcome(
            Succeeded: true,
            Status: "PASS",
            Inventory: inventory,
            Projection: projection,
            PreSha256: preSnap.Sha256,
            PostSha256: postSnap.Sha256,
            BlockReasons: [],
            Errors: []);
    }
}
