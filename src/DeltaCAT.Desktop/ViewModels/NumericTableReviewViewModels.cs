using System.Collections.ObjectModel;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using DeltaCAT.Application;
using DeltaCAT.Desktop.Services;
using DeltaCAT.Domain;
using DeltaCAT.Infrastructure;

namespace DeltaCAT.Desktop.ViewModels;

public sealed class NumericTableReviewItemViewModel : ViewModelBase
{
    private NumericTableReviewItem _item;

    public NumericTableReviewItemViewModel(NumericTableReviewItem item)
    {
        _item = item;
    }

    public NumericTableReviewItem Item
    {
        get => _item;
        set
        {
            if (SetProperty(ref _item, value))
            {
                OnPropertyChanged(nameof(Disposition));
                OnPropertyChanged(nameof(DispositionBadge));
                OnPropertyChanged(nameof(PatchStatus));
                OnPropertyChanged(nameof(ApprovedTargetText));
                OnPropertyChanged(nameof(RevisionNo));
                OnPropertyChanged(nameof(ValueTransitionSummary));
                OnPropertyChanged(nameof(TmRouteDisplay));
            }
        }
    }

    public Guid Id => _item.Id;
    public string CaseId => _item.CaseId;
    public NumericReviewItemKind Kind => _item.Kind;
    public string KindBadge => _item.Kind switch
    {
        NumericReviewItemKind.TablePureNumeric => "Table Numeric",
        NumericReviewItemKind.TableNaturalLanguage => "Table NL Text",
        _ => "Prose Numeric"
    };

    public NumericReviewDisposition Disposition => _item.Disposition;
    public string DispositionBadge => _item.Disposition.ToString();
    public PatchLifecycleStatus PatchStatus => _item.PatchStatus;
    public int RevisionNo => _item.RevisionNo;
    public bool RequiresManualConfirmation => _item.RequiresManualConfirmation;
    public bool IsBlocked => _item.IsBlocked;
    public BlockReason BlockReason => _item.BlockReason;
    public string BlockReasonText => _item.BlockReason == BlockReason.None ? "None" : _item.BlockReason.ToString();
    public string Reason => _item.Reason;
    public string StructuralPath => _item.TargetLocator?.StructuralPath ?? _item.TableStructure?.CellStructuralPath ?? "(unresolved)";

    public string TablePositionSummary => _item.TableStructure is not null
        ? $"tbl[{_item.TableStructure.TableIndex + 1}] R{_item.TableStructure.LogicalRowIndex + 1} C{_item.TableStructure.LogicalColumnIndex + 1}"
        : StructuralPath;

    public string RowLabelDisplay => _item.TableStructure?.RowLabel is { Length: > 0 } rl
        ? rl
        : (_item.TableStructure is not null ? "(no row label)" : "(prose block)");

    public string ColumnHeadersDisplay => _item.TableStructure is not null && _item.TableStructure.ColumnHeaders.Count > 0
        ? string.Join(" > ", _item.TableStructure.ColumnHeaders)
        : (_item.TableStructure is not null ? "(no column header)" : "(non-table)");

    public string MergeSpanDisplay => _item.TableStructure?.MergeSpanSummary ?? "n/a (prose)";

    public string SemanticSummary =>
        $"Loc={_item.LocationType} | Sem={_item.SemanticType} | Cal={_item.Calendar} | Scale={(_item.Scale?.ToString("0") ?? "1")} | Prec={(_item.Precision?.ToString() ?? "n/a")} | Unit={_item.Unit ?? _item.Currency ?? "none"}";

    public string SourceZhText => _item.SourceZhText;
    public string SourceRawValue => _item.SourceRawValue;
    public string OldEnBlockText => _item.OldEnBlockText;
    public string OldEnRawValue => _item.OldEnRawValue;
    public string SuggestedTargetText => _item.SuggestedTargetText;
    public string ApprovedTargetText => _item.ApprovedTargetText;
    public string CanonicalDecimalString => _item.CanonicalDecimalString;
    public string TransformationFormula => _item.TransformationFormula ?? "none";

    public string TmRouteDisplay => _item.TmRoute switch
    {
        TmRoute.NoneNumericTableCell => "NoneNumericTableCell (Never General TM)",
        TmRoute.ApprovedFullParagraphOnly => "ApprovedFullParagraphOnly (Prose Post-QA)",
        TmRoute.DelexicalizedTemplate => "DelexicalizedTemplate (Text Flow Only)",
        _ => "None (Never TM)"
    };

    public string ValueTransitionSummary => $"\"{_item.SourceRawValue}\" → \"{_item.ApprovedTargetText}\"";
}

public sealed class NumericTableReviewViewModel : ViewModelBase
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly DesktopServices _services;
    private readonly NumericTableReviewUseCase _useCase;
    private readonly InMemoryFakeTmSink _tmSink;

    private NumericTableReviewSession? _session;
    private NumericTableReviewItemViewModel? _selectedItem;
    private NumericTableQaReport? _lastQaReport;
    private string _workspaceDir = string.Empty;
    private string _demoCasesRootDir = string.Empty;
    private string _selectedCaseId = string.Empty;
    private string _editableTargetText = string.Empty;
    private bool _isExplicitlyConfirmed;
    private string _redlinePreviewText = string.Empty;
    private string _trackedPreviewText = string.Empty;
    private string _qaSummaryText = "Post-update independent NIE QA has not run yet.";
    private string _tmIsolationSummary = "TM Entries: 0 | Table-Numeric TM Pollution: 0 (Protected)";
    private string _actionFeedback = "Inspect table headers, row labels, merge spans, and NIE evidence before confirming updates.";
    private string _lastOutputDocxPath = string.Empty;

    public NumericTableReviewViewModel(
        DesktopServices services,
        NumericTableReviewUseCase? numericTableReviewUseCase = null,
        InMemoryFakeTmSink? tmSink = null)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));
        _tmSink = tmSink ?? services.TmSink;
        _useCase = numericTableReviewUseCase ?? services.NumericTableReviewUseCase;

        ReviewItems = [];
        EvidenceItems = [];
        QaItems = [];
        AuditEvents = [];
        PersistedAuditRecords = [];
        AvailableCaseIds = [];

        ConfirmSelectedCommand = new RelayCommand(_ => ExecuteConfirmSelected(), _ => SelectedItem is not null);
        ApproveAllExactCommand = new RelayCommand(_ => ExecuteApproveAllExact(), _ => _session is not null && ReviewItems.Count > 0);
        ReopenSelectedCommand = new RelayCommand(_ => ExecuteReopenSelected(), _ => SelectedItem is not null);
        SimulateStaleCommand = new RelayCommand(_ => ExecuteSimulateStale(), _ => SelectedItem is not null);
        VerifyQaCommand = new RelayCommand(_ => ExecuteVerifyQa(), _ => _session is not null && !string.IsNullOrWhiteSpace(_lastOutputDocxPath));
    }

    public ObservableCollection<NumericTableReviewItemViewModel> ReviewItems { get; }
    public ObservableCollection<string> EvidenceItems { get; }
    public ObservableCollection<string> QaItems { get; }
    public ObservableCollection<string> AuditEvents { get; }
    public List<AuditEventRecord> PersistedAuditRecords { get; }
    public ObservableCollection<string> AvailableCaseIds { get; }

    public RelayCommand ConfirmSelectedCommand { get; }
    public RelayCommand ApproveAllExactCommand { get; }
    public RelayCommand ReopenSelectedCommand { get; }
    public RelayCommand SimulateStaleCommand { get; }
    public RelayCommand VerifyQaCommand { get; }

    public NumericTableReviewSession? CurrentSession => _session;
    public NumericTableQaReport? LastQaReport => _lastQaReport;
    public InMemoryFakeTmSink TmSink => _tmSink;

    public string SelectedCaseId
    {
        get => _selectedCaseId;
        set
        {
            if (SetProperty(ref _selectedCaseId, value) &&
                !string.IsNullOrWhiteSpace(value) &&
                !string.IsNullOrWhiteSpace(_demoCasesRootDir) &&
                Directory.Exists(Path.Combine(_demoCasesRootDir, value)))
            {
                LoadCaseFromRoot(_demoCasesRootDir, value);
            }
        }
    }

    public NumericTableReviewItemViewModel? SelectedItem
    {
        get => _selectedItem;
        set
        {
            if (SetProperty(ref _selectedItem, value))
            {
                _editableTargetText = value?.ApprovedTargetText ?? string.Empty;
                _isExplicitlyConfirmed = value is not null && !value.RequiresManualConfirmation;
                OnPropertyChanged(nameof(EditableTargetText));
                OnPropertyChanged(nameof(IsExplicitlyConfirmed));
                RefreshEvidenceAndPreviews();
                ConfirmSelectedCommand.RaiseCanExecuteChanged();
                ReopenSelectedCommand.RaiseCanExecuteChanged();
                SimulateStaleCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public string EditableTargetText
    {
        get => _editableTargetText;
        set
        {
            if (SetProperty(ref _editableTargetText, value))
            {
                UpdateLivePreviewText();
            }
        }
    }

    public bool IsExplicitlyConfirmed
    {
        get => _isExplicitlyConfirmed;
        set => SetProperty(ref _isExplicitlyConfirmed, value);
    }

    public string RedlinePreviewText { get => _redlinePreviewText; private set => SetProperty(ref _redlinePreviewText, value); }
    public string TrackedPreviewText { get => _trackedPreviewText; private set => SetProperty(ref _trackedPreviewText, value); }
    public string QaSummaryText { get => _qaSummaryText; private set => SetProperty(ref _qaSummaryText, value); }
    public string TmIsolationSummary { get => _tmIsolationSummary; private set => SetProperty(ref _tmIsolationSummary, value); }
    public string ActionFeedback { get => _actionFeedback; private set => SetProperty(ref _actionFeedback, value); }

    public static NumericPolicy DefaultApprovedPolicy() => new(
        Id: "pol-n01-n12-v1",
        ProjectId: "deltacat-p0-010",
        Version: "1.0.0",
        Scope: "numeric-table-review",
        ApproveRocToGregorianPositiveYear: true,
        RenderYiAsBillionWithCurrency: true,
        PreserveThousandsScale: true,
        PreserveTrailingDecimalZeros: true,
        PreserveLeadingZeroIdentifiers: true,
        ApprovedBy: "nie-policy-board");

    public void LoadDemoScenario(string fixtureDir, string workspaceDir, string initialCaseId = "n02")
    {
        string fullFixtureDir = Path.GetFullPath(fixtureDir);
        _workspaceDir = Path.GetFullPath(workspaceDir);
        Directory.CreateDirectory(_workspaceDir);

        AvailableCaseIds.Clear();
        if (File.Exists(Path.Combine(fullFixtureDir, "new_zh.docx")) &&
            File.Exists(Path.Combine(fullFixtureDir, "old_en.docx")))
        {
            _demoCasesRootDir = string.Empty;
            string singleId = Path.GetFileName(fullFixtureDir);
            AvailableCaseIds.Add(singleId);
            _selectedCaseId = singleId;
            OnPropertyChanged(nameof(SelectedCaseId));
            LoadCase(
                singleId,
                File.Exists(Path.Combine(fullFixtureDir, "old_zh.docx")) ? Path.Combine(fullFixtureDir, "old_zh.docx") : null,
                Path.Combine(fullFixtureDir, "new_zh.docx"),
                Path.Combine(fullFixtureDir, "old_en.docx"),
                _workspaceDir);
            return;
        }

        _demoCasesRootDir = fullFixtureDir;
        foreach (string subDir in Directory.GetDirectories(fullFixtureDir).OrderBy(d => d, StringComparer.OrdinalIgnoreCase))
        {
            if (File.Exists(Path.Combine(subDir, "new_zh.docx")) &&
                File.Exists(Path.Combine(subDir, "old_en.docx")))
            {
                AvailableCaseIds.Add(Path.GetFileName(subDir));
            }
        }

        string chosen = AvailableCaseIds.FirstOrDefault(c => string.Equals(c, initialCaseId, StringComparison.OrdinalIgnoreCase))
            ?? AvailableCaseIds.FirstOrDefault()
            ?? initialCaseId;

        _selectedCaseId = chosen;
        OnPropertyChanged(nameof(SelectedCaseId));
        if (!string.IsNullOrWhiteSpace(chosen))
        {
            LoadCaseFromRoot(fullFixtureDir, chosen);
        }
    }

    private void LoadCaseFromRoot(string rootDir, string caseId)
    {
        string caseDir = Path.Combine(rootDir, caseId);
        string? oldZh = File.Exists(Path.Combine(caseDir, "old_zh.docx")) ? Path.Combine(caseDir, "old_zh.docx") : null;
        string newZh = Path.Combine(caseDir, "new_zh.docx");
        string oldEn = Path.Combine(caseDir, "old_en.docx");
        LoadCase(caseId, oldZh, newZh, oldEn, _workspaceDir);
    }

    public void LoadCase(
        string caseId,
        string? oldZhPath,
        string newZhPath,
        string oldEnPath,
        string workspaceDir,
        NumericPolicy? policy = null)
    {
        _workspaceDir = Path.GetFullPath(workspaceDir);
        Directory.CreateDirectory(_workspaceDir);

        ReviewItems.Clear();
        EvidenceItems.Clear();
        QaItems.Clear();
        AuditEvents.Clear();
        PersistedAuditRecords.Clear();
        _lastQaReport = null;
        _lastOutputDocxPath = string.Empty;

        Guid projectId = Guid.NewGuid();
        if (File.Exists(oldEnPath))
        {
            var inputs = new List<DocumentInput> { new("old_en", Path.GetFullPath(oldEnPath)) };
            if (File.Exists(newZhPath))
            {
                inputs.Add(new DocumentInput("new_zh", Path.GetFullPath(newZhPath)));
            }
            if (!string.IsNullOrWhiteSpace(oldZhPath) && File.Exists(oldZhPath))
            {
                inputs.Add(new DocumentInput("old_zh", Path.GetFullPath(oldZhPath)));
            }

            string projWs = Path.Combine(_workspaceDir, $"proj-{caseId}-{Guid.NewGuid():N}"[..Math.Min(24, $"proj-{caseId}-{Guid.NewGuid():N}".Length)]);
            ProjectCreationResult created = _services.ProjectCreator.Execute(new CreateProjectRequest(
                projWs,
                $"T15-{caseId}",
                inputs));
            if (created.Manifest is not null)
            {
                projectId = created.Manifest.ProjectId;
            }
        }

        _session = _useCase.LoadReviewSession(new LoadNumericTableReviewRequest(
            projectId,
            caseId,
            oldZhPath,
            newZhPath,
            oldEnPath,
            policy ?? DefaultApprovedPolicy()));

        foreach (NumericTableReviewItem item in _session.Items)
        {
            ReviewItems.Add(new NumericTableReviewItemViewModel(item));
        }

        SelectedItem = ReviewItems.FirstOrDefault();
        ApproveAllExactCommand.RaiseCanExecuteChanged();
        VerifyQaCommand.RaiseCanExecuteChanged();
        UpdateTmIsolationSummary();
        QaSummaryText = $"Loaded '{caseId}': {ReviewItems.Count} numeric/table item(s), {_session.GlobalBlockReasons.Count} global blocker(s).";
        ActionFeedback = _session.Items.Any(i => i.IsBlocked)
            ? $"Loaded '{caseId}' with blocked item(s) ({string.Join(", ", _session.GlobalBlockReasons)}). Resolve before publishing."
            : $"Loaded '{caseId}': review table headers, row labels, merge spans, and NIE evidence.";
    }

    private void ExecuteConfirmSelected()
    {
        if (_session is null || SelectedItem is null)
        {
            return;
        }

        NumericTableReviewActionOutcome res = _useCase.ConfirmItem(
            _session,
            SelectedItem.Id,
            EditableTargetText,
            "desktop-translator",
            explicitConfirmation: IsExplicitlyConfirmed);

        _session = res.Session;
        if (res.Item is not null)
        {
            SelectedItem.Item = res.Item;
        }
        RefreshEvidenceAndPreviews();
        ActionFeedback = res.Message;

        if (res.AuditEvent is not null)
        {
            RecordAudit(res.AuditEvent);
        }
    }

    private void ExecuteApproveAllExact()
    {
        if (_session is null)
        {
            return;
        }

        var (updated, audits, approvedCount, skippedCount) = _useCase.ApproveAllExact(_session, "desktop-translator");
        _session = updated;
        SyncItemsFromSession();

        foreach (AuditEventRecord ev in audits)
        {
            RecordAudit(ev);
        }

        ActionFeedback = $"Batch-confirmed {approvedCount} Exact item(s); {skippedCount} ambiguous/manual/blocked item(s) retained for explicit review.";
    }

    private void ExecuteReopenSelected()
    {
        if (_session is null || SelectedItem is null)
        {
            return;
        }

        NumericTableReviewActionOutcome res = _useCase.ReopenItem(
            _session,
            SelectedItem.Id,
            "desktop-translator",
            "Reopened for numeric/table verification");

        _session = res.Session;
        if (res.Item is not null)
        {
            SelectedItem.Item = res.Item;
        }
        RefreshEvidenceAndPreviews();
        ActionFeedback = res.Message;

        if (res.AuditEvent is not null)
        {
            RecordAudit(res.AuditEvent);
        }
    }

    private void ExecuteSimulateStale()
    {
        if (_session is null || SelectedItem is null || !File.Exists(_session.OldEnPath))
        {
            return;
        }

        DocxStructureInventory inv = _services.InventoryReader.ReadInventory(_session.OldEnPath);
        DocxTableInventoryReport tbl = new OpenXmlTableInventoryReader(new DocxSafetyInspector(), _services.Hasher).ReadTables(_session.OldEnPath);

        var (updated, audits, invalidatedCount) = _useCase.ValidateFreshness(
            _session,
            "simulated-upstream-source-drift",
            inv,
            tbl,
            "system-watch");

        _session = updated;
        SyncItemsFromSession();
        foreach (AuditEventRecord ev in audits)
        {
            RecordAudit(ev);
        }

        ActionFeedback = invalidatedCount > 0
            ? $"Upstream hash drift simulated: {invalidatedCount} approved item(s) StaleInvalidated and patch(es) voided."
            : "No Approved items to invalidate (approve an item first to test drift invalidation).";
    }

    private void ExecuteVerifyQa()
    {
        if (_session is null || string.IsNullOrWhiteSpace(_lastOutputDocxPath))
        {
            return;
        }

        NumericTableQaReport qa = _useCase.VerifyPostUpdateOutput(_session, _lastOutputDocxPath, OutputMode.Redline);
        ApplyQaReportToUi(qa);
    }

    public NumericTableApplyResult ApplyDraft(
        OutputMode mode,
        string outputDocxPath,
        bool allowPartialDraft = false,
        bool routeVerifiedProseToTm = false)
    {
        if (_session is null)
        {
            throw new InvalidOperationException("No numeric/table review session is loaded.");
        }

        NumericTableApplyResult res = _useCase.ApplyApprovedUpdates(new ApplyNumericTableReviewRequest(
            _session,
            outputDocxPath,
            mode,
            "DeltaCAT-Desktop",
            AllowPartialDraftWithoutResolvingAllBlockers: allowPartialDraft,
            RouteVerifiedProseToTm: routeVerifiedProseToTm));

        _session = res.UpdatedSession;
        SyncItemsFromSession();
        foreach (AuditEventRecord ev in res.AuditEvents)
        {
            RecordAudit(ev);
        }

        if (res.Succeeded)
        {
            _lastOutputDocxPath = outputDocxPath;
            VerifyQaCommand.RaiseCanExecuteChanged();
        }

        if (res.QaReport is not null)
        {
            ApplyQaReportToUi(res.QaReport);
        }
        else
        {
            QaSummaryText = $"Apply blocked before QA: {res.Message}";
        }

        UpdateTmIsolationSummary();
        ActionFeedback = res.Message;
        return res;
    }

    private void ApplyQaReportToUi(NumericTableQaReport qa)
    {
        _lastQaReport = qa;
        QaItems.Clear();
        foreach (NumericTableQaCheckItem qi in qa.Items)
        {
            QaItems.Add($"[{qi.Status}] {qi.StructuralPath} | Val={qi.ValuePassed} Unit={qi.UnitPassed} Cal={qi.CalendarPassed} Prec={qi.PrecisionPassed} Col={qi.ColumnSemanticsPassed} Merge={qi.MergeAndStructurePreserved} -> \"{qi.ActualAcceptedValue}\"");
        }

        QaSummaryText = $"Independent NIE QA: {qa.Status} ({qa.PassedCount}/{qa.TotalItems} passed, {qa.FailedCount} failed, {qa.BlockedCount} blocked)";
        UpdateTmIsolationSummary();
    }

    private void UpdateTmIsolationSummary()
    {
        int totalTm = _tmSink.Entries.Count;
        int badTm = _tmSink.Entries.Count(e =>
            e.Route != TmRoute.ApprovedFullParagraphOnly ||
            e.BlockStructuralPath.Contains("/w:tbl[", StringComparison.Ordinal));
        TmIsolationSummary = $"TM Entries: {totalTm} | Table-Numeric TM Pollution: {badTm} ({(badTm == 0 ? "Zero Pollution Verified" : "VIOLATION")})";
    }

    private void SyncItemsFromSession()
    {
        if (_session is null)
        {
            return;
        }

        Guid? selectedId = SelectedItem?.Id;
        var map = _session.Items.ToDictionary(i => i.Id);
        foreach (NumericTableReviewItemViewModel vm in ReviewItems)
        {
            if (map.TryGetValue(vm.Id, out NumericTableReviewItem? updated))
            {
                vm.Item = updated;
            }
        }

        if (selectedId.HasValue)
        {
            SelectedItem = ReviewItems.FirstOrDefault(r => r.Id == selectedId.Value);
        }
        RefreshEvidenceAndPreviews();
    }

    private void RefreshEvidenceAndPreviews()
    {
        EvidenceItems.Clear();
        if (SelectedItem is null)
        {
            RedlinePreviewText = string.Empty;
            TrackedPreviewText = string.Empty;
            return;
        }

        foreach (NumericEvidence ev in SelectedItem.Item.Evidence)
        {
            EvidenceItems.Add($"[{ev.Source}] {ev.Detail}");
        }

        UpdateLivePreviewText();
    }

    private void UpdateLivePreviewText()
    {
        if (SelectedItem is null)
        {
            RedlinePreviewText = string.Empty;
            TrackedPreviewText = string.Empty;
            return;
        }

        string oldVal = SelectedItem.Item.IsFullBlockReplacement
            ? SelectedItem.OldEnBlockText
            : SelectedItem.OldEnRawValue;
        RedlinePreviewText = $"Redline (#FF0000): replace \"{oldVal}\" -> [RED FF0000] \"{EditableTargetText}\" at {SelectedItem.StructuralPath}";
        TrackedPreviewText = $"TrackRevisions: <w:del>{oldVal}</w:del><w:ins>{EditableTargetText}</w:ins> at {SelectedItem.StructuralPath}";
    }

    private void RecordAudit(AuditEventRecord ev)
    {
        PersistedAuditRecords.Add(ev);
        AuditEvents.Insert(0, $"[{ev.TimeUtc:HH:mm:ss}] {ev.Action} entity={ev.EntityId.ToString()[..8]}");
        if (_session is not null)
        {
            try
            {
                _services.ProjectRepository.SaveReviewState(_session.ProjectId, [], [ev]);
            }
            catch
            {
                // In-memory audit still captured when no SQLite project workspace is attached.
            }
        }
    }

    public void ExportAuditJson(string outputJsonPath)
    {
        string fullOut = Path.GetFullPath(outputJsonPath);
        Directory.CreateDirectory(Path.GetDirectoryName(fullOut)!);
        int badTm = _tmSink.Entries.Count(e =>
            e.Route != TmRoute.ApprovedFullParagraphOnly ||
            e.BlockStructuralPath.Contains("/w:tbl[", StringComparison.Ordinal));

        File.WriteAllText(fullOut, JsonSerializer.Serialize(new
        {
            caseId = _session?.CaseId,
            projectId = _session?.ProjectId,
            newZhPath = _session?.NewZhPath,
            oldEnPath = _session?.OldEnPath,
            tmEntryCount = _tmSink.Entries.Count,
            tableNumericTmEntryCount = badTm,
            qaReport = _lastQaReport,
            items = ReviewItems.Select(r => new
            {
                id = r.Id,
                kind = r.Kind.ToString(),
                disposition = r.Disposition.ToString(),
                semanticType = r.Item.SemanticType.ToString(),
                calendar = r.Item.Calendar.ToString(),
                scale = r.Item.Scale,
                precision = r.Item.Precision,
                tmRoute = r.Item.TmRoute.ToString(),
                tableStructure = r.Item.TableStructure,
                evidence = r.Item.Evidence,
                approvedTargetText = r.ApprovedTargetText,
                blockReason = r.BlockReason.ToString()
            }).ToArray(),
            auditEvents = PersistedAuditRecords
        }, JsonOpts));
    }

    private static NumericTableReviewUseCase BuildFallbackUseCase(DesktopServices services, ITmSink tmSink)
    {
        var safety = new DocxSafetyInspector();
        var tableReader = new OpenXmlTableInventoryReader(safety, services.Hasher);
        var revProjector = new OpenXmlRevisionProjector(safety, services.Hasher);
        var nieUseCase = new NumericIntelligenceUseCase(services.Hasher, safety, services.InventoryReader, tableReader, tmSink);
        var redlineApply = new ApplyPatchPlanUseCase(services.Hasher, safety, new OpenXmlRedlinePatcher(safety, services.Hasher));
        var trackedApply = new ApplyPatchPlanUseCase(services.Hasher, safety, new OpenXmlTrackedRevisionPatcher(safety, services.Hasher));
        var exporter = new TransactionalExportUseCase(services.Hasher, safety, services.InventoryReader, revProjector, redlineApply, trackedApply);
        return new NumericTableReviewUseCase(services.Hasher, services.InventoryReader, tableReader, revProjector, nieUseCase, exporter, tmSink, redlineApply);
    }
}
