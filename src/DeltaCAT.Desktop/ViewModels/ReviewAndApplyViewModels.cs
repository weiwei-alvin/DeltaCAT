using System.Collections.ObjectModel;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using DeltaCAT.Application;
using DeltaCAT.Desktop.Services;
using DeltaCAT.Domain;

namespace DeltaCAT.Desktop.ViewModels;

public sealed class ReviewItemViewModel : ViewModelBase
{
    private TextReviewItem _item;

    public ReviewItemViewModel(TextReviewItem item)
    {
        _item = item;
    }

    public TextReviewItem Item
    {
        get => _item;
        set
        {
            if (SetProperty(ref _item, value))
            {
                OnPropertyChanged(nameof(Disposition));
                OnPropertyChanged(nameof(PatchStatus));
                OnPropertyChanged(nameof(SuggestedEnText));
                OnPropertyChanged(nameof(DispositionBadge));
                OnPropertyChanged(nameof(RevisionNo));
            }
        }
    }

    public ReviewOperationKind OperationKind => _item.OperationKind;
    public string StructuralPath => _item.StructuralPath;
    public string SourceZhText => _item.SourceZhText;
    public string OldEnText => _item.OldEnText;
    public string SuggestedEnText => _item.SuggestedEnText;
    public double Confidence => _item.Confidence;
    public string ConfidenceText => $"{Confidence:P0}";
    public bool IsLowConfidence => _item.IsLowConfidence;
    public bool IsBlocked => _item.IsBlocked;
    public ReviewDisposition Disposition => _item.Disposition;
    public PatchLifecycleStatus PatchStatus => _item.PatchStatus;
    public int RevisionNo => _item.RevisionNo;
    public string DispositionBadge => _item.Disposition.ToString();
    public string OperationSummary => $"{OperationKind} • {StructuralPath}";
}

public sealed class ReviewAndApplyViewModel : ViewModelBase
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly DesktopServices _services;
    private Guid _projectId = Guid.NewGuid();
    private string _sourceDocxPath = string.Empty;
    private string _workspaceDir = string.Empty;
    private ReviewItemViewModel? _selectedItem;
    private string _manualDraftText = string.Empty;
    private bool _hasManualEditOnSelected;
    private string _redlinePreviewText = string.Empty;
    private string _trackedPreviewText = string.Empty;
    private string _actionFeedback = "Review suggested changes, inspect Redline/TrackRevisions previews, and approve before applying.";

    public ReviewAndApplyViewModel(DesktopServices services)
    {
        _services = services;
        ReviewItems = [];
        AuditEvents = [];
        PersistedAuditRecords = [];

        ApproveSelectedCommand = new RelayCommand(_ => ExecuteApproveSelected(), _ => SelectedItem is not null);
        ReopenSelectedCommand = new RelayCommand(_ => ExecuteReopenSelected(), _ => SelectedItem is not null);
        SimulateStaleCommand = new RelayCommand(_ => ExecuteSimulateStale(), _ => SelectedItem is not null);
    }

    public ObservableCollection<ReviewItemViewModel> ReviewItems { get; }
    public ObservableCollection<string> AuditEvents { get; }
    public List<AuditEventRecord> PersistedAuditRecords { get; }

    public RelayCommand ApproveSelectedCommand { get; }
    public RelayCommand ReopenSelectedCommand { get; }
    public RelayCommand SimulateStaleCommand { get; }

    public ReviewItemViewModel? SelectedItem
    {
        get => _selectedItem;
        set
        {
            if (SetProperty(ref _selectedItem, value))
            {
                _hasManualEditOnSelected = false;
                _manualDraftText = value?.SuggestedEnText ?? string.Empty;
                OnPropertyChanged(nameof(ManualDraftText));
                UpdatePreviewTexts();
                ApproveSelectedCommand.RaiseCanExecuteChanged();
                ReopenSelectedCommand.RaiseCanExecuteChanged();
                SimulateStaleCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public string ManualDraftText
    {
        get => _manualDraftText;
        set
        {
            if (SetProperty(ref _manualDraftText, value))
            {
                _hasManualEditOnSelected = true;
                if (SelectedItem is not null)
                {
                    PatchPreview p = _services.ReviewApplyUseCase.BuildPreview(
                        SelectedItem.OperationKind,
                        SelectedItem.OldEnText,
                        value,
                        SelectedItem.StructuralPath,
                        SelectedItem.Item.InsertPosition);
                    RedlinePreviewText = p.RedlinePreviewSummary;
                    TrackedPreviewText = p.TrackRevisionsPreviewSummary;
                }
            }
        }
    }

    public string RedlinePreviewText { get => _redlinePreviewText; private set => SetProperty(ref _redlinePreviewText, value); }
    public string TrackedPreviewText { get => _trackedPreviewText; private set => SetProperty(ref _trackedPreviewText, value); }
    public string ActionFeedback { get => _actionFeedback; private set => SetProperty(ref _actionFeedback, value); }

    public void LoadDemoScenario(string s05Dir, string workspaceDir)
    {
        ReviewItems.Clear();
        AuditEvents.Clear();
        PersistedAuditRecords.Clear();

        _workspaceDir = Path.GetFullPath(workspaceDir);
        _sourceDocxPath = Path.Combine(Path.GetFullPath(s05Dir), "old_en.docx");

        // Register project in SQLite so foreign_keys=ON persistence of TextReviewItems & AuditEvents works seamlessly.
        ProjectCreationResult created = _services.ProjectCreator.Execute(new CreateProjectRequest(
            _workspaceDir,
            "T14-Review-Project",
            [new DocumentInput("old_en", _sourceDocxPath)]));
        _projectId = created.Manifest?.ProjectId ?? Guid.NewGuid();

        DocxStructureInventory inv = _services.InventoryReader.ReadInventory(_sourceDocxPath);
        DocxBlock p2 = inv.MainBodyBlocks[1];
        DocxBlock p3 = inv.MainBodyBlocks[2];
        DocxBlock p9 = inv.MainBodyBlocks[8];
        DocxBlock p7 = inv.MainBodyBlocks[6];

        var uc = _services.ReviewApplyUseCase;
        ReviewItems.Add(new ReviewItemViewModel(uc.CreateReviewItem(
            _projectId, Guid.NewGuid(), ReviewOperationKind.InsertBlock, p2.StructuralPath,
            "新增編號項目。", "", "Inserted numbered item.", 0.96, isLowConfidence: false,
            insertPosition: InsertPosition.After, inheritNumbering: true)));

        ReviewItems.Add(new ReviewItemViewModel(uc.CreateReviewItem(
            _projectId, Guid.NewGuid(), ReviewOperationKind.DeleteBlock, p3.StructuralPath,
            "刪除第二條舊項目。", p3.Text, "", 0.95, isLowConfidence: false)));

        ReviewItems.Add(new ReviewItemViewModel(uc.CreateReviewItem(
            _projectId, Guid.NewGuid(), ReviewOperationKind.Modify, p9.StructuralPath,
            "更新結尾核准文字。", p9.Text, "Final preserved paragraph (reviewed).", 0.97, isLowConfidence: false)));

        ReviewItems.Add(new ReviewItemViewModel(uc.CreateReviewItem(
            _projectId, Guid.NewGuid(), ReviewOperationKind.Modify, p7.StructuralPath,
            "重複段落需人工確認。", p7.Text, "", 0.54, isLowConfidence: true)));

        SelectedItem = ReviewItems[0];
        PersistCurrentState();
    }

    private void UpdatePreviewTexts()
    {
        if (SelectedItem is null)
        {
            RedlinePreviewText = string.Empty;
            TrackedPreviewText = string.Empty;
            return;
        }

        RedlinePreviewText = SelectedItem.Item.Preview.RedlinePreviewSummary;
        TrackedPreviewText = SelectedItem.Item.Preview.TrackRevisionsPreviewSummary;
    }

    private void ExecuteApproveSelected()
    {
        if (SelectedItem is null)
        {
            return;
        }

        DocxStructureInventory inv = _services.InventoryReader.ReadInventory(_sourceDocxPath);
        DocxBlock? liveBlock = inv.MainBodyBlocks.FirstOrDefault(b => b.StructuralPath == SelectedItem.StructuralPath);
        string liveBlockHash = liveBlock?.TextHash ?? string.Empty;
        string? explicitEdit = _hasManualEditOnSelected || !SelectedItem.IsLowConfidence ? ManualDraftText : null;

        ReviewActionOutcome res = _services.ReviewApplyUseCase.ApproveItem(
            SelectedItem.Item,
            explicitEdit,
            "desktop-translator",
            _services.Hasher.ComputeSha256(_sourceDocxPath),
            liveBlockHash);

        SelectedItem.Item = res.Item;
        UpdatePreviewTexts();
        ActionFeedback = res.Message;

        if (res.AuditEvent is not null)
        {
            PersistedAuditRecords.Add(res.AuditEvent);
            AuditEvents.Insert(0, $"[{res.AuditEvent.TimeUtc:HH:mm:ss}] {res.AuditEvent.Action} patch={res.AuditEvent.EntityId.ToString()[..8]}");
        }

        PersistCurrentState();
    }

    private void ExecuteReopenSelected()
    {
        if (SelectedItem is null)
        {
            return;
        }

        ReviewActionOutcome res = _services.ReviewApplyUseCase.ReopenItem(
            SelectedItem.Item,
            "desktop-translator",
            "Reopened for wording adjustment");

        SelectedItem.Item = res.Item;
        ActionFeedback = res.Message;

        if (res.AuditEvent is not null)
        {
            PersistedAuditRecords.Add(res.AuditEvent);
            AuditEvents.Insert(0, $"[{res.AuditEvent.TimeUtc:HH:mm:ss}] {res.AuditEvent.Action} voided={res.AuditEvent.EntityId.ToString()[..8]}");
        }

        PersistCurrentState();
    }

    private void ExecuteSimulateStale()
    {
        if (SelectedItem is null)
        {
            return;
        }

        ReviewActionOutcome res = _services.ReviewApplyUseCase.ValidateFreshness(
            SelectedItem.Item,
            "simulated-upstream-hash-drift",
            "simulated-target-hash-drift",
            "system-watch");

        SelectedItem.Item = res.Item;
        ActionFeedback = res.Message;

        if (res.AuditEvent is not null)
        {
            PersistedAuditRecords.Add(res.AuditEvent);
            AuditEvents.Insert(0, $"[{res.AuditEvent.TimeUtc:HH:mm:ss}] {res.AuditEvent.Action}");
        }

        PersistCurrentState();
    }

    public ReviewApplyExecutionResult ApplyDraft(OutputMode mode, string outputDocxPath)
    {
        var items = ReviewItems.Select(r => r.Item).ToArray();
        ReviewApplyExecutionResult res = _services.ReviewApplyUseCase.ApplyApprovedDrafts(new ApplyReviewDraftsRequest(
            _projectId,
            _sourceDocxPath,
            outputDocxPath,
            mode,
            items,
            "DeltaCAT-Desktop"));

        for (int i = 0; i < ReviewItems.Count && i < res.UpdatedItems.Count; i++)
        {
            ReviewItems[i].Item = res.UpdatedItems[i];
        }

        foreach (AuditEventRecord ev in res.AuditEvents)
        {
            PersistedAuditRecords.Add(ev);
            AuditEvents.Insert(0, $"[{ev.TimeUtc:HH:mm:ss}] {ev.Action} -> {Path.GetFileName(outputDocxPath)}");
        }

        ActionFeedback = res.ExportResult.Succeeded
            ? $"Published {mode} draft cleanly to {outputDocxPath} (new SDK errors: {res.ExportResult.ValidationNewErrorCount})."
            : $"Draft blocked: {string.Join("; ", res.ExportResult.Errors)}";

        PersistCurrentState();
        return res;
    }

    private void PersistCurrentState()
    {
        if (string.IsNullOrWhiteSpace(_workspaceDir) || !Directory.Exists(_workspaceDir))
        {
            return;
        }

        _services.ProjectRepository.SaveReviewState(
            _projectId,
            ReviewItems.Select(r => r.Item),
            PersistedAuditRecords);
    }

    public void ExportAuditJson(string outputJsonPath)
    {
        string fullOut = Path.GetFullPath(outputJsonPath);
        Directory.CreateDirectory(Path.GetDirectoryName(fullOut)!);
        var dbAudits = File.Exists(Path.Combine(_workspaceDir, "deltacat.db"))
            ? _services.ProjectRepository.GetAuditEvents(_projectId)
            : PersistedAuditRecords;

        File.WriteAllText(fullOut, JsonSerializer.Serialize(new
        {
            projectId = _projectId,
            sourceDocxPath = _sourceDocxPath,
            reviewItems = ReviewItems.Select(r => r.Item).ToArray(),
            sqliteAuditEventCount = dbAudits.Count,
            auditEvents = dbAudits
        }, JsonOpts));
    }
}
