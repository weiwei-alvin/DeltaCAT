using System.Security.Cryptography;
using System.Text;
using DeltaCAT.Domain;

namespace DeltaCAT.Application;

public interface IBatchReusePricingRepository
{
    void SaveBatchLineage(BatchLineageRecord batch, IEnumerable<AuditEventRecord> audits);
    IReadOnlyList<BatchLineageRecord> GetBatches(Guid projectId);

    void SaveBatchSnapshot(BatchSnapshotRecord snapshot, IEnumerable<AuditEventRecord> audits);
    IReadOnlyList<BatchSnapshotRecord> GetBatchSnapshots(Guid projectId);

    void SavePricingPolicy(PricingPolicyVersion policy, IEnumerable<AuditEventRecord> audits);
    IReadOnlyList<PricingPolicyVersion> GetPricingPolicies(Guid projectId);

    void SavePricingLedger(BatchDiffPricingSummary ledger, IEnumerable<AuditEventRecord> audits);
    IReadOnlyList<BatchDiffPricingSummary> GetPricingLedgers(Guid projectId);

    void SaveSnapshotRollback(
        SnapshotRollbackRecord rollback,
        BatchSnapshotRecord restoredSnapshot,
        BatchSnapshotRecord? deactivatedSnapshot,
        BatchLineageRecord? updatedBatch,
        IEnumerable<AuditEventRecord> audits);
    IReadOnlyList<SnapshotRollbackRecord> GetSnapshotRollbacks(Guid projectId);
}

public sealed record AcceptSnapshotResult(
    bool Succeeded,
    BatchSnapshotRecord? Snapshot,
    AuditEventRecord? AuditEvent,
    IReadOnlyList<BlockReason> BlockReasons,
    string Message);

public sealed record ConfirmPricingPolicyResult(
    bool Succeeded,
    PricingPolicyVersion? Policy,
    AuditEventRecord? AuditEvent,
    IReadOnlyList<BlockReason> BlockReasons,
    string Message);

public sealed record CreateNextBatchRequest(
    Guid ProjectId,
    string NewBatchName,
    string Actor,
    BatchSnapshotRecord? SelectedBaselineSnapshot,
    PricingPolicyVersion? PricingPolicy,
    AlignmentReport? NewAlignmentReport,
    string? NewZhDocxPath = null,
    string? NewBatchOutputDocxPath = null,
    string? NewBatchManifestPath = null,
    bool VerifyBaselineDocxOnDisk = true,
    bool VerifyNewZhRevisionsOnDisk = true);

public sealed record CreateNextBatchResult(
    bool Succeeded,
    string Status,
    BatchLineageRecord? NewBatch,
    BatchSnapshotRecord? NewBatchSnapshot,
    BatchDiffPricingSummary? PricingSummary,
    IReadOnlyList<BlockReason> BlockReasons,
    IReadOnlyList<string> Errors,
    IReadOnlyList<AuditEventRecord> AuditEvents);

public sealed record RollbackSnapshotRequest(
    Guid ProjectId,
    Guid TargetSnapshotId,
    IReadOnlyList<BatchSnapshotRecord> KnownSnapshots,
    BatchLineageRecord? ActiveBatch,
    string Reason,
    string Actor,
    bool VerifyTargetDocxOnDisk = true);

public sealed record RollbackSnapshotResult(
    bool Succeeded,
    string Status,
    SnapshotRollbackRecord? RollbackRecord,
    BatchSnapshotRecord? RestoredSnapshot,
    BatchSnapshotRecord? DeactivatedSnapshot,
    BatchLineageRecord? UpdatedBatch,
    IReadOnlyList<BlockReason> BlockReasons,
    IReadOnlyList<string> Errors,
    IReadOnlyList<AuditEventRecord> AuditEvents);

public sealed class NextBatchReuseAndPricingUseCase(
    IFileHasher hasher,
    IRevisionProjector revisionProjector)
{
    public AcceptSnapshotResult AcceptBaselineSnapshot(
        BatchSnapshotRecord candidate,
        string acceptedBy,
        bool verifyDocxOnDisk = true)
    {
        ArgumentNullException.ThrowIfNull(candidate);

        if (string.IsNullOrWhiteSpace(acceptedBy))
        {
            return new AcceptSnapshotResult(
                false,
                candidate,
                null,
                [BlockReason.RequiresManualConfirmation],
                "AcceptedBy actor is required to accept a baseline snapshot.");
        }

        if (candidate.ContainsUnacceptedRevisions || candidate.UnacceptedRevisionCount > 0)
        {
            return new AcceptSnapshotResult(
                false,
                candidate,
                null,
                [BlockReason.PreExistingRevisionsRequireBaseline],
                $"Snapshot '{candidate.SnapshotLabel}' contains {Math.Max(1, candidate.UnacceptedRevisionCount)} unaccepted revision(s); revisions are never silently accepted.");
        }

        if (verifyDocxOnDisk && !string.IsNullOrWhiteSpace(candidate.DocxPath))
        {
            if (!File.Exists(candidate.DocxPath))
            {
                return new AcceptSnapshotResult(
                    false,
                    candidate,
                    null,
                    [BlockReason.FileNotFound],
                    $"Baseline snapshot DOCX not found at '{candidate.DocxPath}'.");
            }

            string liveSha = hasher.ComputeSha256(candidate.DocxPath);
            if (!string.IsNullOrWhiteSpace(candidate.DocxSha256) &&
                !string.Equals(liveSha, candidate.DocxSha256, StringComparison.OrdinalIgnoreCase))
            {
                return new AcceptSnapshotResult(
                    false,
                    candidate,
                    null,
                    [BlockReason.SourceHashDrift],
                    $"Baseline snapshot DOCX SHA-256 drift detected: expected '{candidate.DocxSha256}', live '{liveSha}'.");
            }

            RevisionProjectionResult proj = revisionProjector.ProjectRevisions(candidate.DocxPath);
            int revCount = CountUnacceptedRevisions(proj);
            if (revCount > 0 || proj.HasBlockingRevisions)
            {
                return new AcceptSnapshotResult(
                    false,
                    candidate,
                    null,
                    [BlockReason.PreExistingRevisionsRequireBaseline],
                    $"Baseline DOCX '{candidate.DocxPath}' has {revCount} unaccepted Tracked Revision(s); explicit Word acceptance is required before snapshotting.");
            }
        }

        DateTimeOffset now = DateTimeOffset.UtcNow;
        BatchSnapshotRecord accepted = candidate with
        {
            Status = BatchSnapshotStatus.Accepted,
            IsExplicitlyAccepted = true,
            AcceptedBy = acceptedBy.Trim(),
            AcceptedAtUtc = now,
            ContainsUnacceptedRevisions = false,
            UnacceptedRevisionCount = 0,
            IsActive = true
        };
        accepted = accepted with
        {
            StateSha256 = ComputeSnapshotStateSha256(accepted)
        };

        var audit = new AuditEventRecord(
            Id: Guid.NewGuid(),
            ProjectId: accepted.ProjectId,
            EntityId: accepted.SnapshotId,
            Action: "BATCH_SNAPSHOT_ACCEPTED",
            Actor: acceptedBy.Trim(),
            TimeUtc: now,
            BeforeHash: candidate.StateSha256,
            AfterHash: accepted.StateSha256);

        return new AcceptSnapshotResult(
            true,
            accepted,
            audit,
            [],
            $"Baseline snapshot '{accepted.SnapshotLabel}' explicitly accepted by {accepted.AcceptedBy}.");
    }

    public ConfirmPricingPolicyResult ConfirmPricingPolicy(
        PricingPolicyVersion draftPolicy,
        string confirmedBy)
    {
        ArgumentNullException.ThrowIfNull(draftPolicy);

        if (string.IsNullOrWhiteSpace(confirmedBy))
        {
            return new ConfirmPricingPolicyResult(
                false,
                draftPolicy,
                null,
                [BlockReason.UnconfirmedPricingPolicy, BlockReason.UnapprovedPolicyRule],
                "Client confirmation actor (ConfirmedBy) is required before activating a pricing policy.");
        }

        if (string.IsNullOrWhiteSpace(draftPolicy.PolicyVersion) ||
            string.IsNullOrWhiteSpace(draftPolicy.Currency) ||
            string.IsNullOrWhiteSpace(draftPolicy.Unit))
        {
            return new ConfirmPricingPolicyResult(
                false,
                draftPolicy,
                null,
                [BlockReason.UnconfirmedPricingPolicy],
                "PolicyVersion, Currency, and Unit are required.");
        }

        if (draftPolicy.ReusedConfirmedRate < 0 ||
            draftPolicy.AddedRate < 0 ||
            draftPolicy.ModifiedRate < 0 ||
            draftPolicy.DeletedRate < 0 ||
            draftPolicy.RepeatedRate < 0)
        {
            return new ConfirmPricingPolicyResult(
                false,
                draftPolicy,
                null,
                [BlockReason.UnconfirmedPricingPolicy],
                "Pricing rates cannot be negative.");
        }

        DateTimeOffset now = DateTimeOffset.UtcNow;
        PricingPolicyVersion confirmed = draftPolicy with
        {
            IsClientConfirmed = true,
            ConfirmedBy = confirmedBy.Trim(),
            ConfirmedAtUtc = now
        };

        var audit = new AuditEventRecord(
            Id: Guid.NewGuid(),
            ProjectId: confirmed.ProjectId,
            EntityId: confirmed.PolicyId,
            Action: "PRICING_POLICY_CONFIRMED",
            Actor: confirmed.ConfirmedBy!,
            TimeUtc: now,
            BeforeHash: draftPolicy.IsClientConfirmed ? "Confirmed" : "Unconfirmed",
            AfterHash: $"{confirmed.PolicyVersion}:{confirmed.Currency}");

        return new ConfirmPricingPolicyResult(
            true,
            confirmed,
            audit,
            [],
            $"Pricing policy '{confirmed.PolicyVersion}' ({confirmed.Currency}) confirmed by {confirmed.ConfirmedBy}.");
    }

    public CreateNextBatchResult CreateNextBatchAndComputePricing(CreateNextBatchRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        var reasons = new List<BlockReason>();
        var errors = new List<string>();

        if (string.IsNullOrWhiteSpace(request.NewBatchName))
        {
            reasons.Add(BlockReason.MissingPrerequisite);
            errors.Add("New batch name is required.");
        }

        if (string.IsNullOrWhiteSpace(request.Actor))
        {
            reasons.Add(BlockReason.RequiresManualConfirmation);
            errors.Add("Actor is required to initialize next batch.");
        }

        BatchSnapshotRecord? baseline = request.SelectedBaselineSnapshot;
        if (baseline is null)
        {
            reasons.Add(BlockReason.MissingPrerequisite);
            errors.Add("An explicitly selected prior batch snapshot is required as baseline.");
            return BlockedBatch(reasons, errors);
        }

        if (baseline.ProjectId != request.ProjectId)
        {
            reasons.Add(BlockReason.MissingPrerequisite);
            errors.Add($"Baseline snapshot '{baseline.SnapshotId}' belongs to a different project.");
            return BlockedBatch(reasons, errors);
        }

        if (!baseline.IsExplicitlyAccepted ||
            baseline.Status != BatchSnapshotStatus.Accepted ||
            string.IsNullOrWhiteSpace(baseline.AcceptedBy))
        {
            reasons.Add(BlockReason.UnacceptedBaselineSnapshot);
            errors.Add($"Baseline snapshot '{baseline.SnapshotLabel}' is not explicitly accepted (Status={baseline.Status}).");
        }

        if (baseline.ContainsUnacceptedRevisions || baseline.UnacceptedRevisionCount > 0)
        {
            reasons.Add(BlockReason.PreExistingRevisionsRequireBaseline);
            errors.Add($"Baseline snapshot '{baseline.SnapshotLabel}' contains unaccepted revisions ({Math.Max(1, baseline.UnacceptedRevisionCount)}); unaccepted revisions are never silently accepted.");
        }

        if (request.VerifyBaselineDocxOnDisk && !string.IsNullOrWhiteSpace(baseline.DocxPath))
        {
            if (!File.Exists(baseline.DocxPath))
            {
                reasons.Add(BlockReason.FileNotFound);
                errors.Add($"Baseline snapshot DOCX not found at '{baseline.DocxPath}'.");
            }
            else
            {
                string liveSha = hasher.ComputeSha256(baseline.DocxPath);
                if (!string.IsNullOrWhiteSpace(baseline.DocxSha256) &&
                    !string.Equals(liveSha, baseline.DocxSha256, StringComparison.OrdinalIgnoreCase))
                {
                    reasons.Add(BlockReason.SourceHashDrift);
                    errors.Add($"Baseline DOCX SHA-256 drift detected: expected '{baseline.DocxSha256}', live '{liveSha}'.");
                }

                RevisionProjectionResult baselineProj = revisionProjector.ProjectRevisions(baseline.DocxPath);
                int baselineRevCount = CountUnacceptedRevisions(baselineProj);
                if (baselineRevCount > 0 || baselineProj.HasBlockingRevisions)
                {
                    reasons.Add(BlockReason.PreExistingRevisionsRequireBaseline);
                    errors.Add($"Baseline DOCX '{baseline.DocxPath}' contains {baselineRevCount} unaccepted revision(s); explicit acceptance in Word is required.");
                }
            }
        }

        if (request.VerifyNewZhRevisionsOnDisk &&
            !string.IsNullOrWhiteSpace(request.NewZhDocxPath) &&
            File.Exists(request.NewZhDocxPath))
        {
            RevisionProjectionResult newZhProj = revisionProjector.ProjectRevisions(request.NewZhDocxPath);
            int newZhRevCount = CountUnacceptedRevisions(newZhProj);
            if (newZhRevCount > 0 || newZhProj.HasBlockingRevisions)
            {
                reasons.Add(BlockReason.PreExistingRevisionsRequireBaseline);
                errors.Add($"Incoming new_zh DOCX '{request.NewZhDocxPath}' contains {newZhRevCount} unaccepted revision(s); revisions are never silently accepted.");
            }
        }

        PricingPolicyVersion? policy = request.PricingPolicy;
        if (policy is null ||
            !policy.IsClientConfirmed ||
            string.IsNullOrWhiteSpace(policy.PolicyVersion) ||
            string.IsNullOrWhiteSpace(policy.ConfirmedBy))
        {
            reasons.Add(BlockReason.UnconfirmedPricingPolicy);
            reasons.Add(BlockReason.UnapprovedPolicyRule);
            errors.Add("A client-confirmed pricing policy version is required before computing batch diff pricing.");
        }

        if (request.NewAlignmentReport is null)
        {
            reasons.Add(BlockReason.MissingPrerequisite);
            errors.Add("An alignment report for the new batch is required.");
        }
        else if (request.NewAlignmentReport.GlobalBlockReasons.Count > 0)
        {
            reasons.AddRange(request.NewAlignmentReport.GlobalBlockReasons);
            errors.Add($"New batch alignment has global block reason(s): {string.Join(", ", request.NewAlignmentReport.GlobalBlockReasons)}.");
        }

        if (reasons.Count > 0)
        {
            return BlockedBatch(reasons, errors);
        }

        // Safe to compute deterministic reuse + itemized diff pricing.
        AlignmentReport alignment = request.NewAlignmentReport!;
        PricingPolicyVersion confirmedPolicy = policy!;
        DateTimeOffset now = DateTimeOffset.UtcNow;
        Guid newBatchId = Guid.NewGuid();
        string actor = request.Actor.Trim();

        Dictionary<string, ConfirmedCarryForwardUnit> bySourceHash = new(StringComparer.OrdinalIgnoreCase);
        Dictionary<string, ConfirmedCarryForwardUnit> byPath = new(StringComparer.OrdinalIgnoreCase);
        HashSet<string> baselineConfirmedHashes = new(StringComparer.OrdinalIgnoreCase);

        foreach (ConfirmedCarryForwardUnit unit in baseline.ConfirmedUnits)
        {
            if (!string.IsNullOrWhiteSpace(unit.SourceZhHash))
            {
                bySourceHash.TryAdd(unit.SourceZhHash, unit);
                baselineConfirmedHashes.Add(unit.SourceZhHash);
            }
            if (!string.IsNullOrWhiteSpace(unit.StructuralPath))
            {
                byPath.TryAdd(unit.StructuralPath, unit);
            }
        }

        var carriedForwardUnits = new List<ConfirmedCarryForwardUnit>();
        var lineItems = new List<TraceablePricingLineItem>();
        var seenBillableHashes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seenReusedHashes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seenDiffIds = new HashSet<Guid>();

        int reusedCount = 0;
        int addedCount = 0;
        int modifiedCount = 0;
        int deletedCount = 0;
        int repeatedCount = 0;

        foreach (AlignmentCandidate candidate in alignment.Items)
        {
            if (candidate.Kind == DiffKind.Excluded || candidate.Status == AlignmentStatus.Excluded)
            {
                continue;
            }

            if (candidate.Kind == DiffKind.Blocked && candidate.BlockReason != BlockReason.DuplicateParagraphBlocked)
            {
                BlockReason block = candidate.BlockReason == BlockReason.None
                    ? BlockReason.RequiresManualConfirmation
                    : candidate.BlockReason;
                reasons.Add(block);
                errors.Add($"Diff '{candidate.DiffId}' is blocked ({block}): resolve before pricing batch.");
                continue;
            }

            if (!seenDiffIds.Add(candidate.DiffId))
            {
                continue;
            }

            string sourceText = candidate.NewZhBlocks.Count > 0
                ? string.Join("\n", candidate.NewZhBlocks.Select(b => b.Text))
                : string.Join("\n", candidate.OldZhBlocks.Select(b => b.Text));

            string sourceHash = candidate.NewZhBlocks.Count == 1 && !string.IsNullOrWhiteSpace(candidate.NewZhBlocks[0].TextHash)
                ? candidate.NewZhBlocks[0].TextHash
                : (candidate.OldZhBlocks.Count == 1 && !string.IsNullOrWhiteSpace(candidate.OldZhBlocks[0].TextHash) && candidate.Kind == DiffKind.Deleted
                    ? candidate.OldZhBlocks[0].TextHash
                    : ComputeTextSha256(sourceText));

            string structuralPath = candidate.NewZhBlocks.FirstOrDefault()?.StructuralPath
                ?? candidate.OldZhBlocks.FirstOrDefault()?.StructuralPath
                ?? candidate.OldEnBlocks.FirstOrDefault()?.StructuralPath
                ?? "(unknown)";

            string preview = sourceText.Length > 72 ? sourceText[..72] + "..." : sourceText;

            if (candidate.Kind == DiffKind.Unchanged)
            {
                string oldZhHash = candidate.OldZhBlocks.FirstOrDefault()?.TextHash ?? sourceHash;
                string oldPath = candidate.OldZhBlocks.FirstOrDefault()?.StructuralPath ?? structuralPath;

                ConfirmedCarryForwardUnit? matchedBaseline =
                    (bySourceHash.TryGetValue(oldZhHash, out var byH) ? byH : null)
                    ?? (byPath.TryGetValue(oldPath, out var byP) ? byP : null);

                bool isFirstCarryForward = seenReusedHashes.Add(sourceHash);

                if (matchedBaseline is not null || isFirstCarryForward)
                {
                    string approvedEn = matchedBaseline?.ApprovedEnText
                        ?? string.Join("\n", candidate.OldEnBlocks.Select(b => b.Text));
                    string approvedEnHash = matchedBaseline?.ApprovedEnHash
                        ?? ComputeTextSha256(approvedEn);

                    var carried = new ConfirmedCarryForwardUnit(
                        UnitId: Guid.NewGuid(),
                        BaselineSnapshotId: baseline.SnapshotId,
                        SourceDiffId: candidate.DiffId,
                        StructuralPath: structuralPath,
                        SourceZhText: sourceText,
                        SourceZhHash: sourceHash,
                        ApprovedEnText: approvedEn,
                        ApprovedEnHash: approvedEnHash,
                        ApprovedBy: matchedBaseline?.ApprovedBy ?? baseline.AcceptedBy!,
                        ConfirmedAtUtc: matchedBaseline?.ConfirmedAtUtc ?? baseline.AcceptedAtUtc ?? baseline.CreatedAtUtc,
                        IsLockedCarriedForward: true);

                    carriedForwardUnits.Add(carried);
                    reusedCount++;

                    decimal rate = confirmedPolicy.ReusedConfirmedRate;
                    lineItems.Add(new TraceablePricingLineItem(
                        ChargeItemId: Guid.NewGuid(),
                        BatchId: newBatchId,
                        ProjectId: request.ProjectId,
                        DiffId: candidate.DiffId,
                        Category: DiffPricingCategory.ReusedConfirmed,
                        SourceDiffKind: candidate.Kind,
                        SourceStructuralPath: structuralPath,
                        SourceTextPreview: preview,
                        SourceTextHash: sourceHash,
                        Unit: confirmedPolicy.Unit,
                        Quantity: 1m,
                        Rate: rate,
                        Amount: rate,
                        Currency: confirmedPolicy.Currency,
                        PolicyVersion: confirmedPolicy.PolicyVersion,
                        ClientConfirmedPolicyId: confirmedPolicy.PolicyId,
                        BaselineSnapshotId: baseline.SnapshotId,
                        IsCarriedForwardReuse: true,
                        TraceNote: $"Carried forward from accepted baseline snapshot '{baseline.SnapshotLabel}' ({baseline.SnapshotId:N}); policy {confirmedPolicy.PolicyVersion}."));
                }
                else
                {
                    repeatedCount++;
                    decimal rate = confirmedPolicy.RepeatedRate;
                    lineItems.Add(new TraceablePricingLineItem(
                        ChargeItemId: Guid.NewGuid(),
                        BatchId: newBatchId,
                        ProjectId: request.ProjectId,
                        DiffId: candidate.DiffId,
                        Category: DiffPricingCategory.Repeated,
                        SourceDiffKind: candidate.Kind,
                        SourceStructuralPath: structuralPath,
                        SourceTextPreview: preview,
                        SourceTextHash: sourceHash,
                        Unit: confirmedPolicy.Unit,
                        Quantity: 1m,
                        Rate: rate,
                        Amount: rate,
                        Currency: confirmedPolicy.Currency,
                        PolicyVersion: confirmedPolicy.PolicyVersion,
                        ClientConfirmedPolicyId: confirmedPolicy.PolicyId,
                        BaselineSnapshotId: baseline.SnapshotId,
                        IsCarriedForwardReuse: false,
                        TraceNote: $"Repeated block relative to prior confirmed baseline unit; policy {confirmedPolicy.PolicyVersion}."));
                }

                continue;
            }

            if (candidate.Kind == DiffKind.Deleted)
            {
                deletedCount++;
                decimal rate = confirmedPolicy.DeletedRate;
                lineItems.Add(new TraceablePricingLineItem(
                    ChargeItemId: Guid.NewGuid(),
                    BatchId: newBatchId,
                    ProjectId: request.ProjectId,
                    DiffId: candidate.DiffId,
                    Category: DiffPricingCategory.Deleted,
                    SourceDiffKind: candidate.Kind,
                    SourceStructuralPath: structuralPath,
                    SourceTextPreview: preview,
                    SourceTextHash: sourceHash,
                    Unit: confirmedPolicy.Unit,
                    Quantity: 1m,
                    Rate: rate,
                    Amount: rate,
                    Currency: confirmedPolicy.Currency,
                    PolicyVersion: confirmedPolicy.PolicyVersion,
                    ClientConfirmedPolicyId: confirmedPolicy.PolicyId,
                    BaselineSnapshotId: baseline.SnapshotId,
                    IsCarriedForwardReuse: false,
                    TraceNote: $"Deleted relative to baseline '{baseline.SnapshotLabel}'; policy {confirmedPolicy.PolicyVersion}."));
                continue;
            }

            // Added / Modified / Split / Merged / Moved / DuplicateParagraphBlocked
            bool isRepeated = !seenBillableHashes.Add(sourceHash) ||
                              baselineConfirmedHashes.Contains(sourceHash) ||
                              seenReusedHashes.Contains(sourceHash);

            DiffPricingCategory category = isRepeated
                ? DiffPricingCategory.Repeated
                : (candidate.Kind == DiffKind.Added ? DiffPricingCategory.Added : DiffPricingCategory.Modified);

            decimal unitRate = category switch
            {
                DiffPricingCategory.Added => confirmedPolicy.AddedRate,
                DiffPricingCategory.Modified => confirmedPolicy.ModifiedRate,
                DiffPricingCategory.Repeated => confirmedPolicy.RepeatedRate,
                _ => confirmedPolicy.ModifiedRate
            };

            switch (category)
            {
                case DiffPricingCategory.Added: addedCount++; break;
                case DiffPricingCategory.Modified: modifiedCount++; break;
                case DiffPricingCategory.Repeated: repeatedCount++; break;
            }

            lineItems.Add(new TraceablePricingLineItem(
                ChargeItemId: Guid.NewGuid(),
                BatchId: newBatchId,
                ProjectId: request.ProjectId,
                DiffId: candidate.DiffId,
                Category: category,
                SourceDiffKind: candidate.Kind,
                SourceStructuralPath: structuralPath,
                SourceTextPreview: preview,
                SourceTextHash: sourceHash,
                Unit: confirmedPolicy.Unit,
                Quantity: 1m,
                Rate: unitRate,
                Amount: unitRate,
                Currency: confirmedPolicy.Currency,
                PolicyVersion: confirmedPolicy.PolicyVersion,
                ClientConfirmedPolicyId: confirmedPolicy.PolicyId,
                BaselineSnapshotId: baseline.SnapshotId,
                IsCarriedForwardReuse: false,
                TraceNote: $"{category} ({candidate.Kind}) traced to DiffId={candidate.DiffId:N}, Baseline={baseline.SnapshotLabel}, Policy={confirmedPolicy.PolicyVersion}."));
        }

        if (reasons.Count > 0)
        {
            return BlockedBatch(reasons, errors);
        }

        decimal reusedAmount = lineItems.Where(i => i.Category == DiffPricingCategory.ReusedConfirmed).Sum(i => i.Amount);
        decimal addedAmount = lineItems.Where(i => i.Category == DiffPricingCategory.Added).Sum(i => i.Amount);
        decimal modifiedAmount = lineItems.Where(i => i.Category == DiffPricingCategory.Modified).Sum(i => i.Amount);
        decimal deletedAmount = lineItems.Where(i => i.Category == DiffPricingCategory.Deleted).Sum(i => i.Amount);
        decimal repeatedAmount = lineItems.Where(i => i.Category == DiffPricingCategory.Repeated).Sum(i => i.Amount);
        decimal totalAmount = reusedAmount + addedAmount + modifiedAmount + deletedAmount + repeatedAmount;

        var pricingSummary = new BatchDiffPricingSummary(
            LedgerId: Guid.NewGuid(),
            ProjectId: request.ProjectId,
            BatchId: newBatchId,
            ParentBatchId: baseline.BatchId,
            BaselineSnapshotId: baseline.SnapshotId,
            PolicyId: confirmedPolicy.PolicyId,
            PolicyVersion: confirmedPolicy.PolicyVersion,
            Currency: confirmedPolicy.Currency,
            ReusedConfirmedCount: reusedCount,
            AddedCount: addedCount,
            ModifiedCount: modifiedCount,
            DeletedCount: deletedCount,
            RepeatedCount: repeatedCount,
            ReusedConfirmedAmount: reusedAmount,
            AddedAmount: addedAmount,
            ModifiedAmount: modifiedAmount,
            DeletedAmount: deletedAmount,
            RepeatedAmount: repeatedAmount,
            TotalBillableAmount: totalAmount,
            LineItems: lineItems,
            CarriedForwardUnits: carriedForwardUnits,
            GeneratedAtUtc: now,
            GeneratedBy: actor);

        var newBatch = new BatchLineageRecord(
            BatchId: newBatchId,
            ProjectId: request.ProjectId,
            ParentBatchId: baseline.BatchId,
            BaselineSnapshotId: baseline.SnapshotId,
            BaselineVersionId: baseline.DocumentVersionId,
            BatchName: request.NewBatchName.Trim(),
            Status: BatchLifecycleStatus.InReview,
            CreatedAtUtc: now,
            CreatedBy: actor);

        string newDocxPath = !string.IsNullOrWhiteSpace(request.NewBatchOutputDocxPath)
            ? request.NewBatchOutputDocxPath
            : (!string.IsNullOrWhiteSpace(request.NewZhDocxPath) ? request.NewZhDocxPath : baseline.DocxPath);
        string newDocxSha = !string.IsNullOrWhiteSpace(newDocxPath) && File.Exists(newDocxPath)
            ? hasher.ComputeSha256(newDocxPath)
            : baseline.DocxSha256;

        var newSnapshotDraft = new BatchSnapshotRecord(
            SnapshotId: Guid.NewGuid(),
            ProjectId: request.ProjectId,
            BatchId: newBatchId,
            ParentBatchId: baseline.BatchId,
            BaselineSnapshotId: baseline.SnapshotId,
            BatchName: newBatch.BatchName,
            SnapshotLabel: $"{newBatch.BatchName}-Draft",
            DocumentVersionId: Guid.NewGuid(),
            DocxPath: newDocxPath,
            DocxSha256: newDocxSha,
            ManifestPath: request.NewBatchManifestPath,
            ManifestSha256: null,
            Status: BatchSnapshotStatus.Draft,
            IsExplicitlyAccepted: false,
            AcceptedBy: null,
            AcceptedAtUtc: null,
            ContainsUnacceptedRevisions: false,
            UnacceptedRevisionCount: 0,
            ConfirmedUnits: carriedForwardUnits,
            CreatedAtUtc: now,
            IsActive: true,
            StateSha256: string.Empty);
        newSnapshotDraft = newSnapshotDraft with
        {
            StateSha256 = ComputeSnapshotStateSha256(newSnapshotDraft)
        };

        var audits = new List<AuditEventRecord>
        {
            new(
                Id: Guid.NewGuid(),
                ProjectId: request.ProjectId,
                EntityId: newBatchId,
                Action: "NEXT_BATCH_CREATED",
                Actor: actor,
                TimeUtc: now,
                BeforeHash: baseline.StateSha256,
                AfterHash: newSnapshotDraft.StateSha256),
            new(
                Id: Guid.NewGuid(),
                ProjectId: request.ProjectId,
                EntityId: pricingSummary.LedgerId,
                Action: "BATCH_PRICING_COMPUTED",
                Actor: actor,
                TimeUtc: now,
                BeforeHash: confirmedPolicy.PolicyVersion,
                AfterHash: $"{totalAmount:F2} {confirmedPolicy.Currency}")
        };

        return new CreateNextBatchResult(
            Succeeded: true,
            Status: "PASS",
            NewBatch: newBatch,
            NewBatchSnapshot: newSnapshotDraft,
            PricingSummary: pricingSummary,
            BlockReasons: [],
            Errors: [],
            AuditEvents: audits);
    }

    public RollbackSnapshotResult RollbackToSnapshot(RollbackSnapshotRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        var reasons = new List<BlockReason>();
        var errors = new List<string>();

        if (string.IsNullOrWhiteSpace(request.Actor))
        {
            reasons.Add(BlockReason.RequiresManualConfirmation);
            errors.Add("Actor is required to roll back to a snapshot.");
        }

        if (string.IsNullOrWhiteSpace(request.Reason))
        {
            reasons.Add(BlockReason.RequiresManualConfirmation);
            errors.Add("Rollback reason is required.");
        }

        BatchSnapshotRecord? target = request.KnownSnapshots
            .FirstOrDefault(s => s.SnapshotId == request.TargetSnapshotId && s.ProjectId == request.ProjectId);

        if (target is null)
        {
            reasons.Add(BlockReason.SnapshotNotFound);
            errors.Add($"Snapshot '{request.TargetSnapshotId}' not found for project '{request.ProjectId}'.");
            return BlockedRollback(reasons, errors);
        }

        if (target.ContainsUnacceptedRevisions || target.UnacceptedRevisionCount > 0)
        {
            reasons.Add(BlockReason.PreExistingRevisionsRequireBaseline);
            errors.Add($"Target snapshot '{target.SnapshotLabel}' contains unaccepted revisions and cannot be restored as clean state.");
        }

        if (request.VerifyTargetDocxOnDisk && !string.IsNullOrWhiteSpace(target.DocxPath))
        {
            if (!File.Exists(target.DocxPath))
            {
                reasons.Add(BlockReason.FileNotFound);
                errors.Add($"Target snapshot DOCX not found at '{target.DocxPath}'.");
            }
            else
            {
                string liveSha = hasher.ComputeSha256(target.DocxPath);
                if (!string.IsNullOrWhiteSpace(target.DocxSha256) &&
                    !string.Equals(liveSha, target.DocxSha256, StringComparison.OrdinalIgnoreCase))
                {
                    reasons.Add(BlockReason.SourceHashDrift);
                    errors.Add($"Target snapshot DOCX hash drift detected: expected '{target.DocxSha256}', live '{liveSha}'.");
                }
            }
        }

        if (reasons.Count > 0)
        {
            return BlockedRollback(reasons, errors);
        }

        BatchSnapshotRecord? currentActive = request.KnownSnapshots
            .FirstOrDefault(s => s.ProjectId == request.ProjectId && s.IsActive);

        string beforeHash = currentActive?.StateSha256 ?? target.StateSha256;
        Guid fromSnapshotId = currentActive?.SnapshotId ?? target.SnapshotId;
        DateTimeOffset now = DateTimeOffset.UtcNow;

        BatchSnapshotStatus restoredStatus = target.IsExplicitlyAccepted
            ? BatchSnapshotStatus.Accepted
            : BatchSnapshotStatus.Draft;

        BatchSnapshotRecord restoredSnapshot = target with
        {
            Status = restoredStatus,
            IsActive = true
        };
        restoredSnapshot = restoredSnapshot with
        {
            StateSha256 = ComputeSnapshotStateSha256(restoredSnapshot)
        };

        BatchSnapshotRecord? deactivatedSnapshot = null;
        if (currentActive is not null && currentActive.SnapshotId != target.SnapshotId)
        {
            deactivatedSnapshot = currentActive with
            {
                Status = BatchSnapshotStatus.RolledBack,
                IsActive = false
            };
            deactivatedSnapshot = deactivatedSnapshot with
            {
                StateSha256 = ComputeSnapshotStateSha256(deactivatedSnapshot)
            };
        }

        BatchLineageRecord? updatedBatch = request.ActiveBatch is not null
            ? request.ActiveBatch with { Status = BatchLifecycleStatus.RolledBack }
            : null;

        var rollbackRecord = new SnapshotRollbackRecord(
            RollbackId: Guid.NewGuid(),
            ProjectId: request.ProjectId,
            BatchId: updatedBatch?.BatchId ?? target.BatchId,
            FromSnapshotId: fromSnapshotId,
            RestoredSnapshotId: restoredSnapshot.SnapshotId,
            Reason: request.Reason.Trim(),
            Actor: request.Actor.Trim(),
            RolledBackAtUtc: now,
            BeforeStateHash: beforeHash,
            AfterStateHash: restoredSnapshot.StateSha256,
            RestoredConfirmedUnitCount: restoredSnapshot.ConfirmedUnits.Count,
            RestoredStatus: restoredStatus);

        var audit = new AuditEventRecord(
            Id: Guid.NewGuid(),
            ProjectId: request.ProjectId,
            EntityId: restoredSnapshot.SnapshotId,
            Action: "BATCH_SNAPSHOT_ROLLED_BACK",
            Actor: request.Actor.Trim(),
            TimeUtc: now,
            BeforeHash: beforeHash,
            AfterHash: restoredSnapshot.StateSha256);

        return new RollbackSnapshotResult(
            Succeeded: true,
            Status: "ROLLED_BACK",
            RollbackRecord: rollbackRecord,
            RestoredSnapshot: restoredSnapshot,
            DeactivatedSnapshot: deactivatedSnapshot,
            UpdatedBatch: updatedBatch,
            BlockReasons: [],
            Errors: [],
            AuditEvents: [audit]);
    }

    public static string ComputeSnapshotStateSha256(BatchSnapshotRecord snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var sb = new StringBuilder();
        sb.Append(snapshot.SnapshotId).Append('|')
          .Append(snapshot.ProjectId).Append('|')
          .Append(snapshot.BatchId).Append('|')
          .Append(snapshot.ParentBatchId?.ToString() ?? "null").Append('|')
          .Append(snapshot.BaselineSnapshotId?.ToString() ?? "null").Append('|')
          .Append(snapshot.DocxSha256).Append('|')
          .Append(snapshot.IsExplicitlyAccepted).Append('|')
          .Append(snapshot.ContainsUnacceptedRevisions).Append('|')
          .Append(snapshot.ConfirmedUnits.Count);

        foreach (ConfirmedCarryForwardUnit u in snapshot.ConfirmedUnits)
        {
            sb.Append('|').Append(u.SourceZhHash).Append(':').Append(u.ApprovedEnHash);
        }

        return ComputeTextSha256(sb.ToString());
    }

    public static string ComputeTextSha256(string text)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(text ?? string.Empty);
        byte[] hash = SHA256.HashData(bytes);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    private static int CountUnacceptedRevisions(RevisionProjectionResult proj) =>
        proj.Blocks.Count(b => b.HasSimpleInsertions || b.HasSimpleDeletions || b.BlockedRevisions.Count > 0)
        + proj.UnsupportedRevisions.Count;

    private static CreateNextBatchResult BlockedBatch(List<BlockReason> reasons, List<string> errors) =>
        new(
            Succeeded: false,
            Status: "BLOCKED",
            NewBatch: null,
            NewBatchSnapshot: null,
            PricingSummary: null,
            BlockReasons: reasons.Distinct().ToArray(),
            Errors: errors.Distinct().ToArray(),
            AuditEvents: []);

    private static RollbackSnapshotResult BlockedRollback(List<BlockReason> reasons, List<string> errors) =>
        new(
            Succeeded: false,
            Status: "BLOCKED",
            RollbackRecord: null,
            RestoredSnapshot: null,
            DeactivatedSnapshot: null,
            UpdatedBatch: null,
            BlockReasons: reasons.Distinct().ToArray(),
            Errors: errors.Distinct().ToArray(),
            AuditEvents: []);
}
