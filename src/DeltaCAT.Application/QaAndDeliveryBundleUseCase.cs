using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using DeltaCAT.Domain;

namespace DeltaCAT.Application;

public interface IQaDeliveryRepository
{
    void SaveQaFindings(Guid projectId, IEnumerable<QaFindingItem> findings, IEnumerable<AuditEventRecord> audits);
    IReadOnlyList<QaFindingItem> GetQaFindings(Guid projectId);
    void SaveDeliverySnapshot(DeliverySnapshotRecord snapshot, WordVerificationTraceRecord? wordTrace, IEnumerable<AuditEventRecord> audits);
    IReadOnlyList<DeliverySnapshotRecord> GetDeliverySnapshots(Guid projectId);
    void SaveWordVerificationTrace(Guid projectId, WordVerificationTraceRecord trace, IEnumerable<AuditEventRecord> audits);
    IReadOnlyList<WordVerificationTraceRecord> GetWordVerificationTraces(Guid projectId);
}

public sealed record AggregateQaRequest(
    Guid ProjectId,
    string? SourceDocxPath = null,
    AlignmentReport? Alignment = null,
    IReadOnlyList<TextReviewItem>? TextReviewItems = null,
    NumericAnalysisResult? NumericAnalysis = null,
    IReadOnlyList<NumericTableReviewItem>? NumericReviewItems = null,
    NumericTableQaReport? NumericTableQa = null,
    NumericQaReport? NumericQa = null,
    IReadOnlyList<TermEntry>? Terms = null,
    ImageInventoryReviewSession? ImageSession = null,
    IReadOnlyList<ImageReviewItem>? ImageReviewItems = null,
    DocxStructureInventory? StructureInventory = null,
    DocxTableInventoryReport? TableInventory = null,
    RevisionProjectionResult? RevisionProjection = null,
    bool PreExistingRevisionsAcknowledged = false,
    bool LayoutVerificationCompleted = false,
    string? LayoutVerificationNote = null,
    IReadOnlyList<QaFindingItem>? AdditionalFindings = null,
    IReadOnlyList<string>? NewSdkValidationErrors = null);

public sealed record ResolveQaFindingResult(
    bool Succeeded,
    QaAggregateReport Report,
    QaFindingItem? Finding,
    AuditEventRecord? AuditEvent,
    string Message);

public sealed record PublishDeliveryBundleRequest(
    Guid ProjectId,
    string BatchName,
    string SourceDocxPath,
    string BundleDirectory,
    OutputMode Mode,
    QaAggregateReport QaReport,
    string Actor,
    PatchPlan? PatchPlan = null,
    string? PreGeneratedOutputDocxPath = null,
    string? ExpectedSourceSha256 = null,
    IReadOnlyList<TermEntry>? Terms = null,
    IReadOnlyList<TextReviewItem>? TextReviewItems = null,
    IReadOnlyList<NumericTableReviewItem>? NumericReviewItems = null,
    IReadOnlyList<ImageReviewItem>? ImageReviewItems = null,
    AlignmentReport? Alignment = null,
    WordVerificationTraceRecord? WordVerificationTrace = null,
    string OutputDocxFileName = "output-delivery.docx",
    bool AllowDraftBundleWhenBlocked = false,
    BundleFaultInjectionKind FaultInjection = BundleFaultInjectionKind.None,
    IReadOnlySet<string>? AllowedMutatedPartUris = null);

public sealed record PublishDeliveryBundleResult(
    bool Succeeded,
    string Status,
    string BundleDirectory,
    string StagingDirectoryUsed,
    bool StagingCleanedUp,
    bool RollbackPerformed,
    string SourcePreSha256,
    string SourcePostSha256,
    DeliveryBundleManifest? Manifest,
    DeliverySnapshotRecord? Snapshot,
    IReadOnlyList<BlockReason> BlockReasons,
    IReadOnlyList<string> Errors,
    IReadOnlyList<AuditEventRecord> AuditEvents);

public sealed record WordTraceLinkResult(
    bool Succeeded,
    DeliveryBundleManifest? UpdatedManifest,
    DeliverySnapshotRecord? UpdatedSnapshot,
    AuditEventRecord? AuditEvent,
    string Message);

public sealed class QaAndDeliveryBundleUseCase(
    IFileHasher hasher,
    IDocxSafetyInspector safetyInspector,
    IDocxInventoryReader inventoryReader,
    IRevisionProjector revisionProjector,
    ApplyPatchPlanUseCase applyPatchUseCase,
    ApplyPatchPlanUseCase? trackedApplyPatchUseCase = null,
    ITableInventoryReader? tableReader = null)
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() }
    };

    public QaAggregateReport AggregateQaFindings(AggregateQaRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        var findings = new List<QaFindingItem>();

        // 1. Text alignment & review findings.
        CollectTextFindings(request, findings);

        // 2. Numeric & table findings (NIE decisions, table review items, independent QA, TM pollution).
        CollectNumericFindings(request, findings);

        // 3. Terminology findings (conflicts block, pending terms warn, confirmed/rejected resolved).
        CollectTerminologyFindings(request, findings);

        // 4. Image findings (unsupported/blocked, staged-unconfirmed, stale, reopened block; applied/untouched resolved).
        CollectImageFindings(request, findings);

        // 5. Structure findings (SDK validation errors, unsupported boundaries, nested/irregular tables).
        CollectStructureFindings(request, findings);

        // 6. Revision findings (blocking/unsupported revisions, unacknowledged pre-existing revisions).
        CollectRevisionFindings(request, findings);

        // 7. Layout findings (visual layout & Word page-flow verification gate).
        CollectLayoutFindings(request, findings);

        if (request.AdditionalFindings is not null)
        {
            findings.AddRange(request.AdditionalFindings);
        }

        return BuildReport(request.ProjectId, findings);
    }

    public ResolveQaFindingResult ResolveFinding(
        QaAggregateReport report,
        Guid findingId,
        QaFindingDisposition newDisposition,
        string resolutionNote,
        string actor)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentException.ThrowIfNullOrWhiteSpace(actor);

        QaFindingItem? existing = report.Findings.FirstOrDefault(f => f.Id == findingId);
        if (existing is null)
        {
            return new ResolveQaFindingResult(false, report, null, null, $"QA finding '{findingId}' not found.");
        }

        if (newDisposition is not (QaFindingDisposition.Resolved or QaFindingDisposition.Waived))
        {
            return new ResolveQaFindingResult(false, report, existing, null,
                $"Disposition '{newDisposition}' does not resolve a QA finding; use Resolved or Waived.");
        }

        if (string.IsNullOrWhiteSpace(resolutionNote))
        {
            return new ResolveQaFindingResult(false, report, existing, null,
                "A non-empty resolution note is required to resolve or waive a QA finding.");
        }

        QaFindingItem updated = existing with
        {
            Disposition = newDisposition,
            ResolutionNote = resolutionNote.Trim(),
            ResolvedBy = actor.Trim(),
            ResolvedAtUtc = DateTimeOffset.UtcNow
        };

        List<QaFindingItem> updatedList = report.Findings
            .Select(f => f.Id == findingId ? updated : f)
            .ToList();

        QaAggregateReport updatedReport = BuildReport(report.ProjectId, updatedList, report.ReportId);

        var audit = new AuditEventRecord(
            Id: Guid.NewGuid(),
            ProjectId: report.ProjectId,
            EntityId: findingId,
            Action: $"QA_FINDING_{newDisposition.ToString().ToUpperInvariant()}",
            Actor: actor.Trim(),
            TimeUtc: DateTimeOffset.UtcNow,
            BeforeHash: existing.Disposition.ToString(),
            AfterHash: $"{newDisposition}:{resolutionNote.Trim()}");

        return new ResolveQaFindingResult(
            true,
            updatedReport,
            updated,
            audit,
            $"[{updated.Category}] '{updated.Title}' marked {newDisposition} by {actor.Trim()}.");
    }

    public PublishDeliveryBundleResult PublishDeliveryBundle(PublishDeliveryBundleRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.QaReport);

        if (string.IsNullOrWhiteSpace(request.BundleDirectory))
        {
            return BlockedBundle(
                string.Empty, string.Empty, true, false, string.Empty, string.Empty,
                [BlockReason.IoError], ["Bundle directory path is required."]);
        }

        string bundleDirFull = Path.GetFullPath(request.BundleDirectory);

        if (string.IsNullOrWhiteSpace(request.SourceDocxPath) || !File.Exists(request.SourceDocxPath))
        {
            return BlockedBundle(
                bundleDirFull, string.Empty, true, false, string.Empty, string.Empty,
                [BlockReason.FileNotFound], [$"Source DOCX not found: '{request.SourceDocxPath}'."]);
        }

        string sourceFull = Path.GetFullPath(request.SourceDocxPath);
        string preSha = hasher.ComputeSha256(sourceFull);

        if (!string.IsNullOrWhiteSpace(request.ExpectedSourceSha256) &&
            !string.Equals(preSha, request.ExpectedSourceSha256, StringComparison.OrdinalIgnoreCase))
        {
            return BlockedBundle(
                bundleDirFull, string.Empty, true, false, preSha, hasher.ComputeSha256(sourceFull),
                [BlockReason.SourceHashDrift],
                [$"Expected source SHA-256 '{request.ExpectedSourceSha256}' differed from live '{preSha}'."]);
        }

        // Prevent overwriting source DOCX inside bundle directory.
        string safeDocxName = string.IsNullOrWhiteSpace(request.OutputDocxFileName)
            ? "output-delivery.docx"
            : Path.GetFileName(request.OutputDocxFileName);
        string finalDocxPath = Path.Combine(bundleDirFull, safeDocxName);
        if (string.Equals(sourceFull, Path.GetFullPath(finalDocxPath), StringComparison.OrdinalIgnoreCase))
        {
            return BlockedBundle(
                bundleDirFull, string.Empty, true, false, preSha, hasher.ComputeSha256(sourceFull),
                [BlockReason.OutputOverwriteForbidden],
                ["Delivery bundle output DOCX cannot overwrite the source DOCX."]);
        }

        // Gate: Refuse formal publish whenever ANY blocking QA finding remains unresolved.
        int liveBlockingOpen = request.QaReport.Findings.Count(f => f.IsUnresolvedBlocker);
        if (!request.AllowDraftBundleWhenBlocked && liveBlockingOpen > 0)
        {
            string blockerPreview = string.Join("; ",
                request.QaReport.Findings
                    .Where(f => f.IsUnresolvedBlocker)
                    .Take(5)
                    .Select(f => $"[{f.Category}] {f.Title}"));

            return BlockedBundle(
                bundleDirFull, string.Empty, true, false, preSha, hasher.ComputeSha256(sourceFull),
                [BlockReason.UnresolvedQaBlockers],
                [$"Formal delivery blocked: {liveBlockingOpen} unresolved blocking QA finding(s): {blockerPreview}."]);
        }

        string parentDir = Path.GetDirectoryName(bundleDirFull) ?? Directory.GetCurrentDirectory();
        Directory.CreateDirectory(parentDir);

        string stagingDir = Path.Combine(parentDir, $".deltacat-bundle-stage-{Guid.NewGuid():N}");
        string backupDir = Path.Combine(parentDir, $".deltacat-bundle-backup-{Guid.NewGuid():N}");
        Directory.CreateDirectory(stagingDir);

        bool stagingCleaned = false;
        bool rollbackPerformed = false;

        try
        {
            string stagedDocxPath = Path.Combine(stagingDir, safeDocxName);
            IReadOnlyList<PartHashComparison> partHashes = [];

            // Stage DOCX either via PatchPlan execution, validated PreGeneratedOutputDocxPath, or verified baseline copy.
            if (request.PatchPlan is not null)
            {
                PatchPlan stagedPlan = request.PatchPlan with
                {
                    SourceDocxPath = sourceFull,
                    OutputDocxPath = stagedDocxPath
                };

                ApplyPatchPlanUseCase effectiveApply = request.PatchPlan.Mode == OutputMode.TrackRevisions && trackedApplyPatchUseCase is not null
                    ? trackedApplyPatchUseCase
                    : applyPatchUseCase;

                PatchExecutionResult patchRes = effectiveApply.Execute(stagedPlan);
                if (!patchRes.Succeeded || !File.Exists(stagedDocxPath))
                {
                    return BlockedBundle(
                        bundleDirFull, stagingDir, false, false, preSha, hasher.ComputeSha256(sourceFull),
                        patchRes.BlockReasons.Count > 0 ? patchRes.BlockReasons : [BlockReason.IoError],
                        patchRes.Errors.Count > 0 ? patchRes.Errors : ["Staged patch execution failed."]);
                }

                if (patchRes.NewSdkErrors.Count > 0)
                {
                    return BlockedBundle(
                        bundleDirFull, stagingDir, false, false, preSha, hasher.ComputeSha256(sourceFull),
                        [BlockReason.SdkValidationRegression],
                        patchRes.NewSdkErrors);
                }

                partHashes = patchRes.PartHashes;
                if (request.AllowedMutatedPartUris is not null)
                {
                    var unauthorized = partHashes
                        .Where(p => p.Changed && !request.AllowedMutatedPartUris.Contains(p.PartUri))
                        .Select(p => p.PartUri)
                        .ToList();
                    if (unauthorized.Count > 0)
                    {
                        return BlockedBundle(
                            bundleDirFull, stagingDir, false, false, preSha, hasher.ComputeSha256(sourceFull),
                            [BlockReason.ProtectedBoundaryCrossed],
                            [$"Mutated parts outside allowed whitelist: {string.Join(", ", unauthorized)}"]);
                    }
                }
            }
            else if (!string.IsNullOrWhiteSpace(request.PreGeneratedOutputDocxPath))
            {
                string preGenFull = Path.GetFullPath(request.PreGeneratedOutputDocxPath);
                if (!File.Exists(preGenFull))
                {
                    return BlockedBundle(
                        bundleDirFull, stagingDir, false, false, preSha, hasher.ComputeSha256(sourceFull),
                        [BlockReason.FileNotFound],
                        [$"Pre-generated output DOCX not found: '{preGenFull}'."]);
                }
                File.Copy(preGenFull, stagedDocxPath, overwrite: true);
            }
            else
            {
                File.Copy(sourceFull, stagedDocxPath, overwrite: true);
            }

            // Fault injection checks prior to validation / publish.
            if (request.FaultInjection == BundleFaultInjectionKind.SourceHashDriftBeforePublish)
            {
                return BlockedBundle(
                    bundleDirFull, stagingDir, false, false, preSha, hasher.ComputeSha256(sourceFull),
                    [BlockReason.SourceHashDrift],
                    ["Injected source SHA-256 drift prior to delivery bundle publish; target preserved."]);
            }

            if (request.FaultInjection == BundleFaultInjectionKind.MidFlightValidationFailure)
            {
                return BlockedBundle(
                    bundleDirFull, stagingDir, false, false, preSha, hasher.ComputeSha256(sourceFull),
                    [BlockReason.ExportFaultInjected],
                    ["Injected mid-flight validation failure aborted delivery bundle publish; staging rolled back."]);
            }

            // Validate staged DOCX safety & structural readability (only NEW SDK errors block).
            SafetyValidationResult safety = safetyInspector.Inspect(stagedDocxPath);
            if (!safety.IsSafe)
            {
                return BlockedBundle(
                    bundleDirFull, stagingDir, false, false, preSha, hasher.ComputeSha256(sourceFull),
                    safety.BlockReasons,
                    safety.Details);
            }

            DocxStructureInventory sourceInv = inventoryReader.ReadInventory(sourceFull);
            var baselineSdkErrors = new HashSet<string>(sourceInv.SdkValidationErrors, StringComparer.Ordinal);
            DocxStructureInventory stagedInv = inventoryReader.ReadInventory(stagedDocxPath);
            List<string> newStagedSdkErrors = stagedInv.SdkValidationErrors
                .Where(e => !baselineSdkErrors.Contains(e))
                .ToList();
            if (newStagedSdkErrors.Count > 0)
            {
                return BlockedBundle(
                    bundleDirFull, stagingDir, false, false, preSha, hasher.ComputeSha256(sourceFull),
                    [BlockReason.SdkValidationRegression],
                    newStagedSdkErrors);
            }

            RevisionProjectionResult stagedProj = revisionProjector.ProjectRevisions(stagedDocxPath);
            bool allowsParaMark = request.PatchPlan is { Mode: OutputMode.TrackRevisions } &&
                                  (request.PatchPlan.InsertBlocks.Count > 0 || request.PatchPlan.DeleteBlocks.Count > 0);
            if (stagedProj.UnsupportedRevisions.Any(u => u.IsBlocking && !(allowsParaMark && u.Kind == UnsupportedBoundaryKind.ParagraphMarkRevision)))
            {
                return BlockedBundle(
                    bundleDirFull, stagingDir, false, false, preSha, hasher.ComputeSha256(sourceFull),
                    [BlockReason.UnsupportedRevision],
                    ["Staged output DOCX contains blocking unsupported revision structures."]);
            }

            string stagedDocxSha = hasher.ComputeSha256(stagedDocxPath);
            long stagedDocxSize = new FileInfo(stagedDocxPath).Length;
            DateTimeOffset nowUtc = DateTimeOffset.UtcNow;
            Guid bundleId = Guid.NewGuid();
            bool isDraftOnly = liveBlockingOpen > 0 && request.AllowDraftBundleWhenBlocked;

            // Define final paths in bundle directory.
            string finalQaJsonPath = Path.Combine(bundleDirFull, "qa-report.json");
            string finalChangeJsonPath = Path.Combine(bundleDirFull, "change-report.json");
            string finalChangeMdPath = Path.Combine(bundleDirFull, "change-report.md");
            string finalPendingCsvPath = Path.Combine(bundleDirFull, "Pending-Terms.csv");
            string finalManifestPath = Path.Combine(bundleDirFull, "delivery-manifest.json");

            string stagedQaJsonPath = Path.Combine(stagingDir, "qa-report.json");
            string stagedChangeJsonPath = Path.Combine(stagingDir, "change-report.json");
            string stagedChangeMdPath = Path.Combine(stagingDir, "change-report.md");
            string stagedPendingCsvPath = Path.Combine(stagingDir, "Pending-Terms.csv");
            string stagedManifestPath = Path.Combine(stagingDir, "delivery-manifest.json");

            // Write itemized QA report JSON.
            File.WriteAllText(stagedQaJsonPath, JsonSerializer.Serialize(request.QaReport, JsonOpts), Encoding.UTF8);

            // Write change report JSON + Markdown.
            ChangeReportDocument changeDoc = BuildChangeReport(
                request,
                nowUtc,
                sourceFull,
                preSha,
                finalDocxPath,
                stagedDocxSha,
                partHashes);
            File.WriteAllText(stagedChangeJsonPath, JsonSerializer.Serialize(changeDoc, JsonOpts), Encoding.UTF8);
            File.WriteAllText(stagedChangeMdPath, BuildChangeReportMarkdown(changeDoc, request.QaReport, isDraftOnly), Encoding.UTF8);

            // Write Pending-Terms.csv (BOM UTF-8 via existing PendingTermsCsvExporter).
            PendingTermsCsvExporter.ExportToFile(stagedPendingCsvPath, request.Terms ?? []);

            // Optional Word verification trace artifact linkage (copy trace JSON into bundle if present, or link external trace).
            var artifacts = new List<DeliveryBundleArtifact>
            {
                BuildArtifact(DeliveryArtifactKind.OutputDocx, safeDocxName, finalDocxPath, stagedDocxSha, stagedDocxSize, "application/vnd.openxmlformats-officedocument.wordprocessingml.document"),
                BuildArtifactFromFile(DeliveryArtifactKind.ChangeReportJson, "change-report.json", finalChangeJsonPath, stagedChangeJsonPath, "application/json"),
                BuildArtifactFromFile(DeliveryArtifactKind.ChangeReportMarkdown, "change-report.md", finalChangeMdPath, stagedChangeMdPath, "text/markdown"),
                BuildArtifactFromFile(DeliveryArtifactKind.PendingTermsCsv, "Pending-Terms.csv", finalPendingCsvPath, stagedPendingCsvPath, "text/csv"),
                BuildArtifactFromFile(DeliveryArtifactKind.QaReportJson, "qa-report.json", finalQaJsonPath, stagedQaJsonPath, "application/json")
            };

            WordVerificationTraceRecord? normalizedTrace = request.WordVerificationTrace;
            if (normalizedTrace is not null)
            {
                string stagedTracePath = Path.Combine(stagingDir, "word-verification-trace.json");
                string finalTracePath = Path.Combine(bundleDirFull, "word-verification-trace.json");
                File.WriteAllText(stagedTracePath, JsonSerializer.Serialize(normalizedTrace, JsonOpts), Encoding.UTF8);
                artifacts.Add(BuildArtifactFromFile(
                    DeliveryArtifactKind.WordVerificationTraceJson,
                    "word-verification-trace.json",
                    finalTracePath,
                    stagedTracePath,
                    "application/json"));
            }

            var manifest = new DeliveryBundleManifest(
                BundleId: bundleId,
                ProjectId: request.ProjectId,
                BatchName: request.BatchName,
                Mode: request.Mode,
                BundleDirectory: bundleDirFull,
                CreatedAtUtc: nowUtc,
                CreatedBy: request.Actor,
                IsDraftOnly: isDraftOnly,
                SourceDocxPath: sourceFull,
                SourcePreSha256: preSha,
                SourcePostSha256: hasher.ComputeSha256(sourceFull),
                OutputDocxPath: finalDocxPath,
                OutputDocxSha256: stagedDocxSha,
                QaReportPath: finalQaJsonPath,
                ChangeReportJsonPath: finalChangeJsonPath,
                ChangeReportMarkdownPath: finalChangeMdPath,
                PendingTermsCsvPath: finalPendingCsvPath,
                ManifestPath: finalManifestPath,
                BlockingOpenCount: liveBlockingOpen,
                WarningCount: request.QaReport.WarningCount,
                ResolvedCount: request.QaReport.ResolvedCount,
                Artifacts: artifacts,
                WordVerificationTrace: normalizedTrace,
                Errors: []);

            File.WriteAllText(stagedManifestPath, JsonSerializer.Serialize(manifest, JsonOpts), Encoding.UTF8);

            // Post-stage fault injection check.
            if (request.FaultInjection == BundleFaultInjectionKind.BundleWriteFailureAfterStage)
            {
                return BlockedBundle(
                    bundleDirFull, stagingDir, false, false, preSha, hasher.ComputeSha256(sourceFull),
                    [BlockReason.ExportFaultInjected],
                    ["Injected post-stage bundle write failure aborted atomic publish; target preserved."]);
            }

            // Final pre-publish source SHA-256 check.
            string preMoveSourceSha = hasher.ComputeSha256(sourceFull);
            if (!string.Equals(preSha, preMoveSourceSha, StringComparison.Ordinal))
            {
                return BlockedBundle(
                    bundleDirFull, stagingDir, false, false, preSha, preMoveSourceSha,
                    [BlockReason.SourceHashDrift],
                    ["Source DOCX SHA-256 drifted prior to atomic bundle publish."]);
            }

            // Atomic commit with rollback backup if destination directory already exists.
            string[] stagedFiles = Directory.GetFiles(stagingDir);
            Directory.CreateDirectory(bundleDirFull);
            var movedDestinationPaths = new List<string>();
            var backedUpOriginalFiles = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            try
            {
                foreach (string stagedFile in stagedFiles)
                {
                    string fileName = Path.GetFileName(stagedFile);
                    string destFile = Path.Combine(bundleDirFull, fileName);
                    if (File.Exists(destFile))
                    {
                        Directory.CreateDirectory(backupDir);
                        string backupFile = Path.Combine(backupDir, fileName);
                        File.Copy(destFile, backupFile, overwrite: true);
                        backedUpOriginalFiles[destFile] = backupFile;
                    }
                }

                foreach (string stagedFile in stagedFiles)
                {
                    string fileName = Path.GetFileName(stagedFile);
                    string destFile = Path.Combine(bundleDirFull, fileName);
                    File.Move(stagedFile, destFile, overwrite: true);
                    movedDestinationPaths.Add(destFile);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Roll back any partially published files so prior destination state is byte-for-byte preserved.
                foreach (string createdOrMoved in movedDestinationPaths)
                {
                    if (!backedUpOriginalFiles.ContainsKey(createdOrMoved) && File.Exists(createdOrMoved))
                    {
                        try { File.Delete(createdOrMoved); } catch { }
                    }
                }
                foreach (var kv in backedUpOriginalFiles)
                {
                    try { File.Copy(kv.Value, kv.Key, overwrite: true); } catch { }
                }
                rollbackPerformed = true;

                return BlockedBundle(
                    bundleDirFull, stagingDir, false, rollbackPerformed, preSha, hasher.ComputeSha256(sourceFull),
                    [BlockReason.DestinationFileLocked],
                    [$"Delivery bundle target file is locked or inaccessible; rolled back cleanly: {ex.Message}"],
                    backupDir);
            }

            CleanupDirectory(backupDir);
            CleanupDirectory(stagingDir);
            stagingCleaned = !Directory.Exists(stagingDir);

            string postSha = hasher.ComputeSha256(sourceFull);
            string manifestSha = hasher.ComputeSha256(finalManifestPath);
            string status = isDraftOnly ? "DRAFT_WITH_WARNINGS" : "PUBLISHED";

            var snapshot = new DeliverySnapshotRecord(
                SnapshotId: Guid.NewGuid(),
                ProjectId: request.ProjectId,
                BundleId: bundleId,
                BundleDirectory: bundleDirFull,
                ManifestPath: finalManifestPath,
                ManifestSha256: manifestSha,
                OutputDocxPath: finalDocxPath,
                OutputDocxSha256: stagedDocxSha,
                Status: status,
                IsDraftOnly: isDraftOnly,
                BlockingOpenCount: liveBlockingOpen,
                WarningCount: request.QaReport.WarningCount,
                ResolvedCount: request.QaReport.ResolvedCount,
                WordTraceId: normalizedTrace?.TraceId,
                WordTraceArtifactPath: normalizedTrace?.TraceArtifactPath,
                PublishedAtUtc: nowUtc,
                PublishedBy: request.Actor);

            var audits = new List<AuditEventRecord>
            {
                new(
                    Id: Guid.NewGuid(),
                    ProjectId: request.ProjectId,
                    EntityId: bundleId,
                    Action: isDraftOnly ? "DELIVERY_DRAFT_BUNDLE_PUBLISHED" : "DELIVERY_BUNDLE_PUBLISHED",
                    Actor: request.Actor,
                    TimeUtc: nowUtc,
                    BeforeHash: preSha,
                    AfterHash: manifestSha)
            };

            if (normalizedTrace is not null)
            {
                audits.Add(new AuditEventRecord(
                    Id: Guid.NewGuid(),
                    ProjectId: request.ProjectId,
                    EntityId: normalizedTrace.TraceId,
                    Action: "WORD_VERIFICATION_TRACE_LINKED",
                    Actor: normalizedTrace.VerifiedBy,
                    TimeUtc: normalizedTrace.VerifiedAtUtc,
                    BeforeHash: normalizedTrace.DocxSha256,
                    AfterHash: normalizedTrace.TraceArtifactSha256));
            }

            return new PublishDeliveryBundleResult(
                Succeeded: true,
                Status: status,
                BundleDirectory: bundleDirFull,
                StagingDirectoryUsed: stagingDir,
                StagingCleanedUp: stagingCleaned,
                RollbackPerformed: rollbackPerformed,
                SourcePreSha256: preSha,
                SourcePostSha256: postSha,
                Manifest: manifest,
                Snapshot: snapshot,
                BlockReasons: [],
                Errors: [],
                AuditEvents: audits);
        }
        finally
        {
            CleanupDirectory(backupDir);
            if (!stagingCleaned)
            {
                CleanupDirectory(stagingDir);
            }
        }
    }

    public WordTraceLinkResult AttachWordVerificationTrace(
        string bundleDirectory,
        WordVerificationTraceRecord trace,
        string actor)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(bundleDirectory);
        ArgumentNullException.ThrowIfNull(trace);
        ArgumentException.ThrowIfNullOrWhiteSpace(actor);

        string bundleDirFull = Path.GetFullPath(bundleDirectory);
        string manifestPath = Path.Combine(bundleDirFull, "delivery-manifest.json");
        if (!File.Exists(manifestPath))
        {
            return new WordTraceLinkResult(false, null, null, null, $"Manifest not found at '{manifestPath}'.");
        }

        DeliveryBundleManifest? manifest = JsonSerializer.Deserialize<DeliveryBundleManifest>(
            File.ReadAllText(manifestPath, Encoding.UTF8),
            JsonOpts);

        if (manifest is null)
        {
            return new WordTraceLinkResult(false, null, null, null, "Failed to deserialize delivery-manifest.json.");
        }

        if (!File.Exists(manifest.OutputDocxPath))
        {
            return new WordTraceLinkResult(false, null, null, null, $"Bundle output DOCX missing at '{manifest.OutputDocxPath}'.");
        }

        string liveDocxSha = hasher.ComputeSha256(manifest.OutputDocxPath);
        if (!string.Equals(liveDocxSha, trace.DocxSha256, StringComparison.OrdinalIgnoreCase))
        {
            return new WordTraceLinkResult(false, null, null, null,
                $"Word trace DOCX SHA-256 '{trace.DocxSha256}' does not match bundle output DOCX '{liveDocxSha}'.");
        }

        if (!string.IsNullOrWhiteSpace(trace.TraceArtifactPath) && File.Exists(trace.TraceArtifactPath))
        {
            string liveTraceArtifactSha = hasher.ComputeSha256(trace.TraceArtifactPath);
            if (!string.Equals(liveTraceArtifactSha, trace.TraceArtifactSha256, StringComparison.OrdinalIgnoreCase))
            {
                return new WordTraceLinkResult(false, null, null, null,
                    $"Word trace artifact SHA-256 mismatch at '{trace.TraceArtifactPath}'.");
            }
        }

        WordVerificationTraceRecord linkedTrace = trace with
        {
            BundleId = manifest.BundleId,
            ProjectId = manifest.ProjectId
        };

        string bundleTracePath = Path.Combine(bundleDirFull, "word-verification-trace.json");
        string stagingDir = Path.Combine(bundleDirFull, $".deltacat-trace-stage-{Guid.NewGuid():N}");
        Directory.CreateDirectory(stagingDir);

        try
        {
            string stagedTracePath = Path.Combine(stagingDir, "word-verification-trace.json");
            File.WriteAllText(stagedTracePath, JsonSerializer.Serialize(linkedTrace, JsonOpts), Encoding.UTF8);

            DeliveryBundleArtifact traceArtifact = BuildArtifactFromFile(
                DeliveryArtifactKind.WordVerificationTraceJson,
                "word-verification-trace.json",
                bundleTracePath,
                stagedTracePath,
                "application/json");

            List<DeliveryBundleArtifact> updatedArtifacts = manifest.Artifacts
                .Where(a => a.Kind != DeliveryArtifactKind.WordVerificationTraceJson)
                .ToList();
            updatedArtifacts.Add(traceArtifact);

            DeliveryBundleManifest updatedManifest = manifest with
            {
                Artifacts = updatedArtifacts,
                WordVerificationTrace = linkedTrace
            };

            string stagedManifestPath = Path.Combine(stagingDir, "delivery-manifest.json");
            File.WriteAllText(stagedManifestPath, JsonSerializer.Serialize(updatedManifest, JsonOpts), Encoding.UTF8);

            File.Move(stagedTracePath, bundleTracePath, overwrite: true);
            File.Move(stagedManifestPath, manifestPath, overwrite: true);

            string newManifestSha = hasher.ComputeSha256(manifestPath);
            var snapshot = new DeliverySnapshotRecord(
                SnapshotId: Guid.NewGuid(),
                ProjectId: updatedManifest.ProjectId,
                BundleId: updatedManifest.BundleId,
                BundleDirectory: bundleDirFull,
                ManifestPath: manifestPath,
                ManifestSha256: newManifestSha,
                OutputDocxPath: updatedManifest.OutputDocxPath,
                OutputDocxSha256: updatedManifest.OutputDocxSha256,
                Status: updatedManifest.IsDraftOnly ? "DRAFT_WITH_WARNINGS" : "PUBLISHED",
                IsDraftOnly: updatedManifest.IsDraftOnly,
                BlockingOpenCount: updatedManifest.BlockingOpenCount,
                WarningCount: updatedManifest.WarningCount,
                ResolvedCount: updatedManifest.ResolvedCount,
                WordTraceId: linkedTrace.TraceId,
                WordTraceArtifactPath: linkedTrace.TraceArtifactPath,
                PublishedAtUtc: DateTimeOffset.UtcNow,
                PublishedBy: actor);

            var audit = new AuditEventRecord(
                Id: Guid.NewGuid(),
                ProjectId: updatedManifest.ProjectId,
                EntityId: linkedTrace.TraceId,
                Action: "WORD_VERIFICATION_TRACE_LINKED",
                Actor: actor,
                TimeUtc: DateTimeOffset.UtcNow,
                BeforeHash: linkedTrace.DocxSha256,
                AfterHash: newManifestSha);

            return new WordTraceLinkResult(
                true,
                updatedManifest,
                snapshot,
                audit,
                $"Linked Word {linkedTrace.WordVersion} verification trace ({linkedTrace.TraceId:N}) into delivery manifest.");
        }
        finally
        {
            CleanupDirectory(stagingDir);
        }
    }

    private static void CollectTextFindings(AggregateQaRequest request, List<QaFindingItem> findings)
    {
        if (request.Alignment is not null)
        {
            foreach (BlockReason br in request.Alignment.GlobalBlockReasons)
            {
                findings.Add(new QaFindingItem(
                    Guid.NewGuid(),
                    request.ProjectId,
                    QaCategory.Text,
                    QaFindingSeverity.Blocking,
                    QaFindingDisposition.Blocked,
                    $"Alignment global block: {br}",
                    $"Alignment report '{request.Alignment.ReportId}' flagged global block reason '{br}'.",
                    "(global-alignment)",
                    "/word/document.xml",
                    br,
                    request.Alignment.ReportId));
            }

            foreach (AlignmentCandidate c in request.Alignment.Items)
            {
                string path = c.OldEnBlocks.FirstOrDefault()?.StructuralPath
                    ?? c.NewZhBlocks.FirstOrDefault()?.StructuralPath
                    ?? "(alignment)";

                if (c.Kind == DiffKind.Blocked || c.Status == AlignmentStatus.Blocked)
                {
                    findings.Add(new QaFindingItem(
                        Guid.NewGuid(),
                        request.ProjectId,
                        QaCategory.Text,
                        QaFindingSeverity.Blocking,
                        QaFindingDisposition.Blocked,
                        $"Blocked text alignment ({c.BlockReason})",
                        c.Reason,
                        path,
                        "/word/document.xml",
                        c.BlockReason,
                        c.DiffId));
                }
                else if (c.Status == AlignmentStatus.NeedsReview)
                {
                    findings.Add(new QaFindingItem(
                        Guid.NewGuid(),
                        request.ProjectId,
                        QaCategory.Text,
                        QaFindingSeverity.Blocking,
                        QaFindingDisposition.Open,
                        "Text alignment requires manual confirmation",
                        $"{c.Kind} (confidence={c.Confidence:P0}): {c.Reason}",
                        path,
                        "/word/document.xml",
                        c.BlockReason,
                        c.DiffId));
                }
            }
        }

        if (request.TextReviewItems is not null)
        {
            foreach (TextReviewItem t in request.TextReviewItems)
            {
                if (t.IsBlocked || t.Disposition == ReviewDisposition.Blocked)
                {
                    findings.Add(new QaFindingItem(
                        Guid.NewGuid(),
                        request.ProjectId,
                        QaCategory.Text,
                        QaFindingSeverity.Blocking,
                        QaFindingDisposition.Blocked,
                        $"Blocked text patch ({t.OperationKind})",
                        t.BlockMessage ?? $"Text review item at '{t.StructuralPath}' is blocked ({t.BlockReason}).",
                        t.StructuralPath,
                        "/word/document.xml",
                        t.BlockReason,
                        t.Id));
                }
                else if (t.Disposition is ReviewDisposition.Pending
                         or ReviewDisposition.NeedsManualInput
                         or ReviewDisposition.Reopened
                         or ReviewDisposition.StaleInvalidated)
                {
                    findings.Add(new QaFindingItem(
                        Guid.NewGuid(),
                        request.ProjectId,
                        QaCategory.Text,
                        QaFindingSeverity.Blocking,
                        QaFindingDisposition.Open,
                        $"Unresolved text review ({t.Disposition})",
                        $"Operation {t.OperationKind} at '{t.StructuralPath}' is '{t.Disposition}' (confidence={t.Confidence:P0}).",
                        t.StructuralPath,
                        "/word/document.xml",
                        t.Disposition == ReviewDisposition.StaleInvalidated ? BlockReason.StaleLocator : BlockReason.RequiresManualConfirmation,
                        t.Id));
                }
                else if (t.Disposition is ReviewDisposition.Approved or ReviewDisposition.Applied)
                {
                    findings.Add(new QaFindingItem(
                        Guid.NewGuid(),
                        request.ProjectId,
                        QaCategory.Text,
                        QaFindingSeverity.Info,
                        QaFindingDisposition.Resolved,
                        $"Text {t.OperationKind} {t.Disposition}",
                        $"Approved/applied target text at '{t.StructuralPath}' (rev#{t.RevisionNo}).",
                        t.StructuralPath,
                        "/word/document.xml",
                        BlockReason.None,
                        t.Id,
                        $"Disposition={t.Disposition}",
                        "review-stage",
                        DateTimeOffset.UtcNow));
                }
            }
        }
    }

    private static void CollectNumericFindings(AggregateQaRequest request, List<QaFindingItem> findings)
    {
        var coveredDecisionIds = new HashSet<Guid>();

        if (request.NumericReviewItems is not null)
        {
            foreach (NumericTableReviewItem n in request.NumericReviewItems)
            {
                coveredDecisionIds.Add(n.DecisionId);
                string path = n.TargetLocator?.StructuralPath ?? n.TableStructure?.CellStructuralPath ?? "(numeric)";

                if (n.IsBlocked || n.Disposition == NumericReviewDisposition.Blocked)
                {
                    findings.Add(new QaFindingItem(
                        Guid.NewGuid(),
                        request.ProjectId,
                        QaCategory.Numeric,
                        QaFindingSeverity.Blocking,
                        QaFindingDisposition.Blocked,
                        $"Blocked numeric/table item ({n.BlockReason})",
                        n.Reason,
                        path,
                        n.TargetLocator?.PartUri ?? "/word/document.xml",
                        n.BlockReason,
                        n.Id));
                }
                else if (n.Disposition is NumericReviewDisposition.NeedsManualConfirmation
                         or NumericReviewDisposition.Pending
                         or NumericReviewDisposition.Reopened
                         or NumericReviewDisposition.StaleInvalidated)
                {
                    findings.Add(new QaFindingItem(
                        Guid.NewGuid(),
                        request.ProjectId,
                        QaCategory.Numeric,
                        QaFindingSeverity.Blocking,
                        QaFindingDisposition.Open,
                        $"Unresolved numeric/table review ({n.Disposition})",
                        $"{n.Kind} '{n.SourceRawValue}' -> '{n.SuggestedTargetText}' at '{path}': {n.Reason}",
                        path,
                        n.TargetLocator?.PartUri ?? "/word/document.xml",
                        n.BlockReason != BlockReason.None ? n.BlockReason : BlockReason.RequiresManualConfirmation,
                        n.Id));
                }
                else
                {
                    findings.Add(new QaFindingItem(
                        Guid.NewGuid(),
                        request.ProjectId,
                        QaCategory.Numeric,
                        QaFindingSeverity.Info,
                        QaFindingDisposition.Resolved,
                        $"Numeric/table item {n.Disposition}",
                        $"'{n.SourceRawValue}' -> '{n.ApprovedTargetText}' (TM={n.TmRoute}).",
                        path,
                        n.TargetLocator?.PartUri ?? "/word/document.xml",
                        BlockReason.None,
                        n.Id,
                        $"Disposition={n.Disposition}",
                        "numeric-stage",
                        DateTimeOffset.UtcNow));
                }
            }
        }

        if (request.NumericAnalysis is not null)
        {
            foreach (NumericDecision d in request.NumericAnalysis.Decisions)
            {
                if (coveredDecisionIds.Contains(d.Id))
                {
                    continue;
                }

                string path = d.TargetLocator?.StructuralPath ?? "(nie-decision)";
                if (d.Action is DecisionAction.Blocked or DecisionAction.Review)
                {
                    findings.Add(new QaFindingItem(
                        Guid.NewGuid(),
                        request.ProjectId,
                        QaCategory.Numeric,
                        QaFindingSeverity.Blocking,
                        d.Action == DecisionAction.Blocked ? QaFindingDisposition.Blocked : QaFindingDisposition.Open,
                        $"NIE decision requires resolution ({d.Action})",
                        d.Reason,
                        path,
                        d.TargetLocator?.PartUri ?? "/word/document.xml",
                        d.BlockReason,
                        d.Id));
                }
            }
        }

        if (request.NumericTableQa is not null)
        {
            NumericTableQaReport tqa = request.NumericTableQa;
            if (!tqa.ZeroTableNumericTmPollutionVerified || tqa.TableNumericTmEntryCount > 0)
            {
                findings.Add(new QaFindingItem(
                    Guid.NewGuid(),
                    request.ProjectId,
                    QaCategory.Numeric,
                    QaFindingSeverity.Blocking,
                    QaFindingDisposition.Blocked,
                    "Table-numeric TM pollution detected",
                    $"Table-numeric TM entry count was {tqa.TableNumericTmEntryCount}; pure numeric table cells must never enter general TM.",
                    "(tm-isolation)",
                    null,
                    BlockReason.NumericQaFailed));
            }

            foreach (NumericTableQaCheckItem item in tqa.Items.Where(i => i.Status != QaStatus.Pass))
            {
                findings.Add(new QaFindingItem(
                    Guid.NewGuid(),
                    request.ProjectId,
                    QaCategory.Numeric,
                    QaFindingSeverity.Blocking,
                    item.Status == QaStatus.Blocked ? QaFindingDisposition.Blocked : QaFindingDisposition.Open,
                    $"Independent NIE QA {item.Status} ({item.Kind})",
                    item.Detail,
                    item.StructuralPath,
                    "/word/document.xml",
                    BlockReason.NumericQaFailed,
                    item.ReviewItemId));
            }

            if (tqa.Succeeded && tqa.ZeroTableNumericTmPollutionVerified && tqa.Items.Count > 0)
            {
                findings.Add(new QaFindingItem(
                    Guid.NewGuid(),
                    request.ProjectId,
                    QaCategory.Numeric,
                    QaFindingSeverity.Info,
                    QaFindingDisposition.Resolved,
                    "Independent NIE table QA passed",
                    $"Verified {tqa.PassedCount}/{tqa.TotalItems} numeric/table item(s); table-numeric TM entries = {tqa.TableNumericTmEntryCount}.",
                    tqa.OutputDocxPath,
                    "/word/document.xml",
                    BlockReason.None,
                    null,
                    "Post-update NIE QA PASS",
                    "nie-qa",
                    DateTimeOffset.UtcNow));
            }
        }

        if (request.NumericQa is not null)
        {
            NumericQaReport nqa = request.NumericQa;
            if (!nqa.Succeeded || nqa.DisposedEvents < nqa.TotalExpectedEvents || nqa.FailedCount > 0 || nqa.BlockedCount > 0)
            {
                findings.Add(new QaFindingItem(
                    Guid.NewGuid(),
                    request.ProjectId,
                    QaCategory.Numeric,
                    QaFindingSeverity.Blocking,
                    QaFindingDisposition.Open,
                    $"NIE QA gate failed ({nqa.Status})",
                    $"Disposed {nqa.DisposedEvents}/{nqa.TotalExpectedEvents}, failed={nqa.FailedCount}, blocked={nqa.BlockedCount}. {string.Join("; ", nqa.Errors)}",
                    "(nie-qa)",
                    null,
                    BlockReason.NumericQaFailed));
            }
        }
    }

    private static void CollectTerminologyFindings(AggregateQaRequest request, List<QaFindingItem> findings)
    {
        if (request.Terms is null)
        {
            return;
        }

        foreach (TermEntry term in request.Terms)
        {
            switch (term.Status)
            {
                case TermStatus.ConflictNeedsTranslator:
                    findings.Add(new QaFindingItem(
                        Guid.NewGuid(),
                        request.ProjectId,
                        QaCategory.Terminology,
                        QaFindingSeverity.Blocking,
                        QaFindingDisposition.Open,
                        $"Terminology conflict: {term.SourceTerm}",
                        $"Conflict between candidate translations [{string.Join(", ", term.CandidateTranslations)}] at '{term.EvidenceLocation}'.",
                        term.EvidenceLocation,
                        null,
                        BlockReason.RequiresManualConfirmation,
                        term.Id));
                    break;

                case TermStatus.PendingReview:
                    findings.Add(new QaFindingItem(
                        Guid.NewGuid(),
                        request.ProjectId,
                        QaCategory.Terminology,
                        QaFindingSeverity.Warning,
                        QaFindingDisposition.Open,
                        $"Pending terminology confirmation: {term.SourceTerm} -> {term.PreferredTargetTerm}",
                        $"Exported to Pending-Terms.csv for client/translator confirmation ({term.EvidenceLocation}).",
                        term.EvidenceLocation,
                        null,
                        BlockReason.None,
                        term.Id));
                    break;

                case TermStatus.Confirmed:
                case TermStatus.ExistingConfirmed:
                case TermStatus.Rejected:
                    findings.Add(new QaFindingItem(
                        Guid.NewGuid(),
                        request.ProjectId,
                        QaCategory.Terminology,
                        QaFindingSeverity.Info,
                        QaFindingDisposition.Resolved,
                        $"Terminology {term.Status}: {term.SourceTerm}",
                        $"Selected '{term.PreferredTargetTerm}' ({term.EvidenceLocation}).",
                        term.EvidenceLocation,
                        null,
                        BlockReason.None,
                        term.Id,
                        $"Status={term.Status}",
                        "terms-stage",
                        term.UpdatedAtUtc));
                    break;
            }
        }
    }

    private static void CollectImageFindings(AggregateQaRequest request, List<QaFindingItem> findings)
    {
        IReadOnlyList<ImageReviewItem>? items = request.ImageSession?.Items ?? request.ImageReviewItems;
        if (items is null)
        {
            return;
        }

        foreach (ImageReviewItem img in items)
        {
            string label = img.DocPrName ?? $"docPr#{img.DocPrId}";
            string loc = string.IsNullOrWhiteSpace(img.ContainingBlockPath)
                ? img.DrawingPath
                : $"{img.ContainingBlockPath} -> {img.DrawingPath}";

            if (img.IsBlocked || img.Disposition == ImageReviewDisposition.Blocked)
            {
                string reasons = string.Join("; ", img.BlockReasons.Select(b => $"{b.ReasonCode}: {b.Explanation}"));
                BlockReason primaryBlock = img.BlockReasons.FirstOrDefault()?.BlockReason ?? BlockReason.ProtectedBoundaryCrossed;
                findings.Add(new QaFindingItem(
                    Guid.NewGuid(),
                    request.ProjectId,
                    QaCategory.Image,
                    QaFindingSeverity.Blocking,
                    QaFindingDisposition.Blocked,
                    $"Unsupported/blocked image '{label}'",
                    string.IsNullOrWhiteSpace(reasons) ? "Image cannot be automatically replaced; verify manual handling or waive." : reasons,
                    loc,
                    img.PartUri,
                    primaryBlock,
                    img.Id));
            }
            else if (img.Disposition is ImageReviewDisposition.ReplacementStaged
                     or ImageReviewDisposition.StaleInvalidated
                     or ImageReviewDisposition.Reopened)
            {
                findings.Add(new QaFindingItem(
                    Guid.NewGuid(),
                    request.ProjectId,
                    QaCategory.Image,
                    QaFindingSeverity.Blocking,
                    QaFindingDisposition.Open,
                    $"Unconfirmed image state '{label}' ({img.Disposition})",
                    $"Image '{label}' is in '{img.Disposition}' state and must be confirmed or cleared before formal delivery.",
                    loc,
                    img.PartUri,
                    img.Disposition == ImageReviewDisposition.StaleInvalidated ? BlockReason.ImageHashMismatch : BlockReason.RequiresManualConfirmation,
                    img.Id));
            }
            else
            {
                findings.Add(new QaFindingItem(
                    Guid.NewGuid(),
                    request.ProjectId,
                    QaCategory.Image,
                    QaFindingSeverity.Info,
                    QaFindingDisposition.Resolved,
                    $"Image '{label}' ({img.Disposition})",
                    img.Disposition == ImageReviewDisposition.Pending
                        ? $"Untouched inline image preserved ({img.TargetMediaPartUri})."
                        : $"Confirmed/applied copy-on-write replacement ({img.TargetMediaPartUri}).",
                    loc,
                    img.PartUri,
                    BlockReason.None,
                    img.Id,
                    $"Disposition={img.Disposition}",
                    "image-stage",
                    DateTimeOffset.UtcNow));
            }
        }
    }

    private void CollectStructureFindings(AggregateQaRequest request, List<QaFindingItem> findings)
    {
        DocxStructureInventory? inv = request.StructureInventory;
        if (inv is null && !string.IsNullOrWhiteSpace(request.SourceDocxPath) && File.Exists(request.SourceDocxPath))
        {
            inv = inventoryReader.ReadInventory(request.SourceDocxPath);
        }

        if (inv is not null)
        {
            foreach (string sdkErr in inv.SdkValidationErrors)
            {
                findings.Add(new QaFindingItem(
                    Guid.NewGuid(),
                    request.ProjectId,
                    QaCategory.Structure,
                    QaFindingSeverity.Warning,
                    QaFindingDisposition.Open,
                    "Baseline OpenXML SDK schema notice",
                    sdkErr,
                    "/word/document.xml",
                    "/word/document.xml",
                    BlockReason.None));
            }

            if (request.NewSdkValidationErrors is not null)
            {
                foreach (string newSdkErr in request.NewSdkValidationErrors)
                {
                    findings.Add(new QaFindingItem(
                        Guid.NewGuid(),
                        request.ProjectId,
                        QaCategory.Structure,
                        QaFindingSeverity.Blocking,
                        QaFindingDisposition.Blocked,
                        "OpenXML SDK validation regression",
                        newSdkErr,
                        "/word/document.xml",
                        "/word/document.xml",
                        BlockReason.SdkValidationRegression));
                }
            }

            foreach (UnsupportedBoundaryFinding b in inv.UnsupportedBoundaries)
            {
                if (IsRevisionBoundaryKind(b.Kind))
                {
                    continue;
                }

                findings.Add(new QaFindingItem(
                    Guid.NewGuid(),
                    request.ProjectId,
                    QaCategory.Structure,
                    b.IsBlocking ? QaFindingSeverity.Blocking : QaFindingSeverity.Warning,
                    b.IsBlocking ? QaFindingDisposition.Open : QaFindingDisposition.Open,
                    $"Structure boundary: {b.Kind}",
                    b.Description,
                    b.StructuralPath,
                    b.PartUri,
                    b.IsBlocking ? BlockReason.ProtectedBoundaryCrossed : BlockReason.None));
            }
        }

        DocxTableInventoryReport? tables = request.TableInventory;
        if (tables is null && tableReader is not null && !string.IsNullOrWhiteSpace(request.SourceDocxPath) && File.Exists(request.SourceDocxPath))
        {
            tables = tableReader.ReadTables(request.SourceDocxPath);
        }

        if (tables is not null)
        {
            foreach (TableInventory t in tables.Tables)
            {
                if (t.HasNestedTables)
                {
                    findings.Add(new QaFindingItem(
                        Guid.NewGuid(),
                        request.ProjectId,
                        QaCategory.Structure,
                        QaFindingSeverity.Blocking,
                        QaFindingDisposition.Blocked,
                        $"Nested table unsupported ({t.TableStructuralPath})",
                        "Table contains nested sub-tables and is blocked from automated cell patching.",
                        t.TableStructuralPath,
                        "/word/document.xml",
                        BlockReason.NestedTableUnsupported));
                }

                if (t.HasIrregularGrid)
                {
                    findings.Add(new QaFindingItem(
                        Guid.NewGuid(),
                        request.ProjectId,
                        QaCategory.Structure,
                        QaFindingSeverity.Blocking,
                        QaFindingDisposition.Blocked,
                        $"Irregular table grid ({t.TableStructuralPath})",
                        "Table row cell spans do not match grid column counts and require manual handling.",
                        t.TableStructuralPath,
                        "/word/document.xml",
                        BlockReason.IrregularTableGrid));
                }
            }
        }
    }

    private void CollectRevisionFindings(AggregateQaRequest request, List<QaFindingItem> findings)
    {
        RevisionProjectionResult? proj = request.RevisionProjection;
        if (proj is null && !string.IsNullOrWhiteSpace(request.SourceDocxPath) && File.Exists(request.SourceDocxPath))
        {
            proj = revisionProjector.ProjectRevisions(request.SourceDocxPath);
        }

        if (proj is null)
        {
            return;
        }

        foreach (UnsupportedBoundaryFinding ur in proj.UnsupportedRevisions)
        {
            findings.Add(new QaFindingItem(
                Guid.NewGuid(),
                request.ProjectId,
                QaCategory.Revision,
                ur.IsBlocking ? QaFindingSeverity.Blocking : QaFindingSeverity.Warning,
                ur.IsBlocking ? QaFindingDisposition.Blocked : QaFindingDisposition.Open,
                $"Unsupported tracked revision: {ur.Kind}",
                ur.Description,
                ur.StructuralPath,
                ur.PartUri,
                ur.IsBlocking ? BlockReason.UnsupportedRevision : BlockReason.None));
        }

        int simpleRevisionBlocks = proj.Blocks.Count(b => b.HasSimpleInsertions || b.HasSimpleDeletions);
        if (simpleRevisionBlocks > 0)
        {
            if (request.PreExistingRevisionsAcknowledged)
            {
                findings.Add(new QaFindingItem(
                    Guid.NewGuid(),
                    request.ProjectId,
                    QaCategory.Revision,
                    QaFindingSeverity.Info,
                    QaFindingDisposition.Resolved,
                    "Tracked revisions baseline acknowledged",
                    $"Verified {simpleRevisionBlocks} block(s) with simple w:ins/w:del tracked revisions; baseline policy acknowledged.",
                    "/word/document.xml",
                    "/word/document.xml",
                    BlockReason.None,
                    null,
                    "Baseline revision policy acknowledged",
                    "revision-stage",
                    DateTimeOffset.UtcNow));
            }
            else
            {
                findings.Add(new QaFindingItem(
                    Guid.NewGuid(),
                    request.ProjectId,
                    QaCategory.Revision,
                    QaFindingSeverity.Blocking,
                    QaFindingDisposition.Open,
                    "Tracked revisions require baseline/Accept-Reject verification",
                    $"Found {simpleRevisionBlocks} block(s) carrying w:ins/w:del revisions; confirm baseline or Word Accept/Reject projection before delivery.",
                    "/word/document.xml",
                    "/word/document.xml",
                    BlockReason.PreExistingRevisionsRequireBaseline));
            }
        }
    }

    private static void CollectLayoutFindings(AggregateQaRequest request, List<QaFindingItem> findings)
    {
        bool hasExplicitLayout = request.AdditionalFindings?.Any(f => f.Category == QaCategory.Layout) == true;
        if (hasExplicitLayout)
        {
            return;
        }

        if (request.LayoutVerificationCompleted)
        {
            findings.Add(new QaFindingItem(
                Guid.NewGuid(),
                request.ProjectId,
                QaCategory.Layout,
                QaFindingSeverity.Info,
                QaFindingDisposition.Resolved,
                "Word visual layout & page-flow verified",
                request.LayoutVerificationNote ?? "Translator visual inspection and Windows Word layout check completed.",
                "(document-layout)",
                "/word/document.xml",
                BlockReason.None,
                null,
                request.LayoutVerificationNote ?? "Verified in Windows Word",
                "layout-check",
                DateTimeOffset.UtcNow));
        }
        else
        {
            findings.Add(new QaFindingItem(
                Guid.NewGuid(),
                request.ProjectId,
                QaCategory.Layout,
                QaFindingSeverity.Blocking,
                QaFindingDisposition.Open,
                "Layout & Word page-flow verification pending",
                "Open output DOCX in Windows Word, inspect page breaks, table alignment, image placement, and Accept/Reject rendering before formal delivery.",
                "(document-layout)",
                "/word/document.xml",
                BlockReason.RequiresManualConfirmation));
        }
    }

    private static QaAggregateReport BuildReport(Guid projectId, List<QaFindingItem> findings, Guid? existingReportId = null)
    {
        int blockingOpen = findings.Count(f => f.IsUnresolvedBlocker);
        int warningOpen = findings.Count(f => f.Severity == QaFindingSeverity.Warning && f.Disposition == QaFindingDisposition.Open);
        int resolved = findings.Count(f => f.Disposition is QaFindingDisposition.Resolved or QaFindingDisposition.Waived);

        var summaries = Enum.GetValues<QaCategory>()
            .Select(cat =>
            {
                List<QaFindingItem> catItems = findings.Where(f => f.Category == cat).ToList();
                return new QaCategorySummary(
                    Category: cat,
                    TotalCount: catItems.Count,
                    BlockingOpenCount: catItems.Count(f => f.IsUnresolvedBlocker),
                    WarningOpenCount: catItems.Count(f => f.Severity == QaFindingSeverity.Warning && f.Disposition == QaFindingDisposition.Open),
                    ResolvedOrWaivedCount: catItems.Count(f => f.Disposition is QaFindingDisposition.Resolved or QaFindingDisposition.Waived));
            })
            .ToArray();

        bool canPublish = blockingOpen == 0;
        string summaryText = canPublish
            ? $"READY FOR FORMAL DELIVERY • 0 unresolved blockers • {warningOpen} warning(s) • {resolved} resolved"
            : $"BLOCKED FOR FORMAL DELIVERY • {blockingOpen} unresolved blocker(s) • {warningOpen} warning(s) • {resolved} resolved";

        return new QaAggregateReport(
            ReportId: existingReportId ?? Guid.NewGuid(),
            ProjectId: projectId,
            GeneratedAtUtc: DateTimeOffset.UtcNow,
            Findings: findings,
            BlockingOpenCount: blockingOpen,
            WarningCount: warningOpen,
            ResolvedCount: resolved,
            CanPublishFormalDelivery: canPublish,
            CategorySummaries: summaries,
            Summary: summaryText);
    }

    private static ChangeReportDocument BuildChangeReport(
        PublishDeliveryBundleRequest request,
        DateTimeOffset generatedAtUtc,
        string sourceDocxPath,
        string sourceSha,
        string outputDocxPath,
        string outputSha,
        IReadOnlyList<PartHashComparison> partHashes)
    {
        var entries = new List<ChangeReportEntry>();

        if (request.TextReviewItems is not null)
        {
            foreach (TextReviewItem t in request.TextReviewItems)
            {
                entries.Add(new ChangeReportEntry(
                    "Text",
                    t.StructuralPath,
                    t.OperationKind.ToString(),
                    t.Disposition.ToString(),
                    t.OldEnText,
                    t.SuggestedEnText,
                    $"Confidence={t.Confidence:P0}, Rev=#{t.RevisionNo}"));
            }
        }

        if (request.NumericReviewItems is not null)
        {
            foreach (NumericTableReviewItem n in request.NumericReviewItems)
            {
                entries.Add(new ChangeReportEntry(
                    "Numeric",
                    n.TargetLocator?.StructuralPath ?? n.TableStructure?.CellStructuralPath ?? "(numeric)",
                    n.Kind.ToString(),
                    n.Disposition.ToString(),
                    n.OldEnRawValue,
                    n.ApprovedTargetText,
                    $"TM={n.TmRoute}; {n.Reason}"));
            }
        }

        if (request.ImageReviewItems is not null)
        {
            foreach (ImageReviewItem img in request.ImageReviewItems)
            {
                entries.Add(new ChangeReportEntry(
                    "Image",
                    img.DrawingPath,
                    img.ObjectKind.ToString(),
                    img.Disposition.ToString(),
                    img.TargetMediaPartUri ?? "(none)",
                    img.AfterPreview?.SourceUriOrPath ?? "(unchanged)",
                    img.RelationshipGraphSummary));
            }
        }

        if (request.Terms is not null)
        {
            foreach (TermEntry term in request.Terms)
            {
                entries.Add(new ChangeReportEntry(
                    "Terminology",
                    term.EvidenceLocation,
                    term.Provenance.ToString(),
                    term.Status.ToString(),
                    term.SourceTerm,
                    term.PreferredTargetTerm,
                    term.SourceContext));
            }
        }

        if (request.Alignment is not null && entries.Count == 0)
        {
            foreach (AlignmentCandidate c in request.Alignment.Items.Where(i => i.Kind != DiffKind.Unchanged))
            {
                string path = c.OldEnBlocks.FirstOrDefault()?.StructuralPath
                    ?? c.NewZhBlocks.FirstOrDefault()?.StructuralPath
                    ?? "(alignment)";
                entries.Add(new ChangeReportEntry(
                    "Alignment",
                    path,
                    c.Kind.ToString(),
                    c.Status.ToString(),
                    string.Join(" ", c.OldEnBlocks.Select(b => b.Text)),
                    string.Join(" ", c.NewZhBlocks.Select(b => b.Text)),
                    c.Reason));
            }
        }

        return new ChangeReportDocument(
            ProjectId: request.ProjectId,
            BatchName: request.BatchName,
            Mode: request.Mode,
            GeneratedAtUtc: generatedAtUtc,
            SourceDocxPath: sourceDocxPath,
            SourceSha256: sourceSha,
            OutputDocxPath: outputDocxPath,
            OutputSha256: outputSha,
            TotalChanges: entries.Count,
            BlockingOpenCount: request.QaReport.BlockingOpenCount,
            WarningCount: request.QaReport.WarningCount,
            ResolvedCount: request.QaReport.ResolvedCount,
            Changes: entries,
            PartHashDiffs: partHashes);
    }

    private static string BuildChangeReportMarkdown(ChangeReportDocument doc, QaAggregateReport qa, bool isDraftOnly)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"# DeltaCAT Delivery Change & QA Report — {doc.BatchName}");
        sb.AppendLine();
        sb.AppendLine($"- **Generated (UTC):** {doc.GeneratedAtUtc:O}");
        sb.AppendLine($"- **Delivery Status:** {(isDraftOnly ? "DRAFT (Unresolved blockers present)" : "FORMAL DELIVERY")}");
        sb.AppendLine($"- **Output Mode:** {doc.Mode}");
        sb.AppendLine($"- **Source DOCX:** `{doc.SourceDocxPath}` (`{doc.SourceSha256}`)");
        sb.AppendLine($"- **Output DOCX:** `{doc.OutputDocxPath}` (`{doc.OutputSha256}`)");
        sb.AppendLine($"- **QA Summary:** {qa.Summary}");
        sb.AppendLine();
        sb.AppendLine("## QA Category Breakdown");
        sb.AppendLine("| Category | Total | Blocking Open | Warnings | Resolved/Waived |");
        sb.AppendLine("|---|---:|---:|---:|---:|");
        foreach (QaCategorySummary s in qa.CategorySummaries)
        {
            sb.AppendLine($"| {s.Category} | {s.TotalCount} | {s.BlockingOpenCount} | {s.WarningOpenCount} | {s.ResolvedOrWaivedCount} |");
        }

        sb.AppendLine();
        sb.AppendLine("## Itemized Changes");
        if (doc.Changes.Count == 0)
        {
            sb.AppendLine("No itemized changes recorded.");
        }
        else
        {
            sb.AppendLine("| Category | Location | Kind | Status | Before | After |");
            sb.AppendLine("|---|---|---|---|---|---|");
            foreach (ChangeReportEntry c in doc.Changes)
            {
                sb.AppendLine(
                    $"| {EscapeMd(c.Category)} | `{EscapeMd(c.StructuralPath)}` | {EscapeMd(c.ActionOrKind)} | {EscapeMd(c.Status)} | {EscapeMd(Truncate(c.BeforeSummary, 60))} | {EscapeMd(Truncate(c.AfterSummary, 60))} |");
            }
        }

        sb.AppendLine();
        sb.AppendLine("## Unresolved Warnings / Resolved Blockers");
        foreach (QaFindingItem f in qa.Findings.Where(f => f.Severity != QaFindingSeverity.Info || f.ResolutionNote is not null))
        {
            sb.AppendLine(
                $"- **[{f.Category}] [{f.Severity}/{f.Disposition}]** `{f.StructuralPath}` — {f.Title}: {f.Detail}" +
                (string.IsNullOrWhiteSpace(f.ResolutionNote) ? string.Empty : $" *(Resolution: {f.ResolutionNote} by {f.ResolvedBy})*"));
        }

        return sb.ToString();
    }

    private DeliveryBundleArtifact BuildArtifactFromFile(
        DeliveryArtifactKind kind,
        string relativePath,
        string finalFullPath,
        string stagedFilePath,
        string contentType)
    {
        string sha = hasher.ComputeSha256(stagedFilePath);
        long size = new FileInfo(stagedFilePath).Length;
        return BuildArtifact(kind, relativePath, finalFullPath, sha, size, contentType);
    }

    private static DeliveryBundleArtifact BuildArtifact(
        DeliveryArtifactKind kind,
        string relativePath,
        string finalFullPath,
        string sha256,
        long byteSize,
        string contentType) =>
        new(kind, relativePath, finalFullPath, sha256, byteSize, contentType);

    private static bool IsRevisionBoundaryKind(UnsupportedBoundaryKind kind) =>
        kind is UnsupportedBoundaryKind.MoveRevision
            or UnsupportedBoundaryKind.FormattingRevision
            or UnsupportedBoundaryKind.SectionRevision
            or UnsupportedBoundaryKind.ParagraphMarkRevision
            or UnsupportedBoundaryKind.UnknownRevision;

    private static string EscapeMd(string value) =>
        (value ?? string.Empty).Replace("|", "\\|", StringComparison.Ordinal).Replace("\r", " ", StringComparison.Ordinal).Replace("\n", " ", StringComparison.Ordinal);

    private static string Truncate(string value, int maxLen) =>
        value.Length <= maxLen ? value : value[..maxLen] + "...";

    private static void CleanupDirectory(string dir)
    {
        if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir))
        {
            return;
        }
        try
        {
            Directory.Delete(dir, recursive: true);
        }
        catch
        {
            // Best-effort cleanup.
        }
    }

    private static PublishDeliveryBundleResult BlockedBundle(
        string bundleDir,
        string stagingDir,
        bool stagingCleaned,
        bool rollbackPerformed,
        string preSha,
        string postSha,
        IReadOnlyList<BlockReason> reasons,
        IReadOnlyList<string> errors,
        string? backupDir = null)
    {
        if (!string.IsNullOrWhiteSpace(backupDir))
        {
            CleanupDirectory(backupDir);
        }
        if (!stagingCleaned && !string.IsNullOrWhiteSpace(stagingDir))
        {
            CleanupDirectory(stagingDir);
            stagingCleaned = !Directory.Exists(stagingDir);
        }

        return new PublishDeliveryBundleResult(
            Succeeded: false,
            Status: "BLOCKED",
            BundleDirectory: bundleDir,
            StagingDirectoryUsed: stagingDir,
            StagingCleanedUp: stagingCleaned,
            RollbackPerformed: rollbackPerformed,
            SourcePreSha256: preSha,
            SourcePostSha256: postSha,
            Manifest: null,
            Snapshot: null,
            BlockReasons: reasons,
            Errors: errors,
            AuditEvents: []);
    }
}
