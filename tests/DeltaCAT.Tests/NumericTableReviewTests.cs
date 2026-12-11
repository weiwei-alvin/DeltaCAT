using DeltaCAT.Application;
using DeltaCAT.Domain;
using DeltaCAT.FixtureGenerator;
using DeltaCAT.Infrastructure;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;

namespace DeltaCAT.Tests;

public sealed class NumericTableReviewTests : IDisposable
{
    private readonly string _rootDir;
    private readonly Sha256FileHasher _hasher = new();

    public NumericTableReviewTests()
    {
        _rootDir = Path.Combine(Path.GetTempPath(), $"deltacat-t15-tests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_rootDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_rootDir))
        {
            Directory.Delete(_rootDir, recursive: true);
        }
    }

    private static NumericPolicy DefaultApprovedPolicy() => new(
        Id: "pol-n01-n12-v1",
        ProjectId: "deltacat-p0-010",
        Version: "1.0.0",
        Scope: "synthetic-n01-n12",
        ApproveRocToGregorianPositiveYear: true,
        RenderYiAsBillionWithCurrency: true,
        PreserveThousandsScale: true,
        PreserveTrailingDecimalZeros: true,
        PreserveLeadingZeroIdentifiers: true,
        ApprovedBy: "nie-policy-board");

    private (NumericTableReviewUseCase UseCase, InMemoryFakeTmSink TmSink) BuildUseCase()
    {
        var safety = new DocxSafetyInspector();
        var invReader = new OpenXmlDocxInventoryReader(safety, _hasher);
        var tableReader = new OpenXmlTableInventoryReader(safety, _hasher);
        var revProjector = new OpenXmlRevisionProjector(safety, _hasher);
        var tmSink = new InMemoryFakeTmSink();
        var nie = new NumericIntelligenceUseCase(_hasher, safety, invReader, tableReader, tmSink);
        var redlineApply = new ApplyPatchPlanUseCase(_hasher, safety, new OpenXmlRedlinePatcher(safety, _hasher));
        var trackedApply = new ApplyPatchPlanUseCase(_hasher, safety, new OpenXmlTrackedRevisionPatcher(safety, _hasher));
        var exporter = new TransactionalExportUseCase(_hasher, safety, invReader, revProjector, redlineApply, trackedApply);
        var useCase = new NumericTableReviewUseCase(
            _hasher, invReader, tableReader, revProjector, nie, exporter, tmSink, redlineApply);
        return (useCase, tmSink);
    }

    [Fact]
    public void LoadSession_ExtractsTableHeaders_RowLabels_MergeSpans_AndNieEvidence_AcrossN02AndN03()
    {
        string nDir = Path.Combine(_rootDir, "n01-n12");
        SyntheticFixtureGenerator.GenerateN01ToN12Fixtures(nDir);
        var (useCase, _) = BuildUseCase();
        NumericPolicy policy = DefaultApprovedPolicy();

        // N02: Multi-layer merged header (Fiscal Year gridSpan=2, Item vMerge=restart/continue)
        NumericTableReviewSession n02 = useCase.LoadReviewSession(new LoadNumericTableReviewRequest(
            Guid.NewGuid(),
            "n02",
            Path.Combine(nDir, "n02", "old_zh.docx"),
            Path.Combine(nDir, "n02", "new_zh.docx"),
            Path.Combine(nDir, "n02", "old_en.docx"),
            policy));

        NumericTableReviewItem rev2026 = Assert.Single(n02.Items, i => i.SuggestedTargetText == "56,000");
        Assert.Equal(NumericReviewItemKind.TablePureNumeric, rev2026.Kind);
        Assert.Equal(TmRoute.NoneNumericTableCell, rev2026.TmRoute);
        Assert.NotNull(rev2026.TableStructure);
        Assert.Equal("Operating Revenue (NT$ Thousands)", rev2026.TableStructure!.RowLabel);
        Assert.Contains("Fiscal Year", rev2026.TableStructure.ColumnHeaders);
        Assert.Contains("2026", rev2026.TableStructure.ColumnHeaders);
        Assert.Contains("gridSpan=2", rev2026.TableStructure.MergeSpanSummary, StringComparison.Ordinal);
        Assert.Equal(1000m, rev2026.TableStructure.TableScale);
        Assert.Equal("NT$", rev2026.TableStructure.TableCurrency);
        Assert.Contains(rev2026.Evidence, e => e.Source == "RowLabel");
        Assert.Contains(rev2026.Evidence, e => e.Source == "MergeSpan");
        Assert.Contains(rev2026.Evidence, e => e.Source == "TableHeaders");

        NumericTableReviewItem hist2025 = Assert.Single(n02.Items, i => i.SuggestedTargetText == "50,000");
        Assert.Equal(NumericReviewDisposition.Unchanged, hist2025.Disposition);

        // N03: Context separation (ROC Year -> 2026, Employees -> 115, Stock Code -> 0115)
        NumericTableReviewSession n03 = useCase.LoadReviewSession(new LoadNumericTableReviewRequest(
            Guid.NewGuid(),
            "n03",
            Path.Combine(nDir, "n03", "old_zh.docx"),
            Path.Combine(nDir, "n03", "new_zh.docx"),
            Path.Combine(nDir, "n03", "old_en.docx"),
            policy));

        Assert.Contains(n03.Items, i => i.SemanticType == NumericSemanticType.Year && i.SuggestedTargetText == "2026" && i.TmRoute == TmRoute.NoneNumericTableCell);
        Assert.Contains(n03.Items, i => i.SemanticType == NumericSemanticType.Quantity && i.SuggestedTargetText == "115" && i.TmRoute == TmRoute.NoneNumericTableCell);
        Assert.Contains(n03.Items, i => i.SemanticType == NumericSemanticType.Identifier && i.SuggestedTargetText == "0115" && i.Disposition == NumericReviewDisposition.Unchanged);
    }

    [Fact]
    public void TablePureNumeric_UpdatesMatchingNewYearCell_NeverEntersGeneralTm_AndPassesIndependentQa_RedlineAndTracked()
    {
        string nDir = Path.Combine(_rootDir, "n01-n12");
        var hashes = SyntheticFixtureGenerator.GenerateN01ToN12Fixtures(nDir);
        var (useCase, tmSink) = BuildUseCase();
        NumericPolicy policy = DefaultApprovedPolicy();

        // 1. N02 Redline + Tracked
        NumericTableReviewSession n02 = useCase.LoadReviewSession(new LoadNumericTableReviewRequest(
            Guid.NewGuid(), "n02",
            Path.Combine(nDir, "n02", "old_zh.docx"),
            Path.Combine(nDir, "n02", "new_zh.docx"),
            Path.Combine(nDir, "n02", "old_en.docx"),
            policy));

        var (n02Approved, _, approvedCount, _) = useCase.ApproveAllExact(n02, "translator");
        Assert.Equal(1, approvedCount);

        string n02RedOut = Path.Combine(_rootDir, "n02-redline.docx");
        NumericTableApplyResult n02RedRes = useCase.ApplyApprovedUpdates(new ApplyNumericTableReviewRequest(
            n02Approved, n02RedOut, OutputMode.Redline, "translator", RouteVerifiedProseToTm: true));
        Assert.True(n02RedRes.Succeeded, n02RedRes.Message);
        Assert.NotNull(n02RedRes.QaReport);
        Assert.True(n02RedRes.QaReport!.Succeeded);
        Assert.True(n02RedRes.QaReport.ZeroTableNumericTmPollutionVerified);
        Assert.Empty(tmSink.Entries);

        string n02TrkOut = Path.Combine(_rootDir, "n02-tracked.docx");
        NumericTableApplyResult n02TrkRes = useCase.ApplyApprovedUpdates(new ApplyNumericTableReviewRequest(
            n02Approved, n02TrkOut, OutputMode.TrackRevisions, "translator", RouteVerifiedProseToTm: true));
        Assert.True(n02TrkRes.Succeeded, n02TrkRes.Message);
        Assert.True(n02TrkRes.QaReport!.Succeeded);
        Assert.Empty(tmSink.Entries);

        // 2. N08 Historical columns 2024/2025 untouched while 2026 updates to 135
        NumericTableReviewSession n08 = useCase.LoadReviewSession(new LoadNumericTableReviewRequest(
            Guid.NewGuid(), "n08",
            Path.Combine(nDir, "n08", "old_zh.docx"),
            Path.Combine(nDir, "n08", "new_zh.docx"),
            Path.Combine(nDir, "n08", "old_en.docx"),
            policy));
        var (n08Approved, _, n08Count, _) = useCase.ApproveAllExact(n08, "translator");
        Assert.Equal(1, n08Count);
        string n08Out = Path.Combine(_rootDir, "n08-tracked.docx");
        NumericTableApplyResult n08Res = useCase.ApplyApprovedUpdates(new ApplyNumericTableReviewRequest(
            n08Approved, n08Out, OutputMode.TrackRevisions, "translator", RouteVerifiedProseToTm: true));
        Assert.True(n08Res.Succeeded, n08Res.Message);
        Assert.Equal(3, n08Res.QaReport!.PassedCount);
        Assert.Empty(tmSink.Entries);

        // 3. N09 Prose ratio (13.0%) + Table negative ((1,500)) + Table thousands (56,000)
        // With RouteVerifiedProseToTm=true, ONLY the prose paragraph enters TM; ZERO table numeric entries enter TM.
        NumericTableReviewSession n09 = useCase.LoadReviewSession(new LoadNumericTableReviewRequest(
            Guid.NewGuid(), "n09",
            Path.Combine(nDir, "n09", "old_zh.docx"),
            Path.Combine(nDir, "n09", "new_zh.docx"),
            Path.Combine(nDir, "n09", "old_en.docx"),
            policy));
        var (n09Approved, _, n09Count, _) = useCase.ApproveAllExact(n09, "translator");
        Assert.Equal(3, n09Count);

        string n09Out = Path.Combine(_rootDir, "n09-redline.docx");
        NumericTableApplyResult n09Res = useCase.ApplyApprovedUpdates(new ApplyNumericTableReviewRequest(
            n09Approved, n09Out, OutputMode.Redline, "translator", RouteVerifiedProseToTm: true));
        Assert.True(n09Res.Succeeded, n09Res.Message);
        Assert.True(n09Res.QaReport!.Succeeded);
        Assert.True(n09Res.QaReport.ZeroTableNumericTmPollutionVerified);
        Assert.Single(tmSink.Entries);
        Assert.Equal("/w:document/w:body/w:p[1]", tmSink.Entries[0].BlockStructuralPath);
        Assert.Contains("13.0%", tmSink.Entries[0].TargetEnParagraph, StringComparison.Ordinal);

        // Fixture SHA-256 invariance check
        foreach (var kv in hashes.Where(k => k.Key.EndsWith(".docx", StringComparison.OrdinalIgnoreCase)))
        {
            Assert.Equal(kv.Value, _hasher.ComputeSha256(Path.Combine(nDir, kv.Key)));
        }
    }

    [Fact]
    public void FailClosed_BlocksAmbiguity_ColumnMismatch_MissingValues_ScaleMismatch_NestedAndIrregularTables()
    {
        string nDir = Path.Combine(_rootDir, "n01-n12");
        SyntheticFixtureGenerator.GenerateN01ToN12Fixtures(nDir);
        string s06Dir = Path.Combine(_rootDir, "s06");
        SyntheticFixtureGenerator.GenerateS06Fixtures(s06Dir);
        var (useCase, tmSink) = BuildUseCase();
        NumericPolicy policy = DefaultApprovedPolicy();

        // 1. N04 ambiguous standalone 115 -> NeedsManualConfirmation; cannot auto-approve or apply without explicit confirmation
        NumericTableReviewSession n04 = useCase.LoadReviewSession(new LoadNumericTableReviewRequest(
            Guid.NewGuid(), "n04",
            Path.Combine(nDir, "n04", "old_zh.docx"),
            Path.Combine(nDir, "n04", "new_zh.docx"),
            Path.Combine(nDir, "n04", "old_en.docx"),
            policy));
        NumericTableReviewItem n04Item = Assert.Single(n04.Items);
        Assert.Equal(NumericReviewDisposition.NeedsManualConfirmation, n04Item.Disposition);
        var (_, _, n04AutoCount, _) = useCase.ApproveAllExact(n04, "translator");
        Assert.Equal(0, n04AutoCount);
        var n04BlockedConfirm = useCase.ConfirmItem(n04, n04Item.Id, "115", "translator", explicitConfirmation: false);
        Assert.False(n04BlockedConfirm.Succeeded);
        var n04BlockedApply = useCase.ApplyApprovedUpdates(new ApplyNumericTableReviewRequest(
            n04, Path.Combine(_rootDir, "n04-blocked.docx"), OutputMode.Redline, "translator"));
        Assert.False(n04BlockedApply.Succeeded);

        // Explicit confirmation succeeds and passes QA
        var n04Confirmed = useCase.ConfirmItem(n04, n04Item.Id, "115", "translator", explicitConfirmation: true);
        Assert.True(n04Confirmed.Succeeded);
        var n04Applied = useCase.ApplyApprovedUpdates(new ApplyNumericTableReviewRequest(
            n04Confirmed.Session, Path.Combine(_rootDir, "n04-ok.docx"), OutputMode.Redline, "translator"));
        Assert.True(n04Applied.Succeeded);

        // 2. N11 Missing values (0 vs "" vs — vs N/A): missing-value transitions require manual confirmation & cannot conflate — with 0
        NumericTableReviewSession n11 = useCase.LoadReviewSession(new LoadNumericTableReviewRequest(
            Guid.NewGuid(), "n11",
            Path.Combine(nDir, "n11", "old_zh.docx"),
            Path.Combine(nDir, "n11", "new_zh.docx"),
            Path.Combine(nDir, "n11", "old_en.docx"),
            policy));
        NumericTableReviewItem emDash = Assert.Single(n11.Items, i => i.SourceRawValue == "—");
        Assert.Equal(NumericReviewDisposition.NeedsManualConfirmation, emDash.Disposition);
        var badConflation = useCase.ConfirmItem(n11, emDash.Id, "0", "translator", explicitConfirmation: true);
        Assert.False(badConflation.Succeeded);

        var (n11Step1, _, _, _) = useCase.ApproveAllExact(n11, "translator"); // approves "0"
        var n11Step2 = useCase.ConfirmItem(n11Step1, emDash.Id, "—", "translator", explicitConfirmation: true);
        Assert.True(n11Step2.Succeeded);
        NumericTableReviewItem naItem = Assert.Single(n11Step2.Session.Items, i => i.SourceRawValue == "N/A");
        var n11Step3 = useCase.ConfirmItem(n11Step2.Session, naItem.Id, "N/A", "translator", explicitConfirmation: true);
        Assert.True(n11Step3.Succeeded);

        var n11Res = useCase.ApplyApprovedUpdates(new ApplyNumericTableReviewRequest(
            n11Step3.Session, Path.Combine(_rootDir, "n11-redline.docx"), OutputMode.Redline, "translator"));
        Assert.True(n11Res.Succeeded, n11Res.Message);
        Assert.Equal(4, n11Res.QaReport!.PassedCount);

        // 3. N12 Column mismatch -> Blocked; cannot approve or apply
        NumericTableReviewSession n12 = useCase.LoadReviewSession(new LoadNumericTableReviewRequest(
            Guid.NewGuid(), "n12",
            Path.Combine(nDir, "n12", "old_zh.docx"),
            Path.Combine(nDir, "n12", "new_zh.docx"),
            Path.Combine(nDir, "n12", "old_en.docx"),
            policy));
        Assert.Contains(n12.Items, i => i.IsBlocked && i.BlockReason == BlockReason.ColumnMismatchBlocked);
        var n12Apply = useCase.ApplyApprovedUpdates(new ApplyNumericTableReviewRequest(
            n12, Path.Combine(_rootDir, "n12-blocked.docx"), OutputMode.Redline, "translator"));
        Assert.False(n12Apply.Succeeded);

        // 4. Scale mismatch synthetic case: new_zh has 千元 (1000) while old_en lacks Thousands (1)
        string scaleDir = Path.Combine(_rootDir, "scale-mismatch");
        Directory.CreateDirectory(scaleDir);
        string scaleNewZh = Path.Combine(scaleDir, "new_zh.docx");
        string scaleOldEn = Path.Combine(scaleDir, "old_en.docx");
        WriteSimpleTableDocx(scaleNewZh, "單位：新台幣千元", "項目", "2026", "營業收入", "56,000");
        WriteSimpleTableDocx(scaleOldEn, "Summary Table", "Item", "2026", "Operating Revenue", "52,000");

        NumericTableReviewSession scaleSession = useCase.LoadReviewSession(new LoadNumericTableReviewRequest(
            Guid.NewGuid(), "scale-check", null, scaleNewZh, scaleOldEn, policy));
        NumericTableReviewItem scaleItem = Assert.Single(scaleSession.Items);
        Assert.Equal(NumericReviewDisposition.NeedsManualConfirmation, scaleItem.Disposition);
        Assert.Equal(BlockReason.AmbiguousNumericContext, scaleItem.BlockReason);

        // Also check N02 rejects entering unscaled 56,000,000 when table policy preserves thousands scale
        NumericTableReviewSession n02 = useCase.LoadReviewSession(new LoadNumericTableReviewRequest(
            Guid.NewGuid(), "n02-scale-guard",
            Path.Combine(nDir, "n02", "old_zh.docx"),
            Path.Combine(nDir, "n02", "new_zh.docx"),
            Path.Combine(nDir, "n02", "old_en.docx"),
            policy));
        NumericTableReviewItem n02Rev = Assert.Single(n02.Items, i => i.SuggestedTargetText == "56,000");
        var unscaledReject = useCase.ConfirmItem(n02, n02Rev.Id, "56,000,000", "translator", explicitConfirmation: true);
        Assert.False(unscaledReject.Succeeded);

        // 5. S06 Natural language merged table cell updates safely while nested/irregular tables remain blocked
        string s06OldEn = Path.Combine(s06Dir, "old_en.docx");
        NumericTableReviewSession s06Session = useCase.LoadReviewSession(new LoadNumericTableReviewRequest(
            Guid.NewGuid(), "s06-nl", s06OldEn, s06OldEn, s06OldEn, policy,
            NaturalLanguageSeeds:
            [
                new NaturalLanguageCellSeed("/w:document/w:body/w:tbl[2]", 0, 1, "巢狀儲存格", "Blocked nested"),
                new NaturalLanguageCellSeed("/w:document/w:body/w:tbl[3]", 0, 1, "不規則欄", "Blocked irregular")
            ]));

        Assert.Contains(s06Session.Items, i => i.IsBlocked && i.BlockReason == BlockReason.NestedTableUnsupported);
        Assert.Contains(s06Session.Items, i => i.IsBlocked && i.BlockReason == BlockReason.IrregularTableGrid);

        NumericTableReviewItem mergedNl = Assert.Single(s06Session.Items, i =>
            i.Kind == NumericReviewItemKind.TableNaturalLanguage &&
            i.TableStructure?.TableStructuralPath == "/w:document/w:body/w:tbl[1]" &&
            i.OldEnBlockText == "Target merged cell text");
        Assert.Equal(2, mergedNl.TableStructure!.GridSpan);
        Assert.Equal(NumericReviewDisposition.NeedsManualConfirmation, mergedNl.Disposition);

        var nlConfirmed = useCase.ConfirmItem(s06Session, mergedNl.Id, "Updated merged cell text", "translator", explicitConfirmation: true);
        Assert.True(nlConfirmed.Succeeded);
        string s06Out = Path.Combine(_rootDir, "s06-nl-redline.docx");
        var s06Res = useCase.ApplyApprovedUpdates(new ApplyNumericTableReviewRequest(
            nlConfirmed.Session, s06Out, OutputMode.Redline, "translator", AllowPartialDraftWithoutResolvingAllBlockers: true));
        Assert.True(s06Res.Succeeded, s06Res.Message);
        Assert.Empty(tmSink.Entries);
    }

    [Fact]
    public void StaleInvalidation_ReopenVoidPatch_AndPostUpdateQa_DetectsWrongOrMissingValue()
    {
        string nDir = Path.Combine(_rootDir, "n01-n12");
        SyntheticFixtureGenerator.GenerateN01ToN12Fixtures(nDir);
        var (useCase, _) = BuildUseCase();
        NumericPolicy policy = DefaultApprovedPolicy();

        string n07OldEn = Path.Combine(nDir, "n07", "old_en.docx");
        NumericTableReviewSession n07 = useCase.LoadReviewSession(new LoadNumericTableReviewRequest(
            Guid.NewGuid(), "n07",
            Path.Combine(nDir, "n07", "old_zh.docx"),
            Path.Combine(nDir, "n07", "new_zh.docx"),
            n07OldEn,
            policy));
        NumericTableReviewItem n07Item = Assert.Single(n07.Items);

        // Approve then reopen -> patch voided
        var approved = useCase.ConfirmItem(n07, n07Item.Id, "13,456", "translator");
        Assert.True(approved.Succeeded);
        Guid oldPatchId = approved.Item!.ActivePatchId!.Value;

        var reopened = useCase.ReopenItem(approved.Session, n07Item.Id, "translator", "Double check Net Income");
        Assert.True(reopened.Succeeded);
        Assert.Equal(NumericReviewDisposition.Reopened, reopened.Item!.Disposition);
        Assert.Equal(PatchLifecycleStatus.Voided, reopened.Item.PatchStatus);
        Assert.Equal(oldPatchId, reopened.AuditEvent!.EntityId);

        // Re-approve then simulate upstream drift -> StaleInvalidated, apply blocked
        var reapproved = useCase.ConfirmItem(reopened.Session, n07Item.Id, "13,456", "translator");
        Assert.True(reapproved.Succeeded);

        var safety = new DocxSafetyInspector();
        var inv = new OpenXmlDocxInventoryReader(safety, _hasher).ReadInventory(n07OldEn);
        var tbl = new OpenXmlTableInventoryReader(safety, _hasher).ReadTables(n07OldEn);
        var (staleSession, staleAudits, invalidated) = useCase.ValidateFreshness(
            reapproved.Session, "drifted-source-sha", inv, tbl, "system");
        Assert.Equal(1, invalidated);
        Assert.Single(staleAudits);
        Assert.Equal(NumericReviewDisposition.StaleInvalidated, staleSession.Items[0].Disposition);

        var blockedApply = useCase.ApplyApprovedUpdates(new ApplyNumericTableReviewRequest(
            staleSession, Path.Combine(_rootDir, "n07-stale.docx"), OutputMode.Redline, "translator"));
        Assert.False(blockedApply.Succeeded);

        // Independent QA catches unpatched / wrong value in output DOCX (checking old_en where cell still has 12,345 instead of 13,456)
        NumericTableQaReport badQa = useCase.VerifyPostUpdateOutput(reapproved.Session, n07OldEn, OutputMode.Redline);
        Assert.False(badQa.Succeeded);
        Assert.Equal(1, badQa.FailedCount);
        Assert.Contains(badQa.Items, i => i.Status == QaStatus.Fail && !i.ValuePassed);
    }

    private static void WriteSimpleTableDocx(
        string outputPath,
        string noteText,
        string col0Header,
        string col1Header,
        string rowLabel,
        string cellValue)
    {
        using WordprocessingDocument doc = WordprocessingDocument.Create(outputPath, WordprocessingDocumentType.Document);
        MainDocumentPart main = doc.AddMainDocumentPart();
        var body = new Body(
            new Paragraph(new Run(new Text(noteText))),
            new Table(
                new TableGrid(new GridColumn { Width = "3600" }, new GridColumn { Width = "3600" }),
                new TableRow(
                    new TableRowProperties(new TableHeader()),
                    new TableCell(new Paragraph(new Run(new Text(col0Header)))),
                    new TableCell(new Paragraph(new Run(new Text(col1Header))))),
                new TableRow(
                    new TableCell(new Paragraph(new Run(new Text(rowLabel)))),
                    new TableCell(new Paragraph(new Run(new Text(cellValue)))))));
        main.Document = new Document(body);
        main.Document.Save();
    }
}
