using System.Text.Json;
using System.Text.Json.Serialization;
using DeltaCAT.Application;
using DeltaCAT.Domain;
using DeltaCAT.FixtureGenerator;
using DeltaCAT.Infrastructure;
using Microsoft.Data.Sqlite;

namespace DeltaCAT.Tests;

public sealed class QaAndDeliveryBundleTests : IDisposable
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly string _rootDir;
    private readonly Sha256FileHasher _hasher = new();
    private readonly DocxSafetyInspector _safety = new();

    public QaAndDeliveryBundleTests()
    {
        _rootDir = Path.Combine(Path.GetTempPath(), $"deltacat-t17-tests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_rootDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_rootDir))
        {
            Directory.Delete(_rootDir, recursive: true);
        }
    }

    private QaAndDeliveryBundleUseCase BuildUseCase()
    {
        var invReader = new OpenXmlDocxInventoryReader(_safety, _hasher);
        var revProjector = new OpenXmlRevisionProjector(_safety, _hasher);
        var tableReader = new OpenXmlTableInventoryReader(_safety, _hasher);
        var redlineApply = new ApplyPatchPlanUseCase(_hasher, _safety, new OpenXmlRedlinePatcher(_safety, _hasher));
        var trackedApply = new ApplyPatchPlanUseCase(_hasher, _safety, new OpenXmlTrackedRevisionPatcher(_safety, _hasher));
        return new QaAndDeliveryBundleUseCase(_hasher, _safety, invReader, revProjector, redlineApply, trackedApply, tableReader);
    }

    [Fact]
    public void AggregateQaFindings_CoversAllSevenCategories_AndBlocksFormalPublishUntilResolved()
    {
        string p009Dir = Path.Combine(_rootDir, "p009");
        var hashes = SyntheticFixtureGenerator.GenerateP009Fixtures(p009Dir);
        string srcEn = Path.Combine(p009Dir, "old_en.docx");

        Guid projectId = Guid.NewGuid();
        QaAndDeliveryBundleUseCase uc = BuildUseCase();

        var textPending = new TextReviewItem(
            Guid.NewGuid(), projectId, Guid.NewGuid(), ReviewOperationKind.Modify,
            "/w:document/w:body/w:p[1]", "年度", "Year: 2025", "Year: 2026",
            0.95, false, false, false, BlockReason.None, null,
            ReviewDisposition.NeedsManualInput, 0, PatchLifecycleStatus.Pending, null, null,
            new PatchPreview("r", "t", "Year: 2025", "Year: 2026", "FF0000"));

        var numericBlocked = new NumericTableReviewItem(
            Guid.NewGuid(), projectId, "n11", Guid.NewGuid(), null, null,
            NumericReviewItemKind.TablePureNumeric, NumericLocationType.TableNumericCell, NumericSemanticType.Amount,
            CalendarSystem.Gregorian, NumericSign.Positive, null, "NT$", 1000m, 0,
            "13,456", "13,456", "13456", "12,345", "12,345", "13,456", "13,456",
            DecisionAction.Review, TmRoute.NoneNumericTableCell, true, false,
            BlockReason.MissingValueMismatch, "Confirm table numeric cell", null, [], null, null, null,
            null, null, true, NumericReviewDisposition.NeedsManualConfirmation, PatchLifecycleStatus.Pending, 0, null, null,
            new PatchPreview("r", "t", "12,345", "13,456", "FF0000"));

        var terms = new List<TermEntry>
        {
            new(Guid.NewGuid(), projectId, "淨損", "net loss", ["net loss", "operating deficit"],
                "/w:document/w:body/w:tbl[1]", "淨損明細", TermStatus.ConflictNeedsTranslator,
                TermProvenance.RegulatoryRef, "FSC", "2026.1", "2026-01-01", false, DateTimeOffset.UtcNow),
            new(Guid.NewGuid(), projectId, "營業毛利率", "gross profit margin", ["gross profit margin"],
                "/w:document/w:body/w:p[2]", "毛利率上升", TermStatus.PendingReview,
                TermProvenance.ClientGlossary, null, null, null, false, DateTimeOffset.UtcNow)
        };

        var blockedImage = new ImageReviewItem(
            Guid.NewGuid(), projectId, "/word/document.xml", "/w:document/w:body//w:drawing[1]",
            "/w:document/w:body/w:p[1]", 1u, "FloatingBanner", ImageObjectKind.FloatingAnchorPicture,
            DrawingPlacementKind.FloatingAnchor, 914400, 914400, null, "rId1", null,
            "/word/media/image1.png", "image/png", "abc", 128, 1, false, [], "graph",
            false, false, false, true,
            [new ImageBlockDetail(BlockReason.FloatingImageUnsupported, "FloatingAnchorUnsupported", "Floating anchor blocked")],
            ImageReviewDisposition.Blocked, 0, null, null, true, true, null,
            new ImagePreviewMetadata("Before", "/word/media/image1.png", "image/png", "PNG", 10, 10, 128, "abc", "72pt", "None", "rId1", null));

        var extraFindings = new List<QaFindingItem>
        {
            new(Guid.NewGuid(), projectId, QaCategory.Structure, QaFindingSeverity.Warning, QaFindingDisposition.Open,
                "Header boundary", "Header untouched", "/word/header1.xml"),
            new(Guid.NewGuid(), projectId, QaCategory.Revision, QaFindingSeverity.Info, QaFindingDisposition.Resolved,
                "Baseline revisions clean", "Zero pre-existing revisions", "/word/document.xml",
                ResolutionNote: "Verified clean", ResolvedBy: "test", ResolvedAtUtc: DateTimeOffset.UtcNow)
        };

        QaAggregateReport report = uc.AggregateQaFindings(new AggregateQaRequest(
            ProjectId: projectId,
            SourceDocxPath: srcEn,
            TextReviewItems: [textPending],
            NumericReviewItems: [numericBlocked],
            Terms: terms,
            ImageReviewItems: [blockedImage],
            LayoutVerificationCompleted: false,
            AdditionalFindings: extraFindings));

        Assert.False(report.CanPublishFormalDelivery);
        Assert.True(report.BlockingOpenCount >= 5);
        Assert.Contains(report.Findings, f => f.Category == QaCategory.Text && f.IsUnresolvedBlocker);
        Assert.Contains(report.Findings, f => f.Category == QaCategory.Numeric && f.IsUnresolvedBlocker);
        Assert.Contains(report.Findings, f => f.Category == QaCategory.Terminology && f.IsUnresolvedBlocker);
        Assert.Contains(report.Findings, f => f.Category == QaCategory.Image && f.IsUnresolvedBlocker);
        Assert.Contains(report.Findings, f => f.Category == QaCategory.Structure);
        Assert.Contains(report.Findings, f => f.Category == QaCategory.Revision);
        Assert.Contains(report.Findings, f => f.Category == QaCategory.Layout && f.IsUnresolvedBlocker);

        // Formal publish must be blocked while any blocking item remains unresolved.
        string bundleDir = Path.Combine(_rootDir, "blocked-bundle");
        PublishDeliveryBundleResult blockedPub = uc.PublishDeliveryBundle(new PublishDeliveryBundleRequest(
            projectId, "BlockedBatch", srcEn, bundleDir, OutputMode.TrackRevisions, report, "qa-tester"));

        Assert.False(blockedPub.Succeeded);
        Assert.Equal("BLOCKED", blockedPub.Status);
        Assert.Contains(BlockReason.UnresolvedQaBlockers, blockedPub.BlockReasons);
        Assert.False(Directory.Exists(bundleDir));
        Assert.Equal(hashes["old_en.docx"], _hasher.ComputeSha256(srcEn));

        // Resolve every blocking finding and verify formal publish unlocks.
        QaAggregateReport resolvedReport = report;
        foreach (QaFindingItem blocker in report.Findings.Where(f => f.IsUnresolvedBlocker).ToList())
        {
            ResolveQaFindingResult res = uc.ResolveFinding(
                resolvedReport,
                blocker.Id,
                blocker.Disposition == QaFindingDisposition.Blocked ? QaFindingDisposition.Waived : QaFindingDisposition.Resolved,
                "Verified by translator in QA gate",
                "qa-tester");
            Assert.True(res.Succeeded, res.Message);
            resolvedReport = res.Report;
        }

        Assert.True(resolvedReport.CanPublishFormalDelivery);
        Assert.Equal(0, resolvedReport.BlockingOpenCount);
    }

    [Fact]
    public void PublishDeliveryBundle_ProducesCompleteBundleWithManifestHashes_LinksWordTrace_AndMigratesSqlite()
    {
        string p009Dir = Path.Combine(_rootDir, "p009-pub");
        var hashes = SyntheticFixtureGenerator.GenerateP009Fixtures(p009Dir);
        string srcEn = Path.Combine(p009Dir, "old_en.docx");
        string wsDir = Path.Combine(_rootDir, "workspace");

        // Pre-seed a v3 SQLite database first to verify backward-compatible migration to v4.
        var repo = new LocalProjectRepository();
        var creator = new CreateProjectAndRegisterSourcesUseCase(_hasher, _safety, repo);
        ProjectCreationResult created = creator.Execute(new CreateProjectRequest(
            wsDir, "T17-Bundle-Project", [new DocumentInput("old_en", srcEn)]));
        Assert.True(created.Succeeded);
        Guid projectId = created.Manifest!.ProjectId;

        var invReader = new OpenXmlDocxInventoryReader(_safety, _hasher);
        DocxStructureInventory inv = invReader.ReadInventory(srcEn);
        DocxBlock p1 = inv.MainBodyBlocks[0];
        int yearIdx = p1.Text.IndexOf("2025", StringComparison.Ordinal);

        var plan = new PatchPlan(
            Guid.NewGuid(),
            srcEn,
            Path.Combine(_rootDir, "placeholder.docx"),
            OutputMode.TrackRevisions,
            [
                new ReplaceTextPatch(
                    Guid.NewGuid(),
                    new BlockLocator("/word/document.xml", p1.StructuralPath, p1.TextHash, p1.ContextHash),
                    yearIdx,
                    yearIdx + 4,
                    "2025",
                    "2026")
            ],
            RevisionAuthor: "DeltaCAT-T17",
            RevisionTimestampUtc: new DateTimeOffset(2026, 12, 10, 12, 0, 0, TimeSpan.Zero));

        var terms = new List<TermEntry>
        {
            new(Guid.NewGuid(), projectId, "合併營業收入", "consolidated operating revenue",
                ["consolidated operating revenue"], p1.StructuralPath, "114年度合併營業收入",
                TermStatus.PendingReview, TermProvenance.ClientGlossary, null, null, null, false, DateTimeOffset.UtcNow)
        };

        QaAndDeliveryBundleUseCase uc = BuildUseCase();
        QaAggregateReport qa = uc.AggregateQaFindings(new AggregateQaRequest(
            ProjectId: projectId,
            SourceDocxPath: srcEn,
            Terms: terms,
            LayoutVerificationCompleted: true,
            LayoutVerificationNote: "Visual layout verified"));

        Assert.True(qa.CanPublishFormalDelivery);

        string bundleDir = Path.Combine(_rootDir, "bundle-v1");
        PublishDeliveryBundleResult pub = uc.PublishDeliveryBundle(new PublishDeliveryBundleRequest(
            ProjectId: projectId,
            BatchName: "T17-Formal-Release",
            SourceDocxPath: srcEn,
            BundleDirectory: bundleDir,
            Mode: OutputMode.TrackRevisions,
            QaReport: qa,
            Actor: "release-translator",
            PatchPlan: plan,
            ExpectedSourceSha256: hashes["old_en.docx"],
            Terms: terms));

        Assert.True(pub.Succeeded, string.Join("; ", pub.Errors));
        Assert.Equal("PUBLISHED", pub.Status);
        Assert.True(pub.StagingCleanedUp);
        Assert.False(Directory.Exists(pub.StagingDirectoryUsed));
        Assert.NotNull(pub.Manifest);
        Assert.NotNull(pub.Snapshot);

        DeliveryBundleManifest manifest = pub.Manifest!;
        Assert.True(File.Exists(manifest.OutputDocxPath));
        Assert.True(File.Exists(manifest.ChangeReportJsonPath));
        Assert.True(File.Exists(manifest.ChangeReportMarkdownPath));
        Assert.True(File.Exists(manifest.PendingTermsCsvPath));
        Assert.True(File.Exists(manifest.QaReportPath));
        Assert.True(File.Exists(manifest.ManifestPath));

        // Verify SHA-256 of every single artifact in delivery-manifest.json matches disk bytes.
        Assert.Equal(5, manifest.Artifacts.Count);
        foreach (DeliveryBundleArtifact artifact in manifest.Artifacts)
        {
            Assert.True(File.Exists(artifact.FullPath));
            Assert.Equal(artifact.Sha256, _hasher.ComputeSha256(artifact.FullPath));
        }

        string csvContent = File.ReadAllText(manifest.PendingTermsCsvPath);
        Assert.Contains("合併營業收入", csvContent, StringComparison.Ordinal);
        Assert.Contains("consolidated operating revenue", csvContent, StringComparison.Ordinal);

        // Verify tracked revisions in published DOCX.
        var projector = new OpenXmlRevisionProjector(_safety, _hasher);
        RevisionProjectionResult proj = projector.ProjectRevisions(manifest.OutputDocxPath);
        Assert.Contains("Year: 2026", string.Join("\n", proj.Blocks.Select(b => b.LatestText)), StringComparison.Ordinal);
        Assert.Contains("Year: 2025", string.Join("\n", proj.Blocks.Select(b => b.OriginalText)), StringComparison.Ordinal);

        // Attach Windows Word verification trace artifact and verify manifest linkage + SQLite persistence.
        string traceJsonPath = Path.Combine(_rootDir, "word-check.json");
        File.WriteAllText(traceJsonPath, """{"openedWithoutRepair":true,"trackRevisionsEnabled":true,"revisionCount":2}""");
        var trace = new WordVerificationTraceRecord(
            TraceId: Guid.NewGuid(),
            ProjectId: projectId,
            BundleId: manifest.BundleId,
            WordVersion: "16.0",
            WordBuild: "16.0.20625",
            DocxPath: manifest.OutputDocxPath,
            DocxSha256: manifest.OutputDocxSha256,
            OpenedWithoutRepair: true,
            TrackRevisionsEnabled: true,
            RevisionCount: 2,
            AcceptAllVerified: true,
            RejectAllVerified: true,
            AcceptOutcomeSummary: "Year: 2026 verified",
            RejectOutcomeSummary: "Year: 2025 restored",
            BeforeWinwordPids: [1001],
            AfterWinwordPids: [1001],
            NewLingeringWinwordPids: [],
            TraceArtifactPath: traceJsonPath,
            TraceArtifactSha256: _hasher.ComputeSha256(traceJsonPath),
            VerifiedAtUtc: DateTimeOffset.UtcNow,
            VerifiedBy: "word-com-runner");

        WordTraceLinkResult linkRes = uc.AttachWordVerificationTrace(bundleDir, trace, "release-translator");
        Assert.True(linkRes.Succeeded, linkRes.Message);
        Assert.NotNull(linkRes.UpdatedManifest?.WordVerificationTrace);
        Assert.Contains(linkRes.UpdatedManifest!.Artifacts, a => a.Kind == DeliveryArtifactKind.WordVerificationTraceJson);

        // Persist to SQLite and verify migration v4 tables + foreign key safety.
        repo.SaveQaFindings(projectId, qa.Findings, pub.AuditEvents);
        repo.SaveDeliverySnapshot(linkRes.UpdatedSnapshot!, trace, [linkRes.AuditEvent!]);

        Assert.Equal(qa.Findings.Count, repo.GetQaFindings(projectId).Count);
        Assert.Single(repo.GetDeliverySnapshots(projectId));
        Assert.Single(repo.GetWordVerificationTraces(projectId));

        DeliveryBundleManifest? reloadedManifest = JsonSerializer.Deserialize<DeliveryBundleManifest>(
            File.ReadAllText(manifest.ManifestPath), JsonOpts);
        Assert.NotNull(reloadedManifest?.WordVerificationTrace);
        Assert.Equal(trace.TraceId, reloadedManifest!.WordVerificationTrace!.TraceId);
        Assert.Equal(hashes["old_en.docx"], _hasher.ComputeSha256(srcEn));

        using var conn = new SqliteConnection($"Data Source={created.DatabasePath};Pooling=false");
        conn.Open();
        using var migCmd = conn.CreateCommand();
        migCmd.CommandText = "SELECT COUNT(1) FROM SchemaMigrations WHERE Version = 4;";
        Assert.Equal(1L, (long)(migCmd.ExecuteScalar() ?? 0L));
        using var maxCmd = conn.CreateCommand();
        maxCmd.CommandText = "SELECT MAX(Version) FROM SchemaMigrations;";
        Assert.True((long)(maxCmd.ExecuteScalar() ?? 0L) >= 4L);
    }

    [Fact]
    public void PublishDeliveryBundle_FaultInjectionAndLockedTarget_RollbackAndPreserveSourceAndExistingBundle()
    {
        string p009Dir = Path.Combine(_rootDir, "p009-fault");
        var hashes = SyntheticFixtureGenerator.GenerateP009Fixtures(p009Dir);
        string srcEn = Path.Combine(p009Dir, "old_en.docx");
        Guid projectId = Guid.NewGuid();

        QaAndDeliveryBundleUseCase uc = BuildUseCase();
        QaAggregateReport qa = uc.AggregateQaFindings(new AggregateQaRequest(
            ProjectId: projectId,
            SourceDocxPath: srcEn,
            LayoutVerificationCompleted: true));

        string bundleDir = Path.Combine(_rootDir, "atomic-bundle");
        PublishDeliveryBundleResult baseline = uc.PublishDeliveryBundle(new PublishDeliveryBundleRequest(
            projectId, "Baseline", srcEn, bundleDir, OutputMode.Redline, qa, "qa-tester"));
        Assert.True(baseline.Succeeded);

        // Snapshot every existing file SHA-256 in the bundle directory before injecting faults.
        Dictionary<string, string> priorBundleHashes = Directory.GetFiles(bundleDir)
            .ToDictionary(f => f, f => _hasher.ComputeSha256(f), StringComparer.OrdinalIgnoreCase);

        foreach (BundleFaultInjectionKind fault in new[]
        {
            BundleFaultInjectionKind.SourceHashDriftBeforePublish,
            BundleFaultInjectionKind.MidFlightValidationFailure,
            BundleFaultInjectionKind.BundleWriteFailureAfterStage
        })
        {
            PublishDeliveryBundleResult faultRes = uc.PublishDeliveryBundle(new PublishDeliveryBundleRequest(
                projectId, "FaultRun", srcEn, bundleDir, OutputMode.Redline, qa, "qa-tester",
                FaultInjection: fault));
            Assert.False(faultRes.Succeeded);
            Assert.True(faultRes.StagingCleanedUp);
            Assert.False(Directory.Exists(faultRes.StagingDirectoryUsed));
            foreach (var kv in priorBundleHashes)
            {
                Assert.Equal(kv.Value, _hasher.ComputeSha256(kv.Key));
            }
        }

        // Lock output-delivery.docx exclusively while another staged file moves first -> verifies true rollback!
        string lockedDocx = Path.Combine(bundleDir, "output-delivery.docx");
        using (var lockStream = new FileStream(lockedDocx, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            PublishDeliveryBundleResult lockedRes = uc.PublishDeliveryBundle(new PublishDeliveryBundleRequest(
                projectId, "LockedRun", srcEn, bundleDir, OutputMode.Redline, qa, "qa-tester"));
            Assert.False(lockedRes.Succeeded);
            Assert.Contains(BlockReason.DestinationFileLocked, lockedRes.BlockReasons);
            Assert.True(lockedRes.RollbackPerformed);
            Assert.True(lockedRes.StagingCleanedUp);
        }

        // Verify ALL pre-existing files in bundleDir match exact pre-failure bytes & source DOCX is untouched.
        foreach (var kv in priorBundleHashes)
        {
            Assert.Equal(kv.Value, _hasher.ComputeSha256(kv.Key));
        }
        Assert.Equal(hashes["old_en.docx"], _hasher.ComputeSha256(srcEn));
    }
}
