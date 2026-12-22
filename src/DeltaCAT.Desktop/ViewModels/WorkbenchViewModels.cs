using System.Collections.ObjectModel;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using DeltaCAT.Application;
using DeltaCAT.Desktop.Services;
using DeltaCAT.Domain;

namespace DeltaCAT.Desktop.ViewModels;

public sealed class PaneBlockItemViewModel : ViewModelBase
{
    private bool _isSelected;
    private string _text = string.Empty;
    private string _badge = string.Empty;

    public string StructuralPath { get; init; } = string.Empty;
    public int Ordinal { get; init; }
    public string HeadingPath { get; init; } = string.Empty;
    public string Text { get => _text; set => SetProperty(ref _text, value); }
    public string TextHash { get; init; } = string.Empty;
    public string Badge { get => _badge; set => SetProperty(ref _badge, value); }
    public bool IsSelected { get => _isSelected; set => SetProperty(ref _isSelected, value); }
}

public sealed class SelectableBlockOptionViewModel : ViewModelBase
{
    private bool _isChecked;

    public string StructuralPath { get; init; } = string.Empty;
    public string TextHash { get; init; } = string.Empty;
    public string PreviewText { get; init; } = string.Empty;
    public string DisplayLabel => $"{StructuralPath} — {(PreviewText.Length > 48 ? PreviewText[..48] + "..." : PreviewText)}";
    public bool IsChecked { get => _isChecked; set => SetProperty(ref _isChecked, value); }
}

public sealed class DiffRowViewModel : ViewModelBase
{
    private AlignmentStatus _status;
    private bool _isManuallyConfirmed;
    private string _newEnDraftText = string.Empty;
    private IReadOnlyList<BlockLocator> _verifiedTargetLocators = [];

    public DiffRowViewModel(AlignmentCandidate candidate)
    {
        Candidate = candidate;
        DiffId = candidate.DiffId;
        Kind = candidate.Kind;
        _status = candidate.Status;
        Confidence = candidate.Confidence;
        BlockReason = candidate.BlockReason;
        Reason = candidate.Reason;
        CanAutoEmitPatch = candidate.CanAutoEmitPatch;
        OldZhBlocks = candidate.OldZhBlocks;
        NewZhBlocks = candidate.NewZhBlocks;
        OldEnBlocks = candidate.OldEnBlocks;

        OldZhText = string.Join("\n", candidate.OldZhBlocks.Select(b => b.Text));
        NewZhText = string.Join("\n", candidate.NewZhBlocks.Select(b => b.Text));
        OldEnText = string.Join("\n", candidate.OldEnBlocks.Select(b => b.Text));
        _newEnDraftText = candidate.Kind == DiffKind.Unchanged || candidate.Kind == DiffKind.Excluded
            ? OldEnText
            : (string.IsNullOrEmpty(OldEnText) ? "[Draft translation required]" : OldEnText);
    }

    public AlignmentCandidate Candidate { get; }
    public Guid DiffId { get; }
    public DiffKind Kind { get; }
    public AlignmentStatus Status
    {
        get => _status;
        set
        {
            if (SetProperty(ref _status, value))
            {
                OnPropertyChanged(nameof(StatusBadge));
                OnPropertyChanged(nameof(IsBlocked));
                OnPropertyChanged(nameof(IsExcluded));
                OnPropertyChanged(nameof(IsLowConfidenceOrDuplicate));
            }
        }
    }

    public double Confidence { get; }
    public string ConfidenceText => $"{Confidence:P0}";
    public BlockReason BlockReason { get; }
    public string Reason { get; }
    public bool CanAutoEmitPatch { get; }
    public IReadOnlyList<DiffBlockRef> OldZhBlocks { get; }
    public IReadOnlyList<DiffBlockRef> NewZhBlocks { get; }
    public IReadOnlyList<DiffBlockRef> OldEnBlocks { get; }

    public string OldZhText { get; }
    public string NewZhText { get; }
    public string OldEnText { get; }
    public string NewEnDraftText { get => _newEnDraftText; set => SetProperty(ref _newEnDraftText, value); }

    public bool IsManuallyConfirmed
    {
        get => _isManuallyConfirmed;
        set => SetProperty(ref _isManuallyConfirmed, value);
    }

    public IReadOnlyList<BlockLocator> VerifiedTargetLocators
    {
        get => _verifiedTargetLocators;
        set => SetProperty(ref _verifiedTargetLocators, value);
    }

    public bool IsExcluded => Kind == DiffKind.Excluded || Status == AlignmentStatus.Excluded;
    public bool IsBlocked => Kind == DiffKind.Blocked || Status == AlignmentStatus.Blocked;
    public bool IsLowConfidenceOrDuplicate =>
        BlockReason == BlockReason.DuplicateParagraphBlocked ||
        BlockReason == BlockReason.LowConfidenceRequiresReview ||
        BlockReason == BlockReason.MissingOldZhRequiresConfirmation ||
        Status == AlignmentStatus.NeedsReview;

    public string StatusBadge
    {
        get
        {
            if (IsExcluded) return "Excluded";
            if (BlockReason == BlockReason.DuplicateParagraphBlocked) return "Duplicate (Blocked)";
            if (IsBlocked) return "Blocked";
            if (IsManuallyConfirmed || Status == AlignmentStatus.Confirmed) return "Confirmed";
            if (BlockReason == BlockReason.LowConfidenceRequiresReview) return "LowConfidence";
            if (Status == AlignmentStatus.NeedsReview) return "NeedsReview";
            if (Kind == DiffKind.Unchanged) return "Unchanged";
            return "AutoReady";
        }
    }

    public string PrimaryPreview => !string.IsNullOrWhiteSpace(NewZhText) ? NewZhText : (!string.IsNullOrWhiteSpace(OldZhText) ? OldZhText : OldEnText);
}

public sealed class WorkbenchViewModel : ViewModelBase
{
    private sealed record UndoSnapshot(
        DiffRowViewModel Row,
        AlignmentStatus PreviousStatus,
        bool PreviousManuallyConfirmed,
        IReadOnlyList<BlockLocator> PreviousLocators,
        string PreviousDraftText);

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly DesktopServices _services;
    private readonly Stack<UndoSnapshot> _undoStack = new();

    private AlignmentReport? _currentReport;
    private DiffRowViewModel? _selectedDiffRow;
    private string _searchText = string.Empty;
    private string _newEnDraftEditorText = string.Empty;
    private string _actionFeedback = "Select a diff item to inspect synchronized panes or perform manual alignment confirmation.";
    private string _summaryStripText = "No alignment loaded.";

    public WorkbenchViewModel(DesktopServices services)
    {
        _services = services;
        AllDiffRows = [];
        FilteredDiffRows = [];
        OldZhPaneBlocks = [];
        NewZhPaneBlocks = [];
        OldEnPaneBlocks = [];
        NewEnPaneBlocks = [];
        SelectableNewZhBlocks = [];
        SelectableOldEnBlocks = [];
        AuditTrail = [];

        PreviousDiffCommand = new RelayCommand(_ => MoveSelection(-1), _ => FilteredDiffRows.Count > 0);
        NextDiffCommand = new RelayCommand(_ => MoveSelection(+1), _ => FilteredDiffRows.Count > 0);
        ConfirmAlignmentCommand = new RelayCommand(_ => ExecuteConfirmAlignment(), _ => SelectedDiffRow is not null);
        UndoConfirmationCommand = new RelayCommand(_ => ExecuteUndo(), _ => _undoStack.Count > 0);
    }

    public bool HasSilentAutoApply => false;

    public AlignmentReport? CurrentReport => _currentReport;
    public ObservableCollection<DiffRowViewModel> AllDiffRows { get; }
    public ObservableCollection<DiffRowViewModel> FilteredDiffRows { get; }
    public ObservableCollection<PaneBlockItemViewModel> OldZhPaneBlocks { get; }
    public ObservableCollection<PaneBlockItemViewModel> NewZhPaneBlocks { get; }
    public ObservableCollection<PaneBlockItemViewModel> OldEnPaneBlocks { get; }
    public ObservableCollection<PaneBlockItemViewModel> NewEnPaneBlocks { get; }
    public ObservableCollection<SelectableBlockOptionViewModel> SelectableNewZhBlocks { get; }
    public ObservableCollection<SelectableBlockOptionViewModel> SelectableOldEnBlocks { get; }
    public ObservableCollection<string> AuditTrail { get; }

    public RelayCommand PreviousDiffCommand { get; }
    public RelayCommand NextDiffCommand { get; }
    public RelayCommand ConfirmAlignmentCommand { get; }
    public RelayCommand UndoConfirmationCommand { get; }

    public DiffRowViewModel? SelectedDiffRow
    {
        get => _selectedDiffRow;
        set
        {
            if (SetProperty(ref _selectedDiffRow, value))
            {
                OnSelectedDiffChanged();
            }
        }
    }

    public string SearchText
    {
        get => _searchText;
        set
        {
            if (SetProperty(ref _searchText, value))
            {
                ApplyFilter();
            }
        }
    }

    public string NewEnDraftEditorText
    {
        get => _newEnDraftEditorText;
        set
        {
            if (SetProperty(ref _newEnDraftEditorText, value) && SelectedDiffRow is not null && !SelectedDiffRow.IsExcluded)
            {
                SelectedDiffRow.NewEnDraftText = value;
                SyncNewEnPaneTexts();
            }
        }
    }

    public string ActionFeedback { get => _actionFeedback; private set => SetProperty(ref _actionFeedback, value); }
    public string SummaryStripText { get => _summaryStripText; private set => SetProperty(ref _summaryStripText, value); }

    public string PositionIndicator
    {
        get
        {
            if (FilteredDiffRows.Count == 0 || SelectedDiffRow is null)
            {
                return "0 / 0";
            }
            int idx = FilteredDiffRows.IndexOf(SelectedDiffRow);
            return idx >= 0 ? $"{idx + 1} / {FilteredDiffRows.Count}" : $"0 / {FilteredDiffRows.Count}";
        }
    }

    public bool CanEditSelectedDraft =>
        SelectedDiffRow is not null &&
        !SelectedDiffRow.IsExcluded &&
        SelectedDiffRow.Kind != DiffKind.Unchanged;

    public void LoadAlignment(
        string? oldZhPath,
        string newZhPath,
        string oldEnPath,
        string? comparisonPath,
        string excludeSectionsText)
    {
        string[] excludes = (excludeSectionsText ?? string.Empty)
            .Split([',', ';', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        AlignmentReport report = _services.AlignmentUseCase.CompareAndAlign(new CompareAndAlignRequest(
            OldZhPath: string.IsNullOrWhiteSpace(oldZhPath) ? null : oldZhPath,
            NewZhPath: newZhPath,
            OldEnPath: oldEnPath,
            ComparisonPath: string.IsNullOrWhiteSpace(comparisonPath) ? null : comparisonPath,
            ExcludeSectionPatterns: excludes));

        _currentReport = report;
        _undoStack.Clear();
        AllDiffRows.Clear();
        foreach (AlignmentCandidate item in report.Items)
        {
            AllDiffRows.Add(new DiffRowViewModel(item));
        }

        PopulatePaneBlocks(oldZhPath, newZhPath, oldEnPath);
        ApplyFilter();

        if (FilteredDiffRows.Count > 0)
        {
            SelectedDiffRow = FilteredDiffRows.FirstOrDefault(r => r.Kind == DiffKind.Modified)
                ?? FilteredDiffRows[0];
        }

        UpdateSummaryStrip();
    }

    private void PopulatePaneBlocks(string? oldZhPath, string newZhPath, string oldEnPath)
    {
        OldZhPaneBlocks.Clear();
        NewZhPaneBlocks.Clear();
        OldEnPaneBlocks.Clear();
        NewEnPaneBlocks.Clear();

        if (!string.IsNullOrWhiteSpace(oldZhPath) && File.Exists(oldZhPath))
        {
            DocxStructureInventory ozInv = _services.InventoryReader.ReadInventory(oldZhPath);
            foreach (DocxBlock b in ozInv.MainBodyBlocks)
            {
                OldZhPaneBlocks.Add(new PaneBlockItemViewModel
                {
                    StructuralPath = b.StructuralPath,
                    Ordinal = b.Ordinal,
                    Text = b.Text,
                    TextHash = b.TextHash
                });
            }
        }

        if (File.Exists(newZhPath))
        {
            DocxStructureInventory nzInv = _services.InventoryReader.ReadInventory(newZhPath);
            foreach (DocxBlock b in nzInv.MainBodyBlocks)
            {
                NewZhPaneBlocks.Add(new PaneBlockItemViewModel
                {
                    StructuralPath = b.StructuralPath,
                    Ordinal = b.Ordinal,
                    Text = b.Text,
                    TextHash = b.TextHash
                });
            }
        }

        if (File.Exists(oldEnPath))
        {
            DocxStructureInventory oeInv = _services.InventoryReader.ReadInventory(oldEnPath);
            foreach (DocxBlock b in oeInv.MainBodyBlocks)
            {
                OldEnPaneBlocks.Add(new PaneBlockItemViewModel
                {
                    StructuralPath = b.StructuralPath,
                    Ordinal = b.Ordinal,
                    Text = b.Text,
                    TextHash = b.TextHash
                });
                NewEnPaneBlocks.Add(new PaneBlockItemViewModel
                {
                    StructuralPath = b.StructuralPath,
                    Ordinal = b.Ordinal,
                    Text = b.Text,
                    TextHash = b.TextHash
                });
            }
        }
    }

    private void ApplyFilter()
    {
        DiffRowViewModel? prevSelected = SelectedDiffRow;
        FilteredDiffRows.Clear();
        string q = SearchText.Trim();

        foreach (DiffRowViewModel row in AllDiffRows)
        {
            if (string.IsNullOrEmpty(q) ||
                row.OldZhText.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                row.NewZhText.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                row.OldEnText.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                row.NewEnDraftText.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                row.StatusBadge.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                row.Kind.ToString().Contains(q, StringComparison.OrdinalIgnoreCase) ||
                row.NewZhBlocks.Any(b => b.StructuralPath.Contains(q, StringComparison.OrdinalIgnoreCase)))
            {
                FilteredDiffRows.Add(row);
            }
        }

        if (prevSelected is not null && FilteredDiffRows.Contains(prevSelected))
        {
            SelectedDiffRow = prevSelected;
        }
        else
        {
            SelectedDiffRow = FilteredDiffRows.FirstOrDefault();
        }

        PreviousDiffCommand.RaiseCanExecuteChanged();
        NextDiffCommand.RaiseCanExecuteChanged();
        OnPropertyChanged(nameof(PositionIndicator));
    }

    private void MoveSelection(int delta)
    {
        if (FilteredDiffRows.Count == 0)
        {
            return;
        }

        int cur = SelectedDiffRow is null ? 0 : FilteredDiffRows.IndexOf(SelectedDiffRow);
        if (cur < 0) cur = 0;
        int next = Math.Clamp(cur + delta, 0, FilteredDiffRows.Count - 1);
        SelectedDiffRow = FilteredDiffRows[next];
    }

    private void OnSelectedDiffChanged()
    {
        SelectableNewZhBlocks.Clear();
        SelectableOldEnBlocks.Clear();

        if (SelectedDiffRow is null)
        {
            ClearPaneSelections();
            OnPropertyChanged(nameof(PositionIndicator));
            OnPropertyChanged(nameof(CanEditSelectedDraft));
            ConfirmAlignmentCommand.RaiseCanExecuteChanged();
            return;
        }

        var selectedOldZhPaths = SelectedDiffRow.OldZhBlocks.Select(b => b.StructuralPath).ToHashSet(StringComparer.Ordinal);
        var selectedNewZhPaths = SelectedDiffRow.NewZhBlocks.Select(b => b.StructuralPath).ToHashSet(StringComparer.Ordinal);
        var selectedOldEnPaths = SelectedDiffRow.OldEnBlocks.Select(b => b.StructuralPath).ToHashSet(StringComparer.Ordinal);

        foreach (PaneBlockItemViewModel b in OldZhPaneBlocks)
        {
            b.IsSelected = selectedOldZhPaths.Contains(b.StructuralPath);
        }

        foreach (PaneBlockItemViewModel b in NewZhPaneBlocks)
        {
            b.IsSelected = selectedNewZhPaths.Contains(b.StructuralPath);
            SelectableNewZhBlocks.Add(new SelectableBlockOptionViewModel
            {
                StructuralPath = b.StructuralPath,
                TextHash = b.TextHash,
                PreviewText = b.Text,
                IsChecked = b.IsSelected
            });
        }

        foreach (PaneBlockItemViewModel b in OldEnPaneBlocks)
        {
            b.IsSelected = selectedOldEnPaths.Contains(b.StructuralPath);
            SelectableOldEnBlocks.Add(new SelectableBlockOptionViewModel
            {
                StructuralPath = b.StructuralPath,
                TextHash = b.TextHash,
                PreviewText = b.Text,
                IsChecked = b.IsSelected
            });
        }

        foreach (PaneBlockItemViewModel b in NewEnPaneBlocks)
        {
            b.IsSelected = selectedOldEnPaths.Contains(b.StructuralPath);
        }

        _newEnDraftEditorText = SelectedDiffRow.NewEnDraftText;
        OnPropertyChanged(nameof(NewEnDraftEditorText));
        OnPropertyChanged(nameof(PositionIndicator));
        OnPropertyChanged(nameof(CanEditSelectedDraft));
        ConfirmAlignmentCommand.RaiseCanExecuteChanged();
    }

    private void ClearPaneSelections()
    {
        foreach (PaneBlockItemViewModel b in OldZhPaneBlocks) b.IsSelected = false;
        foreach (PaneBlockItemViewModel b in NewZhPaneBlocks) b.IsSelected = false;
        foreach (PaneBlockItemViewModel b in OldEnPaneBlocks) b.IsSelected = false;
        foreach (PaneBlockItemViewModel b in NewEnPaneBlocks) b.IsSelected = false;
    }

    private void SyncNewEnPaneTexts()
    {
        if (SelectedDiffRow is null)
        {
            return;
        }
        var targetPaths = SelectedDiffRow.OldEnBlocks.Select(b => b.StructuralPath).ToHashSet(StringComparer.Ordinal);
        foreach (PaneBlockItemViewModel b in NewEnPaneBlocks.Where(x => targetPaths.Contains(x.StructuralPath)))
        {
            b.Text = SelectedDiffRow.NewEnDraftText;
            b.Badge = SelectedDiffRow.IsManuallyConfirmed ? "Confirmed Draft" : "Draft";
        }
    }

    private void ExecuteConfirmAlignment()
    {
        if (_currentReport is null || SelectedDiffRow is null)
        {
            return;
        }

        DiffRowViewModel row = SelectedDiffRow;
        List<string> chosenNewZh = SelectableNewZhBlocks.Where(x => x.IsChecked).Select(x => x.StructuralPath).ToList();
        List<SelectableBlockOptionViewModel> chosenOldEn = SelectableOldEnBlocks.Where(x => x.IsChecked).ToList();

        var expectedHashes = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (SelectableBlockOptionViewModel enOpt in chosenOldEn)
        {
            expectedHashes[enOpt.StructuralPath] = enOpt.TextHash;
        }

        var confirmReq = new ManualConfirmationRequest(
            _currentReport.ReportId,
            [
                new ManualConfirmationEntry(
                    row.DiffId,
                    chosenNewZh,
                    chosenOldEn.Select(x => x.StructuralPath).ToArray(),
                    expectedHashes,
                    "desktop-translator",
                    $"Manual {chosenNewZh.Count}:{chosenOldEn.Count} workbench confirmation")
            ]);

        ConfirmedAlignmentResult res = _services.AlignmentUseCase.ConfirmAlignments(_currentReport, confirmReq);
        if (!res.Succeeded)
        {
            string reasons = string.Join(", ", res.BlockReasons);
            ActionFeedback = $"Confirmation rejected ({reasons}): {string.Join("; ", res.Errors)}";
            AuditTrail.Insert(0, $"[{DateTimeOffset.Now:HH:mm:ss}] BLOCKED confirm {row.Kind} ({reasons})");
            return;
        }

        _undoStack.Push(new UndoSnapshot(
            row,
            row.Status,
            row.IsManuallyConfirmed,
            row.VerifiedTargetLocators,
            row.NewEnDraftText));

        ConfirmedAlignmentItem confirmed = res.ConfirmedItems[0];
        row.Status = AlignmentStatus.Confirmed;
        row.IsManuallyConfirmed = true;
        row.VerifiedTargetLocators = confirmed.VerifiedTargetLocators;
        SyncNewEnPaneTexts();

        ActionFeedback = $"Confirmed {row.Kind} ({chosenNewZh.Count}:{chosenOldEn.Count}) -> {confirmed.VerifiedTargetLocators.Count} verified locator(s). Ready for explicit export.";
        AuditTrail.Insert(0, $"[{DateTimeOffset.Now:HH:mm:ss}] CONFIRMED {row.Kind} ({chosenNewZh.Count}:{chosenOldEn.Count}) diff={row.DiffId.ToString()[..8]}");
        UndoConfirmationCommand.RaiseCanExecuteChanged();
        UpdateSummaryStrip();
    }

    private void ExecuteUndo()
    {
        if (_undoStack.Count == 0)
        {
            return;
        }

        UndoSnapshot snap = _undoStack.Pop();
        snap.Row.Status = snap.PreviousStatus;
        snap.Row.IsManuallyConfirmed = snap.PreviousManuallyConfirmed;
        snap.Row.VerifiedTargetLocators = snap.PreviousLocators;
        snap.Row.NewEnDraftText = snap.PreviousDraftText;

        if (SelectedDiffRow == snap.Row)
        {
            _newEnDraftEditorText = snap.PreviousDraftText;
            OnPropertyChanged(nameof(NewEnDraftEditorText));
        }

        SyncNewEnPaneTexts();
        ActionFeedback = $"Undid confirmation for {snap.Row.Kind} diff={snap.Row.DiffId.ToString()[..8]}; reverted to {snap.PreviousStatus}.";
        AuditTrail.Insert(0, $"[{DateTimeOffset.Now:HH:mm:ss}] UNDO {snap.Row.Kind} diff={snap.Row.DiffId.ToString()[..8]} -> {snap.PreviousStatus}");
        UndoConfirmationCommand.RaiseCanExecuteChanged();
        UpdateSummaryStrip();
    }

    private void UpdateSummaryStrip()
    {
        int review = AllDiffRows.Count(r => r.Status == AlignmentStatus.NeedsReview);
        int confirmed = AllDiffRows.Count(r => r.IsManuallyConfirmed || r.Status == AlignmentStatus.Confirmed);
        int excluded = AllDiffRows.Count(r => r.IsExcluded);
        int blocked = AllDiffRows.Count(r => r.IsBlocked);
        SummaryStripText = $"Total: {AllDiffRows.Count} diffs  •  NeedsReview: {review}  •  Confirmed: {confirmed}  •  Excluded: {excluded}  •  Blocked: {blocked}";
    }

    public void ExportWorkbenchStateJson(string outputJsonPath)
    {
        var state = new
        {
            summaryStrip = SummaryStripText,
            hasSilentAutoApply = HasSilentAutoApply,
            searchText = SearchText,
            selectedDiffId = SelectedDiffRow?.DiffId,
            selectedKind = SelectedDiffRow?.Kind.ToString(),
            selectedStatusBadge = SelectedDiffRow?.StatusBadge,
            paneCounts = new
            {
                oldZh = OldZhPaneBlocks.Count,
                newZh = NewZhPaneBlocks.Count,
                oldEn = OldEnPaneBlocks.Count,
                newEn = NewEnPaneBlocks.Count
            },
            auditTrail = AuditTrail.ToArray(),
            diffs = AllDiffRows.Select(r => new
            {
                diffId = r.DiffId,
                kind = r.Kind.ToString(),
                status = r.Status.ToString(),
                statusBadge = r.StatusBadge,
                confidence = r.Confidence,
                blockReason = r.BlockReason.ToString(),
                canAutoEmitPatch = r.CanAutoEmitPatch,
                isManuallyConfirmed = r.IsManuallyConfirmed,
                verifiedLocatorCount = r.VerifiedTargetLocators.Count
            }).ToArray()
        };

        string fullOut = Path.GetFullPath(outputJsonPath);
        string? dir = Path.GetDirectoryName(fullOut);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }
        File.WriteAllText(fullOut, JsonSerializer.Serialize(state, JsonOpts));
    }
}

public sealed class MainShellViewModel : ViewModelBase
{
    private int _selectedTabIndex;

    public MainShellViewModel(DesktopServices services, MainImportViewModel? importViewModel = null)
    {
        ImportViewModel = importViewModel ?? new MainImportViewModel(services);
        WorkbenchViewModel = new WorkbenchViewModel(services);
        TermsViewModel = new TermsAndAiViewModel(services);
        ReviewViewModel = new ReviewAndApplyViewModel(services);
        NumericViewModel = new NumericTableReviewViewModel(services, services.NumericTableReviewUseCase, services.TmSink);
        ImageReviewViewModel = new ImageReviewViewModel(services.ImageReviewUseCase, services.Hasher);
        QaDeliveryViewModel = new QaDeliveryViewModel(services);
        BatchReusePricingViewModel = new BatchReusePricingViewModel(services);

        ShowImportCommand = new RelayCommand(_ => SelectedTabIndex = 0);
        ShowWorkbenchCommand = new RelayCommand(_ => OpenWorkbenchFromCurrentBatch());
        ShowTermsCommand = new RelayCommand(_ => OpenTermsView());
        ShowReviewCommand = new RelayCommand(_ => SelectedTabIndex = 3);
        ShowNumericCommand = new RelayCommand(_ => SelectedTabIndex = 4);
        ShowImageCommand = new RelayCommand(_ => SelectedTabIndex = 5);
        ShowDeliveryCommand = new RelayCommand(_ => SelectedTabIndex = 6);
        ShowPricingCommand = new RelayCommand(_ => SelectedTabIndex = 7);
    }

    public MainImportViewModel ImportViewModel { get; }
    public WorkbenchViewModel WorkbenchViewModel { get; }
    public TermsAndAiViewModel TermsViewModel { get; }
    public ReviewAndApplyViewModel ReviewViewModel { get; }
    public NumericTableReviewViewModel NumericViewModel { get; }
    public ImageReviewViewModel ImageReviewViewModel { get; }
    public QaDeliveryViewModel QaDeliveryViewModel { get; }
    public BatchReusePricingViewModel BatchReusePricingViewModel { get; }

    public int SelectedTabIndex
    {
        get => _selectedTabIndex;
        set
        {
            if (SetProperty(ref _selectedTabIndex, value))
            {
                OnPropertyChanged(nameof(IsImportActive));
                OnPropertyChanged(nameof(IsWorkbenchActive));
                OnPropertyChanged(nameof(IsTermsActive));
                OnPropertyChanged(nameof(IsReviewActive));
                OnPropertyChanged(nameof(IsNumericActive));
                OnPropertyChanged(nameof(IsImageActive));
                OnPropertyChanged(nameof(IsDeliveryActive));
                OnPropertyChanged(nameof(IsPricingActive));
            }
        }
    }

    public bool IsImportActive => SelectedTabIndex == 0;
    public bool IsWorkbenchActive => SelectedTabIndex == 1;
    public bool IsTermsActive => SelectedTabIndex == 2;
    public bool IsReviewActive => SelectedTabIndex == 3;
    public bool IsNumericActive => SelectedTabIndex == 4;
    public bool IsImageActive => SelectedTabIndex == 5;
    public bool IsDeliveryActive => SelectedTabIndex == 6;
    public bool IsPricingActive => SelectedTabIndex == 7;

    public RelayCommand ShowImportCommand { get; }
    public RelayCommand ShowWorkbenchCommand { get; }
    public RelayCommand ShowTermsCommand { get; }
    public RelayCommand ShowReviewCommand { get; }
    public RelayCommand ShowNumericCommand { get; }
    public RelayCommand ShowImageCommand { get; }
    public RelayCommand ShowDeliveryCommand { get; }
    public RelayCommand ShowPricingCommand { get; }

    public void OpenWorkbenchFromCurrentBatch()
    {
        if (!string.IsNullOrWhiteSpace(ImportViewModel.NewZhPath) &&
            !string.IsNullOrWhiteSpace(ImportViewModel.OldEnPath))
        {
            WorkbenchViewModel.LoadAlignment(
                ImportViewModel.OldZhPath,
                ImportViewModel.NewZhPath,
                ImportViewModel.OldEnPath,
                ImportViewModel.ComparisonPath,
                ImportViewModel.ExcludeSectionsText);
        }
        SelectedTabIndex = 1;
    }

    public void LoadWorkbenchDemo(string s08AlignDir, string excludeSections)
    {
        string full = Path.GetFullPath(s08AlignDir);
        ImportViewModel.BatchName = "2026-Annual-Report-Workbench";
        ImportViewModel.OldZhPath = Path.Combine(full, "old_zh.docx");
        ImportViewModel.NewZhPath = Path.Combine(full, "new_zh.docx");
        ImportViewModel.OldEnPath = Path.Combine(full, "old_en.docx");
        ImportViewModel.ExcludeSectionsText = excludeSections;
        WorkbenchViewModel.LoadAlignment(
            ImportViewModel.OldZhPath,
            ImportViewModel.NewZhPath,
            ImportViewModel.OldEnPath,
            comparisonPath: null,
            excludeSectionsText: excludeSections);
        SelectedTabIndex = 1;
    }

    public void OpenTermsView()
    {
        if (TermsViewModel.AllTerms.Count == 0)
        {
            TermsViewModel.LoadDemoTerms();
        }
        SelectedTabIndex = 2;
    }

    public void LoadTermsDemo()
    {
        ImportViewModel.BatchName = "2026-Annual-Report-Terms-AI";
        TermsViewModel.LoadDemoTerms();
        SelectedTabIndex = 2;
    }

    public void LoadReviewDemo(string s05Dir, string workspaceDir)
    {
        ImportViewModel.BatchName = "2026-Annual-Report-Review-Apply";
        ReviewViewModel.LoadDemoScenario(s05Dir, workspaceDir);
        SelectedTabIndex = 3;
    }

    public void LoadNumericDemo(string nDir, string workspaceDir, string caseId = "n02")
    {
        ImportViewModel.BatchName = "2026-Annual-Report-Numeric-Table";
        NumericViewModel.LoadDemoScenario(nDir, workspaceDir, caseId);
        SelectedTabIndex = 4;
    }

    public void LoadImageDemo(string s07Dir)
    {
        ImportViewModel.BatchName = "2026-Annual-Report-Image-Review";
        ImageReviewViewModel.LoadDemoScenario(s07Dir);
        SelectedTabIndex = 5;
    }

    public void LoadDeliveryDemo(string fixtureDir, string workspaceDir)
    {
        ImportViewModel.BatchName = "2026-Annual-Report-QA-Delivery";
        QaDeliveryViewModel.LoadDemoScenario(fixtureDir, workspaceDir);
        SelectedTabIndex = 6;
    }

    public void LoadBatchPricingDemo(string fixtureDir, string workspaceDir)
    {
        ImportViewModel.BatchName = "2026-Annual-Report-Batch-Pricing";
        BatchReusePricingViewModel.LoadDemoScenario(fixtureDir, workspaceDir);
        SelectedTabIndex = 7;
    }
}
