using DeltaCAT.Application;
using DeltaCAT.Domain;
using DeltaCAT.FixtureGenerator;
using DeltaCAT.Infrastructure;
using Microsoft.Data.Sqlite;

namespace DeltaCAT.Tests;

public sealed class NextBatchReuseAndPricingTests : IDisposable
{
    private readonly string _rootDir;
    private readonly Sha256FileHasher _hasher = new();
    private readonly DocxSafetyInspector _safety = new();

    public NextBatchReuseAndPricingTests()
    {
        _rootDir = Path.Combine(Path.GetTempPath(), $"deltacat-t18-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_rootDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_rootDir))
        {
            Directory.Delete(_rootDir, recursive: true);
        }
    }

    [Fact]
    public void CreateNextBatch_RequiresExplicitAcceptedBaseline_AndConfirmedPolicy_AndBlocksUnacceptedRevisions()
    {
        string s10Dir = Path.Combine(_rootDir, "s10");
        SyntheticFixtureGenerator.GenerateS10Fixtures(s10Dir);
        string cleanOldEn = Path.Combine(s10Dir, "old_en.docx");
        string dirtyRevDocx = Path.Combine(s10Dir, "preexisting-revisions.docx");

        var useCase = new NextBatchReuseAndPricingUseCase(_hasher, new OpenXmlRevisionProjector(_safety, _hasher));
        Guid projectId = Guid.NewGuid();
        Guid batch1Id = Guid.NewGuid();
        DateTimeOffset now = DateTimeOffset.UtcNow;

        AlignmentReport report = BuildSampleAlignmentReport();
        PricingPolicyVersion confirmedPolicy = CreateConfirmedPolicy(projectId);
        PricingPolicyVersion unconfirmedPolicy = confirmedPolicy with { IsClientConfirmed = false, ConfirmedBy = null, ConfirmedAtUtc = null };

        // 1. Missing baseline fails closed.
        var missingRes = useCase.CreateNextBatchAndComputePricing(new CreateNextBatchRequest(
            projectId, "Batch-2", "translator", null, confirmedPolicy, report));
        Assert.False(missingRes.Succeeded);
        Assert.Contains(BlockReason.MissingPrerequisite, missingRes.BlockReasons);

        // 2. Unaccepted draft baseline fails closed.
        BatchSnapshotRecord unacceptedDraft = CreateSnapshot(projectId, batch1Id, "v1-Draft", cleanOldEn, _hasher.ComputeSha256(cleanOldEn), isAccepted: false, unacceptedRevs: false);
        var unacceptedRes = useCase.CreateNextBatchAndComputePricing(new CreateNextBatchRequest(
            projectId, "Batch-2", "translator", unacceptedDraft, confirmedPolicy, report));
        Assert.False(unacceptedRes.Succeeded);
        Assert.Contains(BlockReason.UnacceptedBaselineSnapshot, unacceptedRes.BlockReasons);

        // 3. Unconfirmed pricing policy fails closed.
        BatchSnapshotRecord acceptedClean = useCase.AcceptBaselineSnapshot(unacceptedDraft, "Lead-Translator").Snapshot!;
        var noPolicyRes = useCase.CreateNextBatchAndComputePricing(new CreateNextBatchRequest(
            projectId, "Batch-2", "translator", acceptedClean, unconfirmedPolicy, report));
        Assert.False(noPolicyRes.Succeeded);
        Assert.Contains(BlockReason.UnconfirmedPricingPolicy, noPolicyRes.BlockReasons);
        Assert.Contains(BlockReason.UnapprovedPolicyRule, noPolicyRes.BlockReasons);

        // 4. Real DOCX with unaccepted revisions is NEVER silently accepted (both at AcceptBaselineSnapshot and CreateNextBatch).
        BatchSnapshotRecord dirtySnapshot = CreateSnapshot(projectId, batch1Id, "v1-Dirty-Revs", dirtyRevDocx, _hasher.ComputeSha256(dirtyRevDocx), isAccepted: false, unacceptedRevs: false);
        var dirtyAccept = useCase.AcceptBaselineSnapshot(dirtySnapshot, "Lead-Translator", verifyDocxOnDisk: true);
        Assert.False(dirtyAccept.Succeeded);
        Assert.Contains(BlockReason.PreExistingRevisionsRequireBaseline, dirtyAccept.BlockReasons);

        // Even if someone forged IsExplicitlyAccepted=true on a snapshot pointing to a DOCX with unaccepted revisions, live verification blocks it.
        BatchSnapshotRecord forgedAcceptedDirty = dirtySnapshot with { IsExplicitlyAccepted = true, Status = BatchSnapshotStatus.Accepted, AcceptedBy = "Forged" };
        var dirtyBatch = useCase.CreateNextBatchAndComputePricing(new CreateNextBatchRequest(
            projectId, "Batch-2", "translator", forgedAcceptedDirty, confirmedPolicy, report, VerifyBaselineDocxOnDisk: true));
        Assert.False(dirtyBatch.Succeeded);
        Assert.Contains(BlockReason.PreExistingRevisionsRequireBaseline, dirtyBatch.BlockReasons);

        // 5. Incoming new_zh DOCX containing unaccepted revisions also fails closed.
        var dirtyNewZhBatch = useCase.CreateNextBatchAndComputePricing(new CreateNextBatchRequest(
            projectId, "Batch-2", "translator", acceptedClean, confirmedPolicy, report, NewZhDocxPath: dirtyRevDocx, VerifyNewZhRevisionsOnDisk: true));
        Assert.False(dirtyNewZhBatch.Succeeded);
        Assert.Contains(BlockReason.PreExistingRevisionsRequireBaseline, dirtyNewZhBatch.BlockReasons);
    }

    [Fact]
    public void CreateNextBatch_CarriesForwardConfirmedUnits_ComputesTraceableItemizedDiffPricing_AndPersistsWithRollbackAndV4Migration()
    {
        string s08Dir = Path.Combine(_rootDir, "s08-align");
        var hashes = SyntheticFixtureGenerator.GenerateS08AlignFixtures(s08Dir);
        string cleanOldEn = Path.Combine(s08Dir, "old_en.docx");
        string cleanNewZh = Path.Combine(s08Dir, "new_zh.docx");

        string wsDir = Path.Combine(_rootDir, "ws-v4");
        Directory.CreateDirectory(wsDir);
        string dbPath = Path.Combine(wsDir, "deltacat.db");

        // Seed authentic v4 SQLite database without v5 tables or new Batches columns to verify backward-compatible migration.
        Guid projectId = Guid.NewGuid();
        Guid batch1Id = Guid.NewGuid();
        SeedLegacyV4Database(dbPath, projectId, batch1Id, "2025-Annual-Report-Baseline");

        var repo = new LocalProjectRepository(dbPath);
        var useCase = new NextBatchReuseAndPricingUseCase(_hasher, new OpenXmlRevisionProjector(_safety, _hasher));

        AlignmentReport report = BuildSampleAlignmentReport();
        Guid snap1Id = Guid.NewGuid();
        string unchangedZh = report.Items.First(i => i.Kind == DiffKind.Unchanged).NewZhBlocks[0].Text;
        string unchangedEn = report.Items.First(i => i.Kind == DiffKind.Unchanged).OldEnBlocks[0].Text;

        var confirmedUnit = new ConfirmedCarryForwardUnit(
            Guid.NewGuid(),
            snap1Id,
            report.Items.First(i => i.Kind == DiffKind.Unchanged).DiffId,
            "/w:document/w:body/w:p[1]",
            unchangedZh,
            NextBatchReuseAndPricingUseCase.ComputeTextSha256(unchangedZh),
            unchangedEn,
            NextBatchReuseAndPricingUseCase.ComputeTextSha256(unchangedEn),
            "Senior-Reviewer",
            DateTimeOffset.UtcNow.AddDays(-360));

        var draftBaseline = new BatchSnapshotRecord(
            snap1Id, projectId, batch1Id, null, null,
            "2025-Annual-Report-Baseline", "v2025-Baseline", Guid.NewGuid(),
            cleanOldEn, _hasher.ComputeSha256(cleanOldEn), null, null,
            BatchSnapshotStatus.Draft, false, null, null,
            ContainsUnacceptedRevisions: false, UnacceptedRevisionCount: 0,
            ConfirmedUnits: [confirmedUnit],
            CreatedAtUtc: DateTimeOffset.UtcNow.AddDays(-360),
            IsActive: true,
            StateSha256: string.Empty);

        var acceptRes = useCase.AcceptBaselineSnapshot(draftBaseline, "Senior-Reviewer", verifyDocxOnDisk: true);
        Assert.True(acceptRes.Succeeded, acceptRes.Message);
        BatchSnapshotRecord acceptedBaseline = acceptRes.Snapshot!;
        repo.SaveBatchSnapshot(acceptedBaseline, [acceptRes.AuditEvent!]);

        var policyRes = useCase.ConfirmPricingPolicy(CreateConfirmedPolicy(projectId), "Client-CFO");
        Assert.True(policyRes.Succeeded);
        PricingPolicyVersion policy = policyRes.Policy!;
        repo.SavePricingPolicy(policy, [policyRes.AuditEvent!]);

        var nextRes = useCase.CreateNextBatchAndComputePricing(new CreateNextBatchRequest(
            ProjectId: projectId,
            NewBatchName: "2026-Annual-Report-Next",
            Actor: "Translator-Lead",
            SelectedBaselineSnapshot: acceptedBaseline,
            PricingPolicy: policy,
            NewAlignmentReport: report,
            NewZhDocxPath: cleanNewZh,
            VerifyBaselineDocxOnDisk: true,
            VerifyNewZhRevisionsOnDisk: true));

        Assert.True(nextRes.Succeeded, string.Join("; ", nextRes.Errors));
        Assert.NotNull(nextRes.NewBatch);
        Assert.NotNull(nextRes.NewBatchSnapshot);
        Assert.NotNull(nextRes.PricingSummary);

        BatchLineageRecord batch2 = nextRes.NewBatch!;
        BatchSnapshotRecord snap2 = nextRes.NewBatchSnapshot!;
        BatchDiffPricingSummary ledger = nextRes.PricingSummary!;

        // Lineage & Carry-forward checks
        Assert.Equal(batch1Id, batch2.ParentBatchId);
        Assert.Equal(acceptedBaseline.SnapshotId, batch2.BaselineSnapshotId);
        Assert.Single(ledger.CarriedForwardUnits);
        Assert.True(ledger.CarriedForwardUnits[0].IsLockedCarriedForward);
        Assert.Equal(unchangedEn, ledger.CarriedForwardUnits[0].ApprovedEnText);

        // Itemized diff categories: 1 ReusedConfirmed (0), 1 Added (1200), 1 Modified (850), 1 Deleted (250), 1 Repeated (180); Excluded skipped!
        Assert.Equal(1, ledger.ReusedConfirmedCount);
        Assert.Equal(1, ledger.AddedCount);
        Assert.Equal(1, ledger.ModifiedCount);
        Assert.Equal(1, ledger.DeletedCount);
        Assert.Equal(1, ledger.RepeatedCount);
        Assert.Equal(0m, ledger.ReusedConfirmedAmount);
        Assert.Equal(1200m, ledger.AddedAmount);
        Assert.Equal(850m, ledger.ModifiedAmount);
        Assert.Equal(250m, ledger.DeletedAmount);
        Assert.Equal(180m, ledger.RepeatedAmount);
        Assert.Equal(2480m, ledger.TotalBillableAmount);

        // Traceability: every line item links to DiffId + ClientConfirmedPolicyId + PolicyVersion + BaselineSnapshotId.
        Assert.Equal(5, ledger.LineItems.Count);
        Assert.All(ledger.LineItems, li =>
        {
            Assert.Equal(policy.PolicyVersion, li.PolicyVersion);
            Assert.Equal(policy.PolicyId, li.ClientConfirmedPolicyId);
            Assert.Equal(acceptedBaseline.SnapshotId, li.BaselineSnapshotId);
            Assert.NotEqual(Guid.Empty, li.DiffId);
        });

        repo.SaveBatchLineage(batch2, []);
        repo.SaveBatchSnapshot(snap2, []);
        repo.SavePricingLedger(ledger, nextRes.AuditEvents);

        // Rollback from snap2 back to acceptedBaseline (snap1).
        IReadOnlyList<BatchSnapshotRecord> beforeRollbackSnaps = repo.GetBatchSnapshots(projectId);
        Assert.Equal(2, beforeRollbackSnaps.Count);
        Assert.True(beforeRollbackSnaps.Single(s => s.SnapshotId == snap2.SnapshotId).IsActive);

        var rbRes = useCase.RollbackToSnapshot(new RollbackSnapshotRequest(
            ProjectId: projectId,
            TargetSnapshotId: acceptedBaseline.SnapshotId,
            KnownSnapshots: beforeRollbackSnaps,
            ActiveBatch: batch2,
            Reason: "Re-scope Batch 2 after client policy addendum",
            Actor: "Translator-Lead",
            VerifyTargetDocxOnDisk: true));

        Assert.True(rbRes.Succeeded, string.Join("; ", rbRes.Errors));
        Assert.NotNull(rbRes.RollbackRecord);
        Assert.Equal(acceptedBaseline.SnapshotId, rbRes.RestoredSnapshot!.SnapshotId);
        Assert.True(rbRes.RestoredSnapshot.IsActive);
        Assert.Equal(BatchSnapshotStatus.Accepted, rbRes.RestoredSnapshot.Status);
        Assert.Equal(1, rbRes.RollbackRecord!.RestoredConfirmedUnitCount);

        repo.SaveSnapshotRollback(rbRes.RollbackRecord, rbRes.RestoredSnapshot, rbRes.DeactivatedSnapshot, rbRes.UpdatedBatch, rbRes.AuditEvents);

        // Verify full SQLite persistence & v4 -> v5 schema migration.
        IReadOnlyList<BatchLineageRecord> batches = repo.GetBatches(projectId);
        Assert.Equal(2, batches.Count);
        Assert.Equal(BatchLifecycleStatus.RolledBack, batches.Single(b => b.BatchId == batch2.BatchId).Status);

        IReadOnlyList<BatchSnapshotRecord> afterRollbackSnaps = repo.GetBatchSnapshots(projectId);
        Assert.True(afterRollbackSnaps.Single(s => s.SnapshotId == acceptedBaseline.SnapshotId).IsActive);
        Assert.False(afterRollbackSnaps.Single(s => s.SnapshotId == snap2.SnapshotId).IsActive);
        Assert.Equal(BatchSnapshotStatus.RolledBack, afterRollbackSnaps.Single(s => s.SnapshotId == snap2.SnapshotId).Status);

        Assert.Single(repo.GetPricingPolicies(projectId));
        Assert.Single(repo.GetPricingLedgers(projectId));
        Assert.Single(repo.GetSnapshotRollbacks(projectId));
        Assert.Contains(repo.GetAuditEvents(projectId), e => e.Action == "BATCH_SNAPSHOT_ROLLED_BACK");

        // Verify SchemaMigrations contains v5.
        using (var conn = new SqliteConnection($"Data Source={dbPath};Pooling=False"))
        {
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT COUNT(1) FROM SchemaMigrations WHERE Version = 5;";
            Assert.Equal(1L, (long)(cmd.ExecuteScalar() ?? 0L));
        }

        // Verify input fixture SHA-256 invariance.
        Assert.Equal(hashes["old_en.docx"], _hasher.ComputeSha256(cleanOldEn));
        Assert.Equal(hashes["new_zh.docx"], _hasher.ComputeSha256(cleanNewZh));
    }

    private static PricingPolicyVersion CreateConfirmedPolicy(Guid projectId) =>
        new(
            PolicyId: Guid.NewGuid(),
            ProjectId: projectId,
            PolicyVersion: "client-policy-2026-v1",
            Currency: "TWD",
            Unit: "block",
            ReusedConfirmedRate: 0m,
            AddedRate: 1200m,
            ModifiedRate: 850m,
            DeletedRate: 250m,
            RepeatedRate: 180m,
            IsClientConfirmed: true,
            ConfirmedBy: "Client-CFO",
            ConfirmedAtUtc: DateTimeOffset.UtcNow);

    private static BatchSnapshotRecord CreateSnapshot(
        Guid projectId,
        Guid batchId,
        string label,
        string docxPath,
        string docxSha,
        bool isAccepted,
        bool unacceptedRevs)
    {
        var snap = new BatchSnapshotRecord(
            Guid.NewGuid(), projectId, batchId, null, null, "Batch-1", label, Guid.NewGuid(),
            docxPath, docxSha, null, null,
            isAccepted ? BatchSnapshotStatus.Accepted : BatchSnapshotStatus.Draft,
            isAccepted, isAccepted ? "Senior-Reviewer" : null, isAccepted ? DateTimeOffset.UtcNow : null,
            unacceptedRevs, unacceptedRevs ? 2 : 0, [], DateTimeOffset.UtcNow, true, string.Empty);
        return snap with { StateSha256 = NextBatchReuseAndPricingUseCase.ComputeSnapshotStateSha256(snap) };
    }

    private static AlignmentReport BuildSampleAlignmentReport()
    {
        string z1 = "本公司 2025 年度營業收入維持穩健。";
        string e1 = "The Company maintained steady operating revenue in 2025.";
        string oz2 = "研發費用為 120 百萬元。";
        string nz2 = "2026 年研發費用提升至 145 百萬元。";
        string e2 = "R&D expenses were NT$120 million.";
        string nz3 = "本公司於 2026 年取得資安認證。";
        string oz4 = "2025 年度一次性處分損失。";
        string e4 = "One-off disposal loss in 2025.";
        string nzExcl = "排除章節內容不計費。";

        var items = new List<AlignmentCandidate>
        {
            new(Guid.NewGuid(), DiffKind.Unchanged, AlignmentStatus.AutoReady, 1.0, "Exact",
                [new DiffBlockRef("/w:document/w:body/w:p[1]", 1, "Normal", "Summary", z1, NextBatchReuseAndPricingUseCase.ComputeTextSha256(z1), "c1")],
                [new DiffBlockRef("/w:document/w:body/w:p[1]", 1, "Normal", "Summary", z1, NextBatchReuseAndPricingUseCase.ComputeTextSha256(z1), "c1")],
                [new DiffBlockRef("/w:document/w:body/w:p[1]", 1, "Normal", "Summary", e1, NextBatchReuseAndPricingUseCase.ComputeTextSha256(e1), "c1")],
                BlockReason.None, "Unchanged confirmed unit", false, null),
            new(Guid.NewGuid(), DiffKind.Modified, AlignmentStatus.AutoReady, 0.90, "Modified",
                [new DiffBlockRef("/w:document/w:body/w:p[2]", 2, "Normal", "Ops", oz2, NextBatchReuseAndPricingUseCase.ComputeTextSha256(oz2), "c2")],
                [new DiffBlockRef("/w:document/w:body/w:p[2]", 2, "Normal", "Ops", nz2, NextBatchReuseAndPricingUseCase.ComputeTextSha256(nz2), "c2")],
                [new DiffBlockRef("/w:document/w:body/w:p[2]", 2, "Normal", "Ops", e2, NextBatchReuseAndPricingUseCase.ComputeTextSha256(e2), "c2")],
                BlockReason.None, "Modified unit", true, null),
            new(Guid.NewGuid(), DiffKind.Added, AlignmentStatus.NeedsReview, 0.70, "Added",
                [],
                [new DiffBlockRef("/w:document/w:body/w:p[3]", 3, "Normal", "Gov", nz3, NextBatchReuseAndPricingUseCase.ComputeTextSha256(nz3), "c3")],
                [],
                BlockReason.RequiresManualConfirmation, "Added unit", false, null),
            new(Guid.NewGuid(), DiffKind.Added, AlignmentStatus.NeedsReview, 0.70, "AddedRepeat",
                [],
                [new DiffBlockRef("/w:document/w:body/w:p[4]", 4, "Normal", "Gov", nz3, NextBatchReuseAndPricingUseCase.ComputeTextSha256(nz3), "c4")],
                [],
                BlockReason.None, "Repeated added unit", false, null),
            new(Guid.NewGuid(), DiffKind.Deleted, AlignmentStatus.NeedsReview, 0.70, "Deleted",
                [new DiffBlockRef("/w:document/w:body/w:p[5]", 5, "Normal", "Notes", oz4, NextBatchReuseAndPricingUseCase.ComputeTextSha256(oz4), "c5")],
                [],
                [new DiffBlockRef("/w:document/w:body/w:p[5]", 5, "Normal", "Notes", e4, NextBatchReuseAndPricingUseCase.ComputeTextSha256(e4), "c5")],
                BlockReason.RequiresManualConfirmation, "Deleted unit", false, null),
            new(Guid.NewGuid(), DiffKind.Excluded, AlignmentStatus.Excluded, 1.0, "Excluded",
                [],
                [new DiffBlockRef("/w:document/w:body/w:p[6]", 6, "Normal", "Excluded", nzExcl, NextBatchReuseAndPricingUseCase.ComputeTextSha256(nzExcl), "c6")],
                [],
                BlockReason.None, "Excluded unit", false, null)
        };

        return new AlignmentReport(Guid.NewGuid(), "old_zh.docx", true, "new_zh.docx", "old_en.docx", null, ["Excluded"], false, items, [], []);
    }

    private static void SeedLegacyV4Database(string dbPath, Guid projectId, Guid batchId, string batchName)
    {
        using var conn = new SqliteConnection($"Data Source={dbPath};Pooling=False");
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText =
            """
            PRAGMA foreign_keys = ON;
            CREATE TABLE SchemaMigrations (Version INTEGER PRIMARY KEY, AppliedAtUtc TEXT NOT NULL);
            CREATE TABLE Projects (
                Id TEXT PRIMARY KEY, Name TEXT NOT NULL, Locale TEXT NOT NULL, OutputMode TEXT NOT NULL,
                ExcludeRulesJson TEXT NOT NULL, YearMapJson TEXT NOT NULL, AiConsent INTEGER NOT NULL DEFAULT 0, CreatedAtUtc TEXT NOT NULL
            );
            CREATE TABLE Batches (
                Id TEXT PRIMARY KEY, ProjectId TEXT NOT NULL REFERENCES Projects(Id) ON DELETE CASCADE,
                ParentBatchId TEXT NULL, BaselineVersionId TEXT NULL, Status TEXT NOT NULL, CreatedAtUtc TEXT NOT NULL
            );
            CREATE TABLE AuditEvents (
                Id TEXT PRIMARY KEY, ProjectId TEXT NOT NULL REFERENCES Projects(Id) ON DELETE CASCADE,
                EntityId TEXT NOT NULL, Action TEXT NOT NULL, Actor TEXT NOT NULL, TimeUtc TEXT NOT NULL,
                BeforeHash TEXT NULL, AfterHash TEXT NULL
            );
            INSERT INTO SchemaMigrations (Version, AppliedAtUtc) VALUES (3, $now), (4, $now);
            INSERT INTO Projects (Id, Name, Locale, OutputMode, ExcludeRulesJson, YearMapJson, AiConsent, CreatedAtUtc)
            VALUES ($pid, 'LegacyV4Project', 'zh-TW->en-US', 'OfflineBaseline', '[]', '{}', 0, $now);
            INSERT INTO Batches (Id, ProjectId, ParentBatchId, BaselineVersionId, Status, CreatedAtUtc)
            VALUES ($bid, $pid, NULL, NULL, 'Delivered', $now);
            """;
        cmd.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.AddDays(-360).ToString("O"));
        cmd.Parameters.AddWithValue("$pid", projectId.ToString());
        cmd.Parameters.AddWithValue("$bid", batchId.ToString());
        cmd.ExecuteNonQuery();
    }
}
