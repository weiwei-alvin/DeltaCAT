using DeltaCAT.Domain;

namespace DeltaCAT.Application;

public sealed class ApplyPatchPlanUseCase(
    IFileHasher hasher,
    IDocxSafetyInspector safetyInspector,
    IDocxPatcher patcher)
{
    public PatchExecutionResult Execute(PatchPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);

        if (string.IsNullOrWhiteSpace(plan.SourceDocxPath) || !File.Exists(plan.SourceDocxPath))
        {
            return Blocked(plan, string.Empty, string.Empty, [BlockReason.FileNotFound], [$"Source DOCX not found: {plan.SourceDocxPath}"]);
        }

        if (string.IsNullOrWhiteSpace(plan.OutputDocxPath))
        {
            return Blocked(plan, string.Empty, string.Empty, [BlockReason.IoError], ["Output DOCX path is required."]);
        }

        string sourceFull = Path.GetFullPath(plan.SourceDocxPath);
        string outputFull = Path.GetFullPath(plan.OutputDocxPath);

        if (string.Equals(sourceFull, outputFull, StringComparison.OrdinalIgnoreCase))
        {
            string sha = hasher.ComputeSha256(sourceFull);
            return Blocked(plan, sha, sha, [BlockReason.OutputOverwriteForbidden], ["Output path must never overwrite the source DOCX."]);
        }

        FileIntegritySnapshot preSnap = hasher.CaptureSnapshot(sourceFull);
        var preReplacementImages = new Dictionary<string, FileIntegritySnapshot>(StringComparer.OrdinalIgnoreCase);
        foreach (ReplaceImagePatch img in plan.ReplaceImagePatches)
        {
            if (!string.IsNullOrWhiteSpace(img.ReplacementImagePath) && File.Exists(img.ReplacementImagePath))
            {
                string fullImg = Path.GetFullPath(img.ReplacementImagePath);
                preReplacementImages[fullImg] = hasher.CaptureSnapshot(fullImg);
            }
        }

        SafetyValidationResult safety = safetyInspector.Inspect(sourceFull);
        if (!safety.IsSafe)
        {
            FileIntegritySnapshot postBlocked = hasher.CaptureSnapshot(sourceFull);
            return Blocked(plan, preSnap.Sha256, postBlocked.Sha256, safety.BlockReasons, safety.Details);
        }

        PatchExecutionResult result = patcher.ApplyPatches(plan with
        {
            SourceDocxPath = sourceFull,
            OutputDocxPath = outputFull
        });

        FileIntegritySnapshot postSnap = hasher.CaptureSnapshot(sourceFull);
        bool replacementImageMutated = preReplacementImages.Any(kv =>
        {
            if (!File.Exists(kv.Key)) return true;
            FileIntegritySnapshot postImg = hasher.CaptureSnapshot(kv.Key);
            return !string.Equals(kv.Value.Sha256, postImg.Sha256, StringComparison.Ordinal) ||
                   kv.Value.LastWriteTimeUtc != postImg.LastWriteTimeUtc;
        });

        if (!string.Equals(preSnap.Sha256, postSnap.Sha256, StringComparison.Ordinal) ||
            preSnap.LastWriteTimeUtc != postSnap.LastWriteTimeUtc ||
            replacementImageMutated)
        {
            if (File.Exists(outputFull))
            {
                try { File.Delete(outputFull); } catch { }
            }
            return Blocked(
                plan,
                preSnap.Sha256,
                postSnap.Sha256,
                [BlockReason.SourceHashDrift],
                [$"Source DOCX mutated during patching: pre={preSnap.Sha256}, post={postSnap.Sha256}."]);
        }

        return result with
        {
            SourcePreSha256 = preSnap.Sha256,
            SourcePostSha256 = postSnap.Sha256
        };
    }

    private static PatchExecutionResult Blocked(
        PatchPlan plan,
        string preSha,
        string postSha,
        IReadOnlyList<BlockReason> reasons,
        IReadOnlyList<string> errors) =>
        new(
            Succeeded: false,
            Status: "BLOCKED",
            SourceDocxPath: plan.SourceDocxPath,
            SourcePreSha256: preSha,
            SourcePostSha256: postSha,
            OutputDocxPath: null,
            OutputSha256: null,
            AnyTargetXmlModified: false,
            ItemOutcomes: [],
            PartHashes: [],
            BaselineSdkErrors: [],
            PostPatchSdkErrors: [],
            NewSdkErrors: [],
            BlockReasons: reasons.Distinct().ToArray(),
            Errors: errors.Distinct().ToArray());
}
