using DeltaCAT.Domain;

namespace DeltaCAT.Application;

public sealed class TransactionalExportUseCase(
    IFileHasher hasher,
    IDocxSafetyInspector safetyInspector,
    IDocxInventoryReader inventoryReader,
    IRevisionProjector revisionProjector,
    ApplyPatchPlanUseCase applyPatchUseCase,
    ApplyPatchPlanUseCase? trackedApplyPatchUseCase = null)
{
    public TransactionalExportResult Execute(TransactionalExportRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.Plan);

        if (string.IsNullOrWhiteSpace(request.Plan.SourceDocxPath) || !File.Exists(request.Plan.SourceDocxPath))
        {
            return Blocked(
                request.DestinationPath, string.Empty, true, string.Empty, string.Empty,
                [BlockReason.FileNotFound], [$"Source DOCX not found: '{request.Plan.SourceDocxPath}'."]);
        }

        if (string.IsNullOrWhiteSpace(request.DestinationPath))
        {
            return Blocked(
                string.Empty, string.Empty, true, string.Empty, string.Empty,
                [BlockReason.IoError], ["Destination path is required."]);
        }

        string sourceFull = Path.GetFullPath(request.Plan.SourceDocxPath);
        string destFull = Path.GetFullPath(request.DestinationPath);
        string preSha = hasher.ComputeSha256(sourceFull);

        if (string.Equals(sourceFull, destFull, StringComparison.OrdinalIgnoreCase))
        {
            return Blocked(
                destFull, string.Empty, true, preSha, hasher.ComputeSha256(sourceFull),
                [BlockReason.OutputOverwriteForbidden], ["Transactional export cannot overwrite the source DOCX."]);
        }

        if (!string.IsNullOrWhiteSpace(request.ExpectedSourceSha256) &&
            !string.Equals(preSha, request.ExpectedSourceSha256, StringComparison.OrdinalIgnoreCase))
        {
            return Blocked(
                destFull, string.Empty, true, preSha, hasher.ComputeSha256(sourceFull),
                [BlockReason.SourceHashDrift],
                [$"Expected source SHA-256 '{request.ExpectedSourceSha256}' differed from actual '{preSha}'."]);
        }

        // Gate check 1: Refuse delivery if alignment report contains unresolved blocking items.
        if (request.Alignment is not null &&
            (request.Alignment.HasBlockingItems || request.Alignment.GlobalBlockReasons.Count > 0))
        {
            return Blocked(
                destFull, string.Empty, true, preSha, hasher.ComputeSha256(sourceFull),
                [BlockReason.UnresolvedQaBlockers],
                ["Formal delivery blocked: alignment report contains unresolved blocking items."]);
        }

        // Gate check 2: Refuse delivery if NIE analysis has unresolved Review/Blocked items.
        if (request.NumericAnalysis is not null &&
            request.NumericAnalysis.Decisions.Any(d => d.Action is DecisionAction.Review or DecisionAction.Blocked))
        {
            return Blocked(
                destFull, string.Empty, true, preSha, hasher.ComputeSha256(sourceFull),
                [BlockReason.UnresolvedQaBlockers],
                ["Formal delivery blocked: NIE decisions contain unresolved Review or Blocked numeric items."]);
        }

        // Gate check 3: Refuse delivery if NIE QA failed or left any expected numeric event undisposed.
        if (request.NumericQa is not null &&
            (!request.NumericQa.Succeeded || request.NumericQa.DisposedEvents < request.NumericQa.TotalExpectedEvents))
        {
            return Blocked(
                destFull, string.Empty, true, preSha, hasher.ComputeSha256(sourceFull),
                [BlockReason.NumericQaFailed],
                ["Formal delivery blocked: NIE independent QA did not pass all expected numeric events."]);
        }

        string destDir = Path.GetDirectoryName(destFull) ?? Directory.GetCurrentDirectory();
        Directory.CreateDirectory(destDir);

        // Stage onto an isolated temp directory on the same target volume for atomic publish.
        string stagingDir = Path.Combine(destDir, $".deltacat-stage-{Guid.NewGuid():N}");
        Directory.CreateDirectory(stagingDir);
        string stagedOutputPath = Path.Combine(stagingDir, "staged-output.docx");
        bool stagingCleaned = false;

        try
        {
            PatchPlan stagedPlan = request.Plan with
            {
                SourceDocxPath = sourceFull,
                OutputDocxPath = stagedOutputPath
            };

            ApplyPatchPlanUseCase effectiveApply = request.Plan.Mode == OutputMode.TrackRevisions && trackedApplyPatchUseCase is not null
                ? trackedApplyPatchUseCase
                : applyPatchUseCase;

            PatchExecutionResult patchRes = effectiveApply.Execute(stagedPlan);
            if (!patchRes.Succeeded || !File.Exists(stagedOutputPath))
            {
                string postFailSha = hasher.ComputeSha256(sourceFull);
                return Blocked(
                    destFull, stagingDir, false, preSha, postFailSha,
                    patchRes.BlockReasons.Count > 0 ? patchRes.BlockReasons : [BlockReason.IoError],
                    patchRes.Errors.Count > 0 ? patchRes.Errors : ["Staged patch execution failed."],
                    patchRes.NewSdkErrors.Count,
                    patchRes.PartHashes);
            }

            if (patchRes.NewSdkErrors.Count > 0)
            {
                return Blocked(
                    destFull, stagingDir, false, preSha, hasher.ComputeSha256(sourceFull),
                    [BlockReason.SdkValidationRegression],
                    patchRes.NewSdkErrors,
                    patchRes.NewSdkErrors.Count,
                    patchRes.PartHashes);
            }

            // Fault injection: simulate mid-flight validation failure prior to publish.
            if (request.FaultInjection == ExportFaultInjectionKind.MidFlightValidationFailure)
            {
                return Blocked(
                    destFull, stagingDir, false, preSha, hasher.ComputeSha256(sourceFull),
                    [BlockReason.ExportFaultInjected],
                    ["Injected mid-flight validation failure aborted publish; staging rolled back."],
                    patchRes.NewSdkErrors.Count,
                    patchRes.PartHashes);
            }

            // Fault injection: simulate source hash drift before atomic publish.
            if (request.FaultInjection == ExportFaultInjectionKind.SourceHashDriftBeforePublish)
            {
                return Blocked(
                    destFull, stagingDir, false, preSha, hasher.ComputeSha256(sourceFull),
                    [BlockReason.SourceHashDrift],
                    ["Injected source SHA-256 drift prior to publish; destination preserved unchanged."],
                    patchRes.NewSdkErrors.Count,
                    patchRes.PartHashes);
            }

            // Validate staged DOCX safety (ZIP, OPC rels, XML, no macros/external links) and structural readability.
            SafetyValidationResult stagedSafety = safetyInspector.Inspect(stagedOutputPath);
            if (!stagedSafety.IsSafe)
            {
                return Blocked(
                    destFull, stagingDir, false, preSha, hasher.ComputeSha256(sourceFull),
                    stagedSafety.BlockReasons,
                    stagedSafety.Details,
                    patchRes.NewSdkErrors.Count,
                    patchRes.PartHashes);
            }

            // Whitelist check: ensure only permitted parts changed payload hash.
            if (request.AllowedMutatedPartUris is not null)
            {
                var unauthorizedParts = patchRes.PartHashes
                    .Where(p => p.Changed && !request.AllowedMutatedPartUris.Contains(p.PartUri))
                    .Select(p => p.PartUri)
                    .ToList();

                if (unauthorizedParts.Count > 0)
                {
                    return Blocked(
                        destFull, stagingDir, false, preSha, hasher.ComputeSha256(sourceFull),
                        [BlockReason.ProtectedBoundaryCrossed],
                        [$"Mutated parts outside allowed whitelist: {string.Join(", ", unauthorizedParts)}"],
                        patchRes.NewSdkErrors.Count,
                        patchRes.PartHashes);
                }
            }

            // Confirm staged DOCX can be inventoried & projected without unsupported regressions.
            _ = inventoryReader.ReadInventory(stagedOutputPath);
            RevisionProjectionResult proj = revisionProjector.ProjectRevisions(stagedOutputPath);
            bool allowsParagraphMarkRevisions = stagedPlan.Mode == OutputMode.TrackRevisions &&
                (stagedPlan.InsertBlocks.Count > 0 || stagedPlan.DeleteBlocks.Count > 0);
            bool hasUnexpectedUnsupportedRevisions = proj.UnsupportedRevisions.Any(u =>
                u.IsBlocking && !(allowsParagraphMarkRevisions && u.Kind == UnsupportedBoundaryKind.ParagraphMarkRevision));

            if (hasUnexpectedUnsupportedRevisions)
            {
                return Blocked(
                    destFull, stagingDir, false, preSha, hasher.ComputeSha256(sourceFull),
                    [BlockReason.UnsupportedRevision],
                    ["Staged output contains unsupported revision structures."],
                    patchRes.NewSdkErrors.Count,
                    patchRes.PartHashes);
            }

            // Final pre-publish source SHA-256 check.
            string postShaBeforePublish = hasher.ComputeSha256(sourceFull);
            if (!string.Equals(preSha, postShaBeforePublish, StringComparison.Ordinal))
            {
                return Blocked(
                    destFull, stagingDir, false, preSha, postShaBeforePublish,
                    [BlockReason.SourceHashDrift],
                    ["Source SHA-256 changed prior to atomic publish."],
                    patchRes.NewSdkErrors.Count,
                    patchRes.PartHashes);
            }

            // Atomic move into destination; fail closed cleanly if destination is locked.
            try
            {
                File.Move(stagedOutputPath, destFull, overwrite: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return Blocked(
                    destFull, stagingDir, false, preSha, hasher.ComputeSha256(sourceFull),
                    [BlockReason.DestinationFileLocked],
                    [$"Destination file locked or inaccessible during atomic publish: {ex.Message}"],
                    patchRes.NewSdkErrors.Count,
                    patchRes.PartHashes);
            }

            string publishedSha = hasher.ComputeSha256(destFull);
            string postSha = hasher.ComputeSha256(sourceFull);

            CleanupStagingDir(stagingDir);
            stagingCleaned = !Directory.Exists(stagingDir);

            return new TransactionalExportResult(
                Succeeded: true,
                Status: "PUBLISHED",
                DestinationPath: destFull,
                StagingDirectoryUsed: stagingDir,
                StagingCleanedUp: stagingCleaned,
                SourcePreSha256: preSha,
                SourcePostSha256: postSha,
                PublishedSha256: publishedSha,
                ValidationNewErrorCount: patchRes.NewSdkErrors.Count,
                PartHashDiffs: patchRes.PartHashes,
                BlockReasons: [],
                Errors: []);
        }
        finally
        {
            if (!stagingCleaned)
            {
                CleanupStagingDir(stagingDir);
            }
        }
    }

    private static void CleanupStagingDir(string stagingDir)
    {
        if (string.IsNullOrWhiteSpace(stagingDir) || !Directory.Exists(stagingDir))
        {
            return;
        }
        try
        {
            Directory.Delete(stagingDir, recursive: true);
        }
        catch
        {
            // Best-effort staging cleanup; caller inspects StagingCleanedUp.
        }
    }

    private static TransactionalExportResult Blocked(
        string destPath,
        string stagingDir,
        bool stagingCleaned,
        string preSha,
        string postSha,
        IReadOnlyList<BlockReason> reasons,
        IReadOnlyList<string> errors,
        int newErrorCount = 0,
        IReadOnlyList<PartHashComparison>? partHashes = null)
    {
        if (!stagingCleaned && !string.IsNullOrWhiteSpace(stagingDir))
        {
            CleanupStagingDir(stagingDir);
            stagingCleaned = !Directory.Exists(stagingDir);
        }

        return new TransactionalExportResult(
            Succeeded: false,
            Status: "BLOCKED",
            DestinationPath: destPath,
            StagingDirectoryUsed: stagingDir,
            StagingCleanedUp: stagingCleaned,
            SourcePreSha256: preSha,
            SourcePostSha256: postSha,
            PublishedSha256: null,
            ValidationNewErrorCount: newErrorCount,
            PartHashDiffs: partHashes ?? [],
            BlockReasons: reasons,
            Errors: errors);
    }
}
