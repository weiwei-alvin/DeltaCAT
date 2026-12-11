using System.Text;
using DeltaCAT.Application;
using DeltaCAT.Domain;
using DeltaCAT.Infrastructure;

namespace DeltaCAT.Tests;

public sealed class TermsAndAiUseCaseTests : IDisposable
{
    private readonly string _rootDir;

    public TermsAndAiUseCaseTests()
    {
        _rootDir = Path.Combine(Path.GetTempPath(), $"deltacat-t13-tdd-{Guid.NewGuid():N}");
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
    public void OldTranslationPriority_AndRegulatoryConflict_PreserveMetadataAndFlagConflict()
    {
        Guid projectId = Guid.NewGuid();
        var useCase = new TermsAndAiUseCase(new OfflineNetworkGuard(new OfflineMockOutboundTransport()));

        // Existing confirmed old-report term takes strict priority.
        TermEntry oldPriority = useCase.EvaluateTermCandidate(
            projectId,
            sourceTerm: "營業收入",
            proposedTranslation: "Operating Revenue",
            existingOldReportTranslation: "Operating Revenue",
            evidenceLocation: "/w:document/w:body/w:p[5]",
            sourceContext: "2024 operating revenue was NT$5.0 billion",
            provenance: TermProvenance.OldReport);

        Assert.Equal(TermStatus.ExistingConfirmed, oldPriority.Status);
        Assert.Equal("Operating Revenue", oldPriority.PreferredTargetTerm);

        // Regulatory reference G0400022 with conflicting candidate must flag ConflictNeedsTranslator,
        // include version & date, and never claim IsOfficialTranslation=true when self-generated/unverified.
        TermEntry conflictTerm = useCase.EvaluateTermCandidate(
            projectId,
            sourceTerm: "公司治理評鑑",
            proposedTranslation: "Corporate Governance Assessment",
            existingOldReportTranslation: "Corporate Governance Evaluation",
            evidenceLocation: "/w:document/w:body/w:p[12]",
            sourceContext: "依金管會公司治理評鑑指標辦理",
            provenance: TermProvenance.RegulatoryRef,
            referenceSource: "https://law.moj.gov.tw/LawClass/LawAll.aspx?pcode=G0400022",
            referenceVersion: "2025-12-01 Amendment",
            referenceDate: "2025-12-01",
            isOfficialTranslation: false);

        Assert.Equal(TermStatus.ConflictNeedsTranslator, conflictTerm.Status);
        Assert.False(conflictTerm.IsOfficialTranslation);
        Assert.Equal("2025-12-01 Amendment", conflictTerm.ReferenceVersion);
        Assert.Equal("2025-12-01", conflictTerm.ReferenceDate);
        Assert.Contains("Corporate Governance Evaluation", conflictTerm.CandidateTranslations);
        Assert.Contains("Corporate Governance Assessment", conflictTerm.CandidateTranslations);

        // Translator explicitly keeps old translation.
        TermEntry resolved = useCase.KeepOldTranslation(conflictTerm);
        Assert.Equal(TermStatus.Confirmed, resolved.Status);
        Assert.Equal("Corporate Governance Evaluation", resolved.PreferredTargetTerm);
    }

    [Fact]
    public void PendingTermsCsvExport_WritesUtf8Bom_AndNeutralizesFormulaInjection()
    {
        Guid projectId = Guid.NewGuid();
        var terms = new List<TermEntry>
        {
            new(
                Guid.NewGuid(),
                projectId,
                "=CMD|'/C calc'!A0",
                "+SUM(1,2)",
                ["-evil", "@hyperlink"],
                "/w:document/w:body/w:p[2]",
                "\tleading tab context",
                TermStatus.PendingReview,
                TermProvenance.RegulatoryRef,
                "https://law.moj.gov.tw/LawClass/LawAll.aspx?pcode=G0400022",
                "v2025.12",
                "2025-12-01",
                false,
                DateTimeOffset.UtcNow),
            new(
                Guid.NewGuid(),
                projectId,
                "營業收入",
                "Operating Revenue",
                ["Operating Revenue"],
                "/w:document/w:body/w:p[5]",
                "2024 operating revenue",
                TermStatus.ExistingConfirmed,
                TermProvenance.OldReport,
                null,
                null,
                null,
                false,
                DateTimeOffset.UtcNow)
        };

        string csvPath = Path.Combine(_rootDir, "Pending-Terms.csv");
        PendingTermsCsvExporter.ExportToFile(csvPath, terms);

        byte[] rawBytes = File.ReadAllBytes(csvPath);
        Assert.True(rawBytes.Length > 3);
        // UTF-8 BOM: EF BB BF
        Assert.Equal(0xEF, rawBytes[0]);
        Assert.Equal(0xBB, rawBytes[1]);
        Assert.Equal(0xBF, rawBytes[2]);

        string content = Encoding.UTF8.GetString(rawBytes, 3, rawBytes.Length - 3);
        Assert.StartsWith("中文,建議英文,舊譯證據位置,上下文,狀態,法規參考版本,法規日期,是否官方譯文", content, StringComparison.Ordinal);
        // Leading '=', '+', '\t' must be escaped with leading '\''
        Assert.Contains("'=CMD|'/C calc'!A0", content, StringComparison.Ordinal);
        Assert.Contains("'+SUM(1,2)", content, StringComparison.Ordinal);
        Assert.Contains("'\tleading tab context", content, StringComparison.Ordinal);
    }

    [Fact]
    public void OfflineDefault_BlocksAiSuggestions_AndExplicitConsentEnablesSuggestionOnlyWithRevoke()
    {
        Guid projectId = Guid.NewGuid();
        var transport = new OfflineMockOutboundTransport();
        var guard = new OfflineNetworkGuard(transport);
        var useCase = new TermsAndAiUseCase(guard);

        // 1. Default offline policy -> zero outbound calls, BLOCKED
        OfflinePolicy defaultPolicy = OfflinePolicy.DefaultOffline();
        Assert.False(defaultPolicy.AiEnabled);
        Assert.False(defaultPolicy.AllowOutboundNetwork);
        Assert.False(defaultPolicy.CanAiWriteDocuments);

        AiSuggestionOutcome blocked = useCase.RequestSuggestion(
            defaultPolicy,
            consent: null,
            projectId: projectId,
            sourceTerm: "永續發展目標",
            approvedSnippet: "永續發展目標整合為減碳與節水雙軌推動。");

        Assert.False(blocked.Succeeded);
        Assert.Equal(BlockReason.OfflinePolicyBlocked, blocked.BlockReason);
        Assert.Equal(0, transport.SendCount);
        Assert.False(blocked.Draft.WrittenToDocument);

        // 2. Grant per-project consent -> suggestion-only works, still zero DOCX write
        DateTimeOffset now = DateTimeOffset.UtcNow;
        ProjectAiConsent consent = useCase.GrantConsent(projectId, "chief-translator", now, "SelectedSnippetOnly");
        OfflinePolicy consentedPolicy = OfflinePolicy.WithExplicitAiConsent("chief-translator", now);
        Assert.False(consentedPolicy.CanAiWriteDocuments);

        AiSuggestionOutcome ok = useCase.RequestSuggestion(
            consentedPolicy,
            consent,
            projectId,
            "永續發展目標",
            "永續發展目標整合為減碳與節水雙軌推動。");

        Assert.True(ok.Succeeded);
        Assert.Equal(1, transport.SendCount);
        Assert.Equal(AiSuggestionDecision.Pending, ok.Draft.Decision);
        Assert.False(ok.Draft.WrittenToDocument);

        AiSuggestionDraft edited = useCase.EditSuggestion(ok.Draft, "Sustainability Goals (dual-track carbon & water)");
        Assert.Equal(AiSuggestionDecision.Edited, edited.Decision);
        Assert.False(edited.WrittenToDocument);

        AiSuggestionDraft rejected = useCase.RejectSuggestion(ok.Draft);
        Assert.Equal(AiSuggestionDecision.Rejected, rejected.Decision);
        Assert.False(rejected.WrittenToDocument);

        // 3. Revoke consent -> subsequent calls blocked again
        ProjectAiConsent revoked = useCase.RevokeConsent(consent);
        AiSuggestionOutcome blockedAfterRevoke = useCase.RequestSuggestion(
            consentedPolicy,
            revoked,
            projectId,
            "供應鏈韌性",
            "說明供應鏈韌性。");

        Assert.False(blockedAfterRevoke.Succeeded);
        Assert.Equal(BlockReason.OfflinePolicyBlocked, blockedAfterRevoke.BlockReason);
        Assert.Equal(1, transport.SendCount);
    }

    [Fact]
    public void SqliteTermRepository_PersistsTermsAndConsentsWithForeignKeys()
    {
        string s10Dir = Path.Combine(_rootDir, "s10");
        var fixtureHashes = DeltaCAT.FixtureGenerator.SyntheticFixtureGenerator.GenerateS10Fixtures(s10Dir);
        string wsDir = Path.Combine(_rootDir, "ws-terms");

        var hasher = new Sha256FileHasher();
        var safety = new DocxSafetyInspector();
        var repo = new LocalProjectRepository();
        var creator = new CreateProjectAndRegisterSourcesUseCase(hasher, safety, repo);

        ProjectCreationResult created = creator.Execute(new CreateProjectRequest(
            wsDir,
            "Terms-SQLite-Project",
            [new DocumentInput("old_en", Path.Combine(s10Dir, "old_en.docx"))]));

        Assert.True(created.Succeeded);
        Guid projectId = created.Manifest!.ProjectId;

        var term = new TermEntry(
            Guid.NewGuid(),
            projectId,
            "毛利率",
            "Gross Margin",
            ["Gross Margin"],
            "/w:document/w:body/w:p[3]",
            "Gross margin: 13.0%",
            TermStatus.Confirmed,
            TermProvenance.OldReport,
            null,
            null,
            null,
            false,
            DateTimeOffset.UtcNow);

        repo.SaveTerms(projectId, [term]);
        var loaded = repo.GetTerms(projectId);
        TermEntry roundTripped = Assert.Single(loaded);
        Assert.Equal("毛利率", roundTripped.SourceTerm);
        Assert.Equal("Gross Margin", roundTripped.PreferredTargetTerm);
        Assert.Equal(TermStatus.Confirmed, roundTripped.Status);

        var consent = new ProjectAiConsent(projectId, "translator-lead", DateTimeOffset.UtcNow, "ApprovedSnippetOnly", true);
        repo.SaveAiConsent(consent);
        ProjectAiConsent? loadedConsent = repo.GetAiConsent(projectId);
        Assert.NotNull(loadedConsent);
        Assert.True(loadedConsent!.IsActive);
        Assert.Equal("translator-lead", loadedConsent.ConsentedBy);

        Assert.Equal(fixtureHashes["old_en.docx"], hasher.ComputeSha256(Path.Combine(s10Dir, "old_en.docx")));
    }
}
