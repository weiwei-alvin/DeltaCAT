using System.Collections.ObjectModel;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using DeltaCAT.Application;
using DeltaCAT.Desktop.Services;
using DeltaCAT.Domain;

namespace DeltaCAT.Desktop.ViewModels;

public sealed class TermItemViewModel : ViewModelBase
{
    private TermEntry _entry;

    public TermItemViewModel(TermEntry entry)
    {
        _entry = entry;
    }

    public TermEntry Entry
    {
        get => _entry;
        set
        {
            if (SetProperty(ref _entry, value))
            {
                OnPropertyChanged(nameof(SourceTerm));
                OnPropertyChanged(nameof(PreferredTargetTerm));
                OnPropertyChanged(nameof(EvidenceLocation));
                OnPropertyChanged(nameof(SourceContext));
                OnPropertyChanged(nameof(Status));
                OnPropertyChanged(nameof(Provenance));
                OnPropertyChanged(nameof(ReferenceSource));
                OnPropertyChanged(nameof(ReferenceVersion));
                OnPropertyChanged(nameof(ReferenceDate));
                OnPropertyChanged(nameof(IsOfficialTranslation));
                OnPropertyChanged(nameof(CandidatesSummary));
                OnPropertyChanged(nameof(StatusBadgeText));
            }
        }
    }

    public string SourceTerm => _entry.SourceTerm;
    public string PreferredTargetTerm => _entry.PreferredTargetTerm;
    public string EvidenceLocation => _entry.EvidenceLocation;
    public string SourceContext => _entry.SourceContext;
    public TermStatus Status => _entry.Status;
    public TermProvenance Provenance => _entry.Provenance;
    public string? ReferenceSource => _entry.ReferenceSource;
    public string? ReferenceVersion => _entry.ReferenceVersion;
    public string? ReferenceDate => _entry.ReferenceDate;
    public bool IsOfficialTranslation => _entry.IsOfficialTranslation;
    public string CandidatesSummary => string.Join("  |  ", _entry.CandidateTranslations);
    public string ReferenceDisplay => string.IsNullOrWhiteSpace(ReferenceSource)
        ? "Internal / Old Report"
        : $"{ReferenceVersion ?? "Unverified"} ({ReferenceDate ?? "No Date"}) — Official: {(IsOfficialTranslation ? "Yes" : "No")}";
    public string StatusBadgeText => Status switch
    {
        TermStatus.ExistingConfirmed => "Old Priority",
        TermStatus.ConflictNeedsTranslator => "Conflict (Review)",
        TermStatus.PendingReview => "Pending",
        TermStatus.Confirmed => "Confirmed",
        _ => "Rejected"
    };
}

public sealed class TermsAndAiViewModel : ViewModelBase
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly DesktopServices _services;
    private readonly Guid _projectId = Guid.NewGuid();

    private OfflinePolicy _policy = OfflinePolicy.DefaultOffline();
    private ProjectAiConsent? _consent;
    private TermItemViewModel? _selectedTerm;
    private string _consentGrantor = "chief-translator";
    private string _allowedSnippetScope = "SelectedTermSnippetOnly";
    private string _editedTranslationText = string.Empty;
    private AiSuggestionDraft? _currentSuggestion;
    private string _aiSuggestionEditorText = string.Empty;
    private string _aiFeedback = "Offline local-first default: AI suggestions disabled until explicit per-project consent is granted.";
    private string _termsFeedback = "Existing confirmed old-report terms take strict priority; regulatory conflicts require translator decision.";

    public TermsAndAiViewModel(DesktopServices services)
    {
        _services = services;
        AllTerms = [];
        AiAuditTrail = [];

        KeepOldTermCommand = new RelayCommand(_ => ExecuteKeepOld(), _ => SelectedTerm is not null);
        ConfirmTermCommand = new RelayCommand(_ => ExecuteConfirm(), _ => SelectedTerm is not null);
        FlagConflictCommand = new RelayCommand(_ => ExecuteFlagConflict(), _ => SelectedTerm is not null);

        GrantAiConsentCommand = new RelayCommand(_ => ExecuteGrantConsent());
        RevokeAiConsentCommand = new RelayCommand(_ => ExecuteRevokeConsent(), _ => IsAiConsented);
        RequestAiSuggestionCommand = new RelayCommand(_ => ExecuteRequestAiSuggestion(), _ => SelectedTerm is not null);
        AcceptAiSuggestionCommand = new RelayCommand(_ => ExecuteAcceptSuggestion(), _ => CurrentSuggestion is not null);
        EditAiSuggestionCommand = new RelayCommand(_ => ExecuteEditSuggestion(), _ => CurrentSuggestion is not null);
        RejectAiSuggestionCommand = new RelayCommand(_ => ExecuteRejectSuggestion(), _ => CurrentSuggestion is not null);
    }

    public ObservableCollection<TermItemViewModel> AllTerms { get; }
    public ObservableCollection<string> AiAuditTrail { get; }

    public RelayCommand KeepOldTermCommand { get; }
    public RelayCommand ConfirmTermCommand { get; }
    public RelayCommand FlagConflictCommand { get; }
    public RelayCommand GrantAiConsentCommand { get; }
    public RelayCommand RevokeAiConsentCommand { get; }
    public RelayCommand RequestAiSuggestionCommand { get; }
    public RelayCommand AcceptAiSuggestionCommand { get; }
    public RelayCommand EditAiSuggestionCommand { get; }
    public RelayCommand RejectAiSuggestionCommand { get; }

    public TermItemViewModel? SelectedTerm
    {
        get => _selectedTerm;
        set
        {
            if (SetProperty(ref _selectedTerm, value))
            {
                EditedTranslationText = value?.PreferredTargetTerm ?? string.Empty;
                KeepOldTermCommand.RaiseCanExecuteChanged();
                ConfirmTermCommand.RaiseCanExecuteChanged();
                FlagConflictCommand.RaiseCanExecuteChanged();
                RequestAiSuggestionCommand.RaiseCanExecuteChanged();
                OnPropertyChanged(nameof(SnippetPreviewText));
            }
        }
    }

    public string ConsentGrantor { get => _consentGrantor; set => SetProperty(ref _consentGrantor, value); }
    public string AllowedSnippetScope { get => _allowedSnippetScope; set => SetProperty(ref _allowedSnippetScope, value); }
    public string EditedTranslationText { get => _editedTranslationText; set => SetProperty(ref _editedTranslationText, value); }

    public AiSuggestionDraft? CurrentSuggestion
    {
        get => _currentSuggestion;
        private set
        {
            if (SetProperty(ref _currentSuggestion, value))
            {
                AcceptAiSuggestionCommand.RaiseCanExecuteChanged();
                EditAiSuggestionCommand.RaiseCanExecuteChanged();
                RejectAiSuggestionCommand.RaiseCanExecuteChanged();
                OnPropertyChanged(nameof(LatestSuggestionAcceptedOrAvailable));
            }
        }
    }

    public string AiSuggestionEditorText { get => _aiSuggestionEditorText; set => SetProperty(ref _aiSuggestionEditorText, value); }
    public string AiFeedback { get => _aiFeedback; private set => SetProperty(ref _aiFeedback, value); }
    public string TermsFeedback { get => _termsFeedback; private set => SetProperty(ref _termsFeedback, value); }

    public bool IsAiConsented => _consent is { IsActive: true } && _policy.CanPerformOutboundCall();
    public string AiStatusBadge => IsAiConsented ? "CONSENTED • SUGGESTION ONLY" : "OFFLINE • AI OFF";
    public bool LatestSuggestionAcceptedOrAvailable =>
        CurrentSuggestion is not null &&
        CurrentSuggestion.Decision != AiSuggestionDecision.Blocked;

    public string SnippetPreviewText => SelectedTerm is null
        ? "Select a term to inspect minimal approved snippet."
        : $"{SelectedTerm.SourceTerm} | {SelectedTerm.SourceContext}";

    public void LoadDemoTerms()
    {
        AllTerms.Clear();
        AiAuditTrail.Clear();
        _policy = OfflinePolicy.DefaultOffline();
        _consent = null;
        CurrentSuggestion = null;
        AiSuggestionEditorText = string.Empty;
        NotifyAiStateChanged();

        var useCase = _services.TermsUseCase;
        AllTerms.Add(new TermItemViewModel(useCase.EvaluateTermCandidate(
            _projectId,
            "營業收入",
            "Operating Revenue",
            "Operating Revenue",
            "/w:document/w:body/w:p[5]",
            "2024 operating revenue was NT$5.0 billion.",
            TermProvenance.OldReport)));

        AllTerms.Add(new TermItemViewModel(useCase.EvaluateTermCandidate(
            _projectId,
            "公司治理評鑑",
            "Corporate Governance Assessment",
            "Corporate Governance Evaluation",
            "/w:document/w:body/w:p[12]",
            "依金管會公司治理評鑑指標揭露治理成效。",
            TermProvenance.RegulatoryRef,
            "https://law.moj.gov.tw/LawClass/LawAll.aspx?pcode=G0400022",
            "2025-12-01 Amendment",
            "2025-12-01",
            isOfficialTranslation: false)));

        AllTerms.Add(new TermItemViewModel(useCase.EvaluateTermCandidate(
            _projectId,
            "永續發展目標",
            "Sustainability Goals",
            existingOldReportTranslation: null,
            "/w:document/w:body/w:p[10]",
            "永續發展目標整合為減碳與節水雙軌推動。",
            TermProvenance.ClientGlossary)));

        AllTerms.Add(new TermItemViewModel(useCase.EvaluateTermCandidate(
            _projectId,
            "供應鏈韌性",
            "Supply Chain Resilience",
            existingOldReportTranslation: null,
            "/w:document/w:body/w:p[12]",
            "新增風險揭露段落：說明供應鏈韌性。",
            TermProvenance.ClientGlossary)));

        // Formula-injection safety test term in pending queue
        AllTerms.Add(new TermItemViewModel(useCase.EvaluateTermCandidate(
            _projectId,
            "+調整後EBITDA",
            "=Adjusted EBITDA",
            existingOldReportTranslation: null,
            "/w:document/w:body/w:tbl[1]/w:tr[2]/w:tc[1]",
            "-Summary table formula neutralization verification",
            TermProvenance.ClientGlossary)));

        SelectedTerm = AllTerms.FirstOrDefault(t => t.Status == TermStatus.ConflictNeedsTranslator) ?? AllTerms.FirstOrDefault();
    }

    private void ExecuteKeepOld()
    {
        if (SelectedTerm is null) return;
        SelectedTerm.Entry = _services.TermsUseCase.KeepOldTranslation(SelectedTerm.Entry);
        EditedTranslationText = SelectedTerm.PreferredTargetTerm;
        TermsFeedback = $"Kept old-report priority translation '{SelectedTerm.PreferredTargetTerm}' for '{SelectedTerm.SourceTerm}'.";
    }

    private void ExecuteConfirm()
    {
        if (SelectedTerm is null) return;
        string chosen = string.IsNullOrWhiteSpace(EditedTranslationText)
            ? SelectedTerm.PreferredTargetTerm
            : EditedTranslationText.Trim();
        SelectedTerm.Entry = _services.TermsUseCase.ConfirmTerm(SelectedTerm.Entry, chosen, SelectedTerm.IsOfficialTranslation);
        TermsFeedback = $"Confirmed '{SelectedTerm.SourceTerm}' -> '{SelectedTerm.PreferredTargetTerm}'.";
    }

    private void ExecuteFlagConflict()
    {
        if (SelectedTerm is null) return;
        SelectedTerm.Entry = _services.TermsUseCase.FlagConflict(SelectedTerm.Entry, "Flagged for regulatory/client review.");
        TermsFeedback = $"Flagged conflict on '{SelectedTerm.SourceTerm}' ({SelectedTerm.StatusBadgeText}).";
    }

    private void ExecuteGrantConsent()
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        _consent = _services.TermsUseCase.GrantConsent(_projectId, ConsentGrantor, now, AllowedSnippetScope);
        _policy = OfflinePolicy.WithExplicitAiConsent(ConsentGrantor, now);
        NotifyAiStateChanged();
        AiFeedback = $"Explicit consent active for '{ConsentGrantor}' ({AllowedSnippetScope}); suggestion-only, zero DOCX write access.";
        AiAuditTrail.Insert(0, $"[{now:HH:mm:ss}] CONSENT GRANTED by {ConsentGrantor} ({AllowedSnippetScope})");
    }

    private void ExecuteRevokeConsent()
    {
        if (_consent is null) return;
        _consent = _services.TermsUseCase.RevokeConsent(_consent);
        _policy = OfflinePolicy.DefaultOffline();
        NotifyAiStateChanged();
        AiFeedback = "Consent revoked. Returned to OFFLINE / AI OFF mode.";
        AiAuditTrail.Insert(0, $"[{DateTimeOffset.Now:HH:mm:ss}] CONSENT REVOKED");
    }

    private void ExecuteRequestAiSuggestion()
    {
        if (SelectedTerm is null) return;
        AiSuggestionOutcome outcome = _services.TermsUseCase.RequestSuggestion(
            _policy,
            _consent,
            _projectId,
            SelectedTerm.SourceTerm,
            SelectedTerm.SourceContext);

        CurrentSuggestion = outcome.Draft;
        AiSuggestionEditorText = outcome.Draft.SuggestedText;
        AiFeedback = outcome.Message;
        AiAuditTrail.Insert(0, $"[{outcome.Draft.CreatedAtUtc:HH:mm:ss}] {(outcome.Succeeded ? "SUGGESTION" : outcome.BlockReason.ToString())} term='{SelectedTerm.SourceTerm}' writeDoc={outcome.Draft.WrittenToDocument}");
    }

    private void ExecuteAcceptSuggestion()
    {
        if (CurrentSuggestion is null || SelectedTerm is null) return;
        CurrentSuggestion = _services.TermsUseCase.AcceptSuggestion(CurrentSuggestion);
        EditedTranslationText = CurrentSuggestion.SuggestedText;
        AiFeedback = "Suggestion accepted into draft term candidate (still NOT written to DOCX).";
        AiAuditTrail.Insert(0, $"[{DateTimeOffset.Now:HH:mm:ss}] ACCEPTED suggestion writeDoc={CurrentSuggestion.WrittenToDocument}");
    }

    private void ExecuteEditSuggestion()
    {
        if (CurrentSuggestion is null) return;
        CurrentSuggestion = _services.TermsUseCase.EditSuggestion(CurrentSuggestion, AiSuggestionEditorText);
        EditedTranslationText = AiSuggestionEditorText;
        AiFeedback = "Suggestion edited by translator (still NOT written to DOCX).";
        AiAuditTrail.Insert(0, $"[{DateTimeOffset.Now:HH:mm:ss}] EDITED suggestion writeDoc={CurrentSuggestion.WrittenToDocument}");
    }

    private void ExecuteRejectSuggestion()
    {
        if (CurrentSuggestion is null) return;
        CurrentSuggestion = _services.TermsUseCase.RejectSuggestion(CurrentSuggestion);
        AiFeedback = "Suggestion rejected.";
        AiAuditTrail.Insert(0, $"[{DateTimeOffset.Now:HH:mm:ss}] REJECTED suggestion");
    }

    private void NotifyAiStateChanged()
    {
        OnPropertyChanged(nameof(IsAiConsented));
        OnPropertyChanged(nameof(AiStatusBadge));
        RevokeAiConsentCommand.RaiseCanExecuteChanged();
    }

    public void ExportPendingTermsCsv(string outputPath)
    {
        PendingTermsCsvExporter.ExportToFile(outputPath, AllTerms.Select(t => t.Entry));
        TermsFeedback = $"Exported UTF-8 BOM CSV to {outputPath}";
    }

    public void ExportStateJson(string termsOutPath, string? aiAuditOutPath = null)
    {
        string fullTerms = Path.GetFullPath(termsOutPath);
        Directory.CreateDirectory(Path.GetDirectoryName(fullTerms)!);
        File.WriteAllText(fullTerms, JsonSerializer.Serialize(new
        {
            aiStatusBadge = AiStatusBadge,
            isAiConsented = IsAiConsented,
            canAiWriteDocuments = _policy.CanAiWriteDocuments,
            terms = AllTerms.Select(t => t.Entry).ToArray()
        }, JsonOpts));

        if (!string.IsNullOrWhiteSpace(aiAuditOutPath))
        {
            string fullAudit = Path.GetFullPath(aiAuditOutPath);
            Directory.CreateDirectory(Path.GetDirectoryName(fullAudit)!);
            File.WriteAllText(fullAudit, JsonSerializer.Serialize(new
            {
                offlineDefaultVerified = !OfflinePolicy.DefaultOffline().CanPerformOutboundCall(),
                canAiWriteDocuments = false,
                consent = _consent,
                transportSendCount = _services.MockTransport.SendCount,
                guardAttempts = _services.OfflineGuard.Attempts,
                currentSuggestion = CurrentSuggestion,
                auditTrail = AiAuditTrail.ToArray()
            }, JsonOpts));
        }
    }
}
