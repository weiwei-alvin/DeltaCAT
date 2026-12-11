using System.Text.Json;
using DeltaCAT.Application;
using DeltaCAT.Domain;
using DeltaCAT.FixtureGenerator;
using DeltaCAT.Infrastructure;

namespace DeltaCAT.Tests;

public sealed class NumericIntelligenceTests : IDisposable
{
    private readonly string _rootDir;
    private readonly Sha256FileHasher _hasher = new();

    public NumericIntelligenceTests()
    {
        _rootDir = Path.Combine(Path.GetTempPath(), $"deltacat-nie-tdd-{Guid.NewGuid():N}");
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

    private NumericIntelligenceUseCase BuildUseCase(ITmSink? tmSink = null)
    {
        var safety = new DocxSafetyInspector();
        return new NumericIntelligenceUseCase(
            _hasher,
            safety,
            new OpenXmlDocxInventoryReader(safety, _hasher),
            new OpenXmlTableInventoryReader(safety, _hasher),
            tmSink ?? new InMemoryFakeTmSink());
    }

    [Fact]
    public void N01ToN11_ContextClassification_Normalization_And_TmIsolation_MatchSpec()
    {
        string nDir = Path.Combine(_rootDir, "n01-n12");
        var fixtureHashes = SyntheticFixtureGenerator.GenerateN01ToN12Fixtures(nDir);
        var tmSink = new InMemoryFakeTmSink();
        var useCase = BuildUseCase(tmSink);
        NumericPolicy policy = DefaultApprovedPolicy();

        // N01: Split runs "年份：" / "115" / "年" -> Year: 2026
        NumericAnalysisResult n01 = useCase.AnalyzeCase(new AnalyzeNumericCaseRequest(
            "n01",
            Path.Combine(nDir, "n01", "old_zh.docx"),
            Path.Combine(nDir, "n01", "new_zh.docx"),
            Path.Combine(nDir, "n01", "old_en.docx"),
            policy));
        NumericDecision n01Dec = Assert.Single(n01.Decisions);
        Assert.Equal(DecisionAction.Exact, n01Dec.Action);
        Assert.Equal("2026", n01Dec.Rendered);
        Assert.Contains(n01.SourceOccurrences, o =>
            o.SemanticType == NumericSemanticType.Year &&
            o.Calendar == CalendarSystem.Roc &&
            o.CanonicalDecimalString == "2026" &&
            o.SpanList.Count >= 1);

        // N02: Split label cell & value cell under multi-layer merged header (Fiscal Year -> 2026)
        NumericAnalysisResult n02 = useCase.AnalyzeCase(new AnalyzeNumericCaseRequest(
            "n02",
            Path.Combine(nDir, "n02", "old_zh.docx"),
            Path.Combine(nDir, "n02", "new_zh.docx"),
            Path.Combine(nDir, "n02", "old_en.docx"),
            policy));
        NumericDecision n02Rev = Assert.Single(n02.Decisions, d => d.Rendered == "56,000");
        Assert.Equal(DecisionAction.Exact, n02Rev.Action);
        Assert.Equal(TmRoute.NoneNumericTableCell, n02Rev.TmRoute);
        Assert.Equal("/w:document/w:body/w:tbl[1]/w:tr[3]/w:tc[3]/w:p[1]", n02Rev.TargetLocator!.StructuralPath);
        NumericOccurrence n02Occ = Assert.Single(n02.SourceOccurrences, o => o.Id == n02Rev.SourceOccurrenceId);
        Assert.Contains("2026", n02Occ.HeaderIds);
        Assert.Contains(n02.Decisions, d => d.Action == DecisionAction.Unchanged && d.Rendered == "50,000");

        // N03: 115 (ROC Year -> 2026) vs 115人 (Employees -> 115) vs 0115 (Stock Code -> 0115)
        NumericAnalysisResult n03 = useCase.AnalyzeCase(new AnalyzeNumericCaseRequest(
            "n03",
            Path.Combine(nDir, "n03", "old_zh.docx"),
            Path.Combine(nDir, "n03", "new_zh.docx"),
            Path.Combine(nDir, "n03", "old_en.docx"),
            policy));
        Assert.Contains(n03.Decisions, d => d.Rendered == "2026" && d.Action == DecisionAction.Exact);
        Assert.Contains(n03.Decisions, d => d.Rendered == "115" && d.Action == DecisionAction.Exact);
        Assert.Contains(n03.Decisions, d => d.Rendered == "0115" && d.Action == DecisionAction.Unchanged);
        Assert.DoesNotContain(n03.Decisions, d => d.TargetLocator?.StructuralPath.Contains("tr[4]") == true && d.Rendered == "2026");

        // N04: Unlabelled ambiguous 115 -> REVIEW, zero TM write
        NumericAnalysisResult n04 = useCase.AnalyzeCase(new AnalyzeNumericCaseRequest(
            "n04",
            Path.Combine(nDir, "n04", "old_zh.docx"),
            Path.Combine(nDir, "n04", "new_zh.docx"),
            Path.Combine(nDir, "n04", "old_en.docx"),
            policy));
        NumericDecision n04Dec = Assert.Single(n04.Decisions);
        Assert.Equal(DecisionAction.Review, n04Dec.Action);
        Assert.Equal(BlockReason.AmbiguousNumericContext, n04Dec.BlockReason);
        Assert.Equal(TmRoute.None, n04Dec.TmRoute);

        // N05: Repeated headers & duplicate ambiguous target -> BLOCKED
        NumericAnalysisResult n05 = useCase.AnalyzeCase(new AnalyzeNumericCaseRequest(
            "n05",
            Path.Combine(nDir, "n05", "old_zh.docx"),
            Path.Combine(nDir, "n05", "new_zh.docx"),
            Path.Combine(nDir, "n05", "old_en.docx"),
            policy));
        Assert.NotEmpty(n05.Decisions);
        Assert.All(n05.Decisions, d => Assert.Equal(DecisionAction.Blocked, d.Action));

        // N06: Prose 115年度 + 56億元 -> 2026 + NT$5.6 billion; TM write ONLY when approved & QA verified
        NumericAnalysisResult n06Unapproved = useCase.AnalyzeCase(new AnalyzeNumericCaseRequest(
            "n06",
            Path.Combine(nDir, "n06", "old_zh.docx"),
            Path.Combine(nDir, "n06", "new_zh.docx"),
            Path.Combine(nDir, "n06", "old_en.docx"),
            policy,
            ApproveFullParagraphForTm: false));
        Assert.Contains(n06Unapproved.Decisions, d => d.Rendered == "NT$5.6 billion" && d.Action == DecisionAction.Exact && d.TmRoute == TmRoute.ApprovedFullParagraphOnly);
        Assert.Empty(tmSink.Entries);

        NumericAnalysisResult n06Approved = useCase.AnalyzeCase(new AnalyzeNumericCaseRequest(
            "n06",
            Path.Combine(nDir, "n06", "old_zh.docx"),
            Path.Combine(nDir, "n06", "new_zh.docx"),
            Path.Combine(nDir, "n06", "old_en.docx"),
            policy,
            ApproveFullParagraphForTm: true));
        Assert.Single(tmSink.Entries);
        Assert.Equal("n06", tmSink.Entries[0].CaseId);
        Assert.Equal(TmRoute.ApprovedFullParagraphOnly, tmSink.Entries[0].Route);
        Assert.True(tmSink.Entries[0].IsApproved && tmSink.Entries[0].IsQaVerified);

        int tmCountAfterN06 = tmSink.Entries.Count;

        // N07: Pure table numeric cell -> exact update, ZERO TM entry even when ApproveFullParagraphForTm=true
        NumericAnalysisResult n07 = useCase.AnalyzeCase(new AnalyzeNumericCaseRequest(
            "n07",
            Path.Combine(nDir, "n07", "old_zh.docx"),
            Path.Combine(nDir, "n07", "new_zh.docx"),
            Path.Combine(nDir, "n07", "old_en.docx"),
            policy,
            ApproveFullParagraphForTm: true));
        NumericDecision n07Dec = Assert.Single(n07.Decisions);
        Assert.Equal(DecisionAction.Exact, n07Dec.Action);
        Assert.Equal("13,456", n07Dec.Rendered);
        Assert.Equal(TmRoute.NoneNumericTableCell, n07Dec.TmRoute);
        Assert.Equal(tmCountAfterN06, tmSink.Entries.Count);

        // N08: Historical columns 2024 / 2025 / 2026 never swapped
        NumericAnalysisResult n08 = useCase.AnalyzeCase(new AnalyzeNumericCaseRequest(
            "n08",
            Path.Combine(nDir, "n08", "old_zh.docx"),
            Path.Combine(nDir, "n08", "new_zh.docx"),
            Path.Combine(nDir, "n08", "old_en.docx"),
            policy));
        Assert.Contains(n08.Decisions, d => d.Rendered == "100" && d.Action == DecisionAction.Unchanged);
        Assert.Contains(n08.Decisions, d => d.Rendered == "110" && d.Action == DecisionAction.Unchanged);
        NumericDecision n08Updated = Assert.Single(n08.Decisions, d => d.Rendered == "135");
        Assert.Equal(DecisionAction.Exact, n08Updated.Action);
        Assert.Equal("/w:document/w:body/w:tbl[1]/w:tr[2]/w:tc[4]/w:p[1]", n08Updated.TargetLocator!.StructuralPath);

        // N09: Percentage trailing zero 13.0%, parenthesized negative (1,500), thousands scale 56,000
        NumericAnalysisResult n09 = useCase.AnalyzeCase(new AnalyzeNumericCaseRequest(
            "n09",
            Path.Combine(nDir, "n09", "old_zh.docx"),
            Path.Combine(nDir, "n09", "new_zh.docx"),
            Path.Combine(nDir, "n09", "old_en.docx"),
            policy));
        Assert.Contains(n09.Decisions, d => d.Rendered == "13.0%" && d.Action == DecisionAction.Exact);
        Assert.Contains(n09.Decisions, d => d.Rendered == "(1,500)" && d.Action == DecisionAction.Exact);
        Assert.Contains(n09.Decisions, d => d.Rendered == "56,000" && d.Action == DecisionAction.Exact);
        Assert.Contains(n09.SourceOccurrences, o => o.CanonicalDecimalString == "-1500000" && o.Sign == NumericSign.Negative);
        Assert.Contains(n09.SourceOccurrences, o => o.CanonicalDecimalString == "56000000");

        // N10: Explicit ROC date -> 2026-03-15; ambiguous 115.01.01 -> REVIEW; period 2025-2026 -> Exact
        NumericAnalysisResult n10 = useCase.AnalyzeCase(new AnalyzeNumericCaseRequest(
            "n10",
            Path.Combine(nDir, "n10", "old_zh.docx"),
            Path.Combine(nDir, "n10", "new_zh.docx"),
            Path.Combine(nDir, "n10", "old_en.docx"),
            policy));
        Assert.Contains(n10.Decisions, d => d.Rendered == "2026-03-15" && d.Action == DecisionAction.Exact);
        Assert.Contains(n10.Decisions, d => d.Rendered == "115.01.01" && d.Action == DecisionAction.Review);
        Assert.Contains(n10.Decisions, d => d.Rendered == "2025-2026" && d.Action == DecisionAction.Exact);

        // N11: 0, blank, em-dash, N/A never conflated
        NumericAnalysisResult n11 = useCase.AnalyzeCase(new AnalyzeNumericCaseRequest(
            "n11",
            Path.Combine(nDir, "n11", "old_zh.docx"),
            Path.Combine(nDir, "n11", "new_zh.docx"),
            Path.Combine(nDir, "n11", "old_en.docx"),
            policy));
        Assert.Contains(n11.Decisions, d => d.Rendered == "0" && d.Action == DecisionAction.Exact);
        Assert.Contains(n11.Decisions, d => d.Rendered == "" && d.Action == DecisionAction.Unchanged);
        Assert.Contains(n11.Decisions, d => d.Rendered == "—" && d.Action == DecisionAction.Exact);
        Assert.Contains(n11.Decisions, d => d.Rendered == "N/A" && d.Action == DecisionAction.Exact);

        // Verify all input DOCX fixtures stayed byte-identical.
        foreach (var kv in fixtureHashes.Where(k => k.Key.EndsWith(".docx", StringComparison.OrdinalIgnoreCase)))
        {
            Assert.Equal(kv.Value, _hasher.ComputeSha256(Path.Combine(nDir, kv.Key)));
        }
    }

    [Fact]
    public void N12_And_IndependentQa_BlockColumnMismatch_UnapprovedPolicy_HashDrift_And_MissingValues()
    {
        string nDir = Path.Combine(_rootDir, "n01-n12");
        SyntheticFixtureGenerator.GenerateN01ToN12Fixtures(nDir);
        var tmSink = new InMemoryFakeTmSink();
        var useCase = BuildUseCase(tmSink);
        NumericPolicy approvedPolicy = DefaultApprovedPolicy();

        // 1. N12 misplaced / missing target column ("2027" in new_zh vs "2026" in old_en) -> Blocked
        NumericAnalysisResult n12 = useCase.AnalyzeCase(new AnalyzeNumericCaseRequest(
            "n12",
            Path.Combine(nDir, "n12", "old_zh.docx"),
            Path.Combine(nDir, "n12", "new_zh.docx"),
            Path.Combine(nDir, "n12", "old_en.docx"),
            approvedPolicy));
        Assert.Contains(n12.Decisions, d => d.Action == DecisionAction.Blocked && d.BlockReason == BlockReason.ColumnMismatchBlocked);

        // 2. Unapproved ROC policy rule -> Blocked, must not silently produce 2026
        NumericPolicy unapprovedPolicy = approvedPolicy with { ApproveRocToGregorianPositiveYear = false, ApprovedBy = null };
        NumericAnalysisResult n01Unapproved = useCase.AnalyzeCase(new AnalyzeNumericCaseRequest(
            "n01",
            Path.Combine(nDir, "n01", "old_zh.docx"),
            Path.Combine(nDir, "n01", "new_zh.docx"),
            Path.Combine(nDir, "n01", "old_en.docx"),
            unapprovedPolicy));
        Assert.Contains(n01Unapproved.Decisions, d => d.Action == DecisionAction.Blocked && d.BlockReason == BlockReason.UnapprovedPolicyRule);
        Assert.DoesNotContain(n01Unapproved.Decisions, d => d.Rendered == "2026" && d.Action == DecisionAction.Exact);

        // 3. Expected hash drift -> QA Verify blocks
        NumericAnalysisResult n07 = useCase.AnalyzeCase(new AnalyzeNumericCaseRequest(
            "n07",
            Path.Combine(nDir, "n07", "old_zh.docx"),
            Path.Combine(nDir, "n07", "new_zh.docx"),
            Path.Combine(nDir, "n07", "old_en.docx"),
            approvedPolicy));
        var staleDecision = n07.Decisions[0] with { ExpectedHash = new string('0', 64) };
        NumericQaReport staleQa = useCase.VerifyAgainstTargetDocx(
            n07 with { Decisions = [staleDecision] },
            Path.Combine(nDir, "n07", "old_en.docx"),
            expectedManifestPath: null);
        Assert.False(staleQa.Succeeded);
        Assert.Contains(staleQa.Items, i => i.Status == QaStatus.Blocked);

        // 4. Independent QA rejects missing expected event
        NumericQaReport missingEventQa = useCase.VerifyAgainstExpectedManifest(
            [n01Unapproved],
            Path.Combine(nDir, "expected-numeric.json"));
        Assert.False(missingEventQa.Succeeded);
        Assert.True(missingEventQa.FailedCount + missingEventQa.BlockedCount > 0);
    }

    [Fact]
    public void N01ToN12_FullExpectedManifest_PassesIndependentQa_WithZeroMissingOrMisclassifiedEvents()
    {
        string nDir = Path.Combine(_rootDir, "n01-n12");
        SyntheticFixtureGenerator.GenerateN01ToN12Fixtures(nDir);
        var tmSink = new InMemoryFakeTmSink();
        var useCase = BuildUseCase(tmSink);
        NumericPolicy policy = DefaultApprovedPolicy();

        var results = new List<NumericAnalysisResult>();
        for (int i = 1; i <= 12; i++)
        {
            string caseId = $"n{i:D2}";
            results.Add(useCase.AnalyzeCase(new AnalyzeNumericCaseRequest(
                caseId,
                Path.Combine(nDir, caseId, "old_zh.docx"),
                Path.Combine(nDir, caseId, "new_zh.docx"),
                Path.Combine(nDir, caseId, "old_en.docx"),
                policy,
                ApproveFullParagraphForTm: caseId == "n06")));
        }

        NumericQaReport qa = useCase.VerifyAgainstExpectedManifest(
            results,
            Path.Combine(nDir, "expected-numeric.json"));

        Assert.True(qa.Succeeded, string.Join("; ", qa.Errors));
        Assert.Equal(25, qa.TotalExpectedEvents);
        Assert.Equal(25, qa.DisposedEvents);
        Assert.Equal(0, qa.FailedCount);
        Assert.Single(tmSink.Entries);
        Assert.Equal("n06", tmSink.Entries[0].CaseId);
    }
}
