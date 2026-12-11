using System.Collections.ObjectModel;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DeltaCAT.Application;
using DeltaCAT.Domain;

namespace DeltaCAT.Desktop.ViewModels;

public sealed class ImageReviewItemViewModel : ViewModelBase
{
    private ImageReviewItem _item;
    private ImageSource? _beforeThumbnail;
    private ImageSource? _afterThumbnail;

    public ImageReviewItemViewModel(ImageReviewItem item)
    {
        _item = item;
        _beforeThumbnail = DecodeThumbnail(item.BeforePreview.PreviewBytes);
        _afterThumbnail = DecodeThumbnail(item.AfterPreview?.PreviewBytes);
    }

    public ImageReviewItem Item
    {
        get => _item;
        set
        {
            if (SetProperty(ref _item, value))
            {
                _beforeThumbnail = DecodeThumbnail(value.BeforePreview.PreviewBytes);
                _afterThumbnail = DecodeThumbnail(value.AfterPreview?.PreviewBytes);

                OnPropertyChanged(nameof(Disposition));
                OnPropertyChanged(nameof(DispositionBadge));
                OnPropertyChanged(nameof(RelationshipShortSummary));
                OnPropertyChanged(nameof(RelationshipGraphSummary));
                OnPropertyChanged(nameof(IsSharedResource));
                OnPropertyChanged(nameof(SharedSiblingOccurrences));
                OnPropertyChanged(nameof(SharedSiblingsDisplay));
                OnPropertyChanged(nameof(IsBlocked));
                OnPropertyChanged(nameof(IsSupported));
                OnPropertyChanged(nameof(BlockReasons));
                OnPropertyChanged(nameof(HasBlockReasons));
                OnPropertyChanged(nameof(BeforePreview));
                OnPropertyChanged(nameof(AfterPreview));
                OnPropertyChanged(nameof(HasAfterPreview));
                OnPropertyChanged(nameof(BeforeThumbnail));
                OnPropertyChanged(nameof(AfterThumbnail));
                OnPropertyChanged(nameof(CopyOnWriteSummary));
                OnPropertyChanged(nameof(StagedReplacementPath));
                OnPropertyChanged(nameof(LastApplyMessage));
                OnPropertyChanged(nameof(RevisionNo));
            }
        }
    }

    public Guid Id => _item.Id;
    public string PartUri => _item.PartUri;
    public string DrawingPath => _item.DrawingPath;
    public string? ContainingBlockPath => _item.ContainingBlockPath;
    public uint DocPrId => _item.DocPrId;
    public string? DocPrName => _item.DocPrName;
    public ImageObjectKind ObjectKind => _item.ObjectKind;
    public DrawingPlacementKind Placement => _item.Placement;
    public string? EmbedRelationshipId => _item.EmbedRelationshipId;
    public string? LinkRelationshipId => _item.LinkRelationshipId;
    public string? TargetMediaPartUri => _item.TargetMediaPartUri;
    public string? MediaSha256 => _item.MediaSha256;
    public int MediaReferenceCount => _item.MediaReferenceCount;
    public bool IsSharedResource => _item.IsSharedResource;
    public IReadOnlyList<string> SharedSiblingOccurrences => _item.SharedSiblingOccurrences;
    public string RelationshipGraphSummary => _item.RelationshipGraphSummary;
    public bool IsSupported => _item.IsSupported;
    public bool IsBlocked => _item.IsBlocked;
    public bool HasBlockReasons => _item.BlockReasons.Count > 0;
    public IReadOnlyList<ImageBlockDetail> BlockReasons => _item.BlockReasons;
    public ImageReviewDisposition Disposition => _item.Disposition;
    public string DispositionBadge => _item.Disposition.ToString();
    public int RevisionNo => _item.RevisionNo;
    public string? StagedReplacementPath => _item.StagedReplacementPath;
    public ImagePreviewMetadata BeforePreview => _item.BeforePreview;
    public ImagePreviewMetadata? AfterPreview => _item.AfterPreview;
    public bool HasAfterPreview => _item.AfterPreview is not null;
    public ImageSource? BeforeThumbnail => _beforeThumbnail;
    public ImageSource? AfterThumbnail => _afterThumbnail;
    public string? LastApplyMessage => _item.LastApplyMessage;

    public string DisplayTitle =>
        _item.DocPrId > 0
            ? $"{_item.DocPrName ?? _item.ObjectKind.ToString()} (docPr #{_item.DocPrId})"
            : $"{_item.DocPrName ?? _item.ObjectKind.ToString()} ({_item.ObjectKind})";

    public string LocationDisplay =>
        string.IsNullOrWhiteSpace(_item.ContainingBlockPath)
            ? $"{_item.PartUri} • {_item.DrawingPath}"
            : $"{_item.PartUri} • {_item.ContainingBlockPath} → {_item.DrawingPath}";

    public string RelationshipShortSummary
    {
        get
        {
            if (_item.IsBlocked)
            {
                string codes = string.Join(", ", _item.BlockReasons.Select(b => b.ReasonCode));
                return $"BLOCKED: {codes}";
            }

            string rel = _item.EmbedRelationshipId ?? _item.LinkRelationshipId ?? "none";
            string target = _item.TargetMediaPartUri ?? "(none)";
            return _item.IsSharedResource
                ? $"{rel} → {target} (SHARED ×{_item.MediaReferenceCount})"
                : $"{rel} → {target} (unique)";
        }
    }

    public string SharedSiblingsDisplay =>
        _item.SharedSiblingOccurrences.Count > 0
            ? string.Join(Environment.NewLine, _item.SharedSiblingOccurrences)
            : "None (unique media resource)";

    public string CopyOnWriteSummary =>
        _item.AfterPreview?.CopyOnWriteNote
        ?? _item.BeforePreview.CopyOnWriteNote
        ?? string.Empty;

    public string MediaSha256Short =>
        string.IsNullOrWhiteSpace(_item.MediaSha256)
            ? "N/A"
            : (_item.MediaSha256.Length >= 16 ? _item.MediaSha256[..16] + "..." : _item.MediaSha256);

    private static ImageSource? DecodeThumbnail(byte[]? bytes)
    {
        if (bytes is null || bytes.Length == 0)
        {
            return null;
        }

        try
        {
            using var ms = new MemoryStream(bytes, writable: false);
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.StreamSource = ms;
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch
        {
            return null;
        }
    }
}

public sealed class ImageRelationshipNodeViewModel
{
    public ImageRelationshipNodeViewModel(ImageRelationshipNode node)
    {
        MediaPartUri = node.MediaPartUri;
        ContentType = node.ContentType;
        Sha256 = node.Sha256;
        ShortSha256 = node.Sha256.Length >= 16 ? node.Sha256[..16] + "..." : node.Sha256;
        ByteSize = node.ByteSize;
        ReferenceCount = node.ReferenceCount;
        IsShared = node.IsShared;
        RelationshipIdsText = node.RelationshipIds.Count > 0 ? string.Join(", ", node.RelationshipIds) : "none";
        ReferencingNamesText = node.ReferencingNames.Count > 0 ? string.Join(", ", node.ReferencingNames) : "(unreferenced)";
        BadgeText = node.IsShared ? $"SHARED ×{node.ReferenceCount}" : $"×{node.ReferenceCount}";
    }

    public string MediaPartUri { get; }
    public string ContentType { get; }
    public string Sha256 { get; }
    public string ShortSha256 { get; }
    public long ByteSize { get; }
    public int ReferenceCount { get; }
    public bool IsShared { get; }
    public string RelationshipIdsText { get; }
    public string ReferencingNamesText { get; }
    public string BadgeText { get; }
}

public sealed class ImageReviewViewModel : ViewModelBase
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly ImageReviewAndReplaceUseCase _useCase;
    private readonly IFileHasher _hasher;

    private Guid _projectId = Guid.NewGuid();
    private string _sourceDocxPath = string.Empty;
    private string _sourceDocxSha256 = string.Empty;
    private ImageReviewItemViewModel? _selectedItem;
    private string _stagedReplacementPath = string.Empty;
    private bool _preserveExtent = true;
    private bool _preserveCrop = true;
    private string _summaryStripText = "No DOCX image inventory loaded.";
    private string _actionFeedback = "Load a DOCX to inspect image locations, shared-reference relationships, block reasons, and copy-on-write replacement previews.";
    private string _defaultBrowseDirectory = string.Empty;

    public ImageReviewViewModel(ImageReviewAndReplaceUseCase useCase, IFileHasher hasher)
    {
        _useCase = useCase ?? throw new ArgumentNullException(nameof(useCase));
        _hasher = hasher ?? throw new ArgumentNullException(nameof(hasher));

        ImageItems = [];
        RelationshipGraphNodes = [];
        AuditEvents = [];
        PersistedAuditRecords = [];

        StageReplacementCommand = new RelayCommand(
            _ => StageReplacementImage(StagedReplacementPath),
            _ => SelectedItem is not null && !string.IsNullOrWhiteSpace(StagedReplacementPath));

        ConfirmSelectedCommand = new RelayCommand(
            _ => ExecuteConfirmSelected(),
            _ => SelectedItem is not null && SelectedItem.IsSupported && SelectedItem.HasAfterPreview);

        ReopenSelectedCommand = new RelayCommand(
            _ => ExecuteReopenSelected(),
            _ => SelectedItem is not null && SelectedItem.IsSupported);

        SimulateStaleCommand = new RelayCommand(
            _ => ExecuteSimulateStale(),
            _ => SelectedItem is not null && SelectedItem.Disposition == ImageReviewDisposition.Confirmed);
    }

    public ObservableCollection<ImageReviewItemViewModel> ImageItems { get; }
    public ObservableCollection<ImageRelationshipNodeViewModel> RelationshipGraphNodes { get; }
    public ObservableCollection<string> AuditEvents { get; }
    public List<AuditEventRecord> PersistedAuditRecords { get; }

    public RelayCommand StageReplacementCommand { get; }
    public RelayCommand ConfirmSelectedCommand { get; }
    public RelayCommand ReopenSelectedCommand { get; }
    public RelayCommand SimulateStaleCommand { get; }

    public string SourceDocxPath
    {
        get => _sourceDocxPath;
        private set => SetProperty(ref _sourceDocxPath, value);
    }

    public string SourceDocxSha256
    {
        get => _sourceDocxSha256;
        private set => SetProperty(ref _sourceDocxSha256, value);
    }

    public string DefaultBrowseDirectory
    {
        get => _defaultBrowseDirectory;
        private set => SetProperty(ref _defaultBrowseDirectory, value);
    }

    public ImageReviewItemViewModel? SelectedItem
    {
        get => _selectedItem;
        set
        {
            if (SetProperty(ref _selectedItem, value))
            {
                _stagedReplacementPath = value?.StagedReplacementPath ?? string.Empty;
                OnPropertyChanged(nameof(StagedReplacementPath));
                RaiseCommandStates();
            }
        }
    }

    public string StagedReplacementPath
    {
        get => _stagedReplacementPath;
        set
        {
            if (SetProperty(ref _stagedReplacementPath, value))
            {
                StageReplacementCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public bool PreserveExtent
    {
        get => _preserveExtent;
        set => SetProperty(ref _preserveExtent, value);
    }

    public bool PreserveCrop
    {
        get => _preserveCrop;
        set => SetProperty(ref _preserveCrop, value);
    }

    public string SummaryStripText
    {
        get => _summaryStripText;
        private set => SetProperty(ref _summaryStripText, value);
    }

    public string ActionFeedback
    {
        get => _actionFeedback;
        private set => SetProperty(ref _actionFeedback, value);
    }

    public void LoadDocument(string sourceDocxPath, Guid? projectId = null)
    {
        _projectId = projectId ?? Guid.NewGuid();
        ImageItems.Clear();
        RelationshipGraphNodes.Clear();
        AuditEvents.Clear();
        PersistedAuditRecords.Clear();

        ImageInventoryReviewSession session = _useCase.LoadInventoryForReview(_projectId, sourceDocxPath);
        SourceDocxPath = session.SourceDocxPath;
        SourceDocxSha256 = session.SourceDocxSha256;
        DefaultBrowseDirectory = Path.GetDirectoryName(session.SourceDocxPath) ?? string.Empty;

        foreach (ImageReviewItem item in session.Items)
        {
            ImageItems.Add(new ImageReviewItemViewModel(item));
        }

        RefreshRelationshipGraph(session.RelationshipGraph);

        var loadAudit = new AuditEventRecord(
            Guid.NewGuid(),
            _projectId,
            _projectId,
            "IMAGE_INVENTORY_LOADED",
            "desktop-translator",
            DateTimeOffset.UtcNow,
            null,
            session.SourceDocxSha256);
        PersistedAuditRecords.Add(loadAudit);
        AuditEvents.Insert(0, $"[{loadAudit.TimeUtc:HH:mm:ss}] IMAGE_INVENTORY_LOADED total={session.Items.Count} supported={session.SupportedCount} blocked={session.BlockedCount}");

        SelectedItem = ImageItems.FirstOrDefault();
        UpdateSummaryStrip();
        ActionFeedback = $"Loaded {session.Items.Count} image item(s): {session.SupportedCount} supported, {session.BlockedCount} blocked, {session.SharedMediaPartCount} shared media part(s).";
    }

    public void LoadDemoScenario(string s07Dir)
    {
        string fullDir = Path.GetFullPath(s07Dir);
        string oldEn = Path.Combine(fullDir, "old_en.docx");
        LoadDocument(oldEn);

        string bluePng = Path.Combine(fullDir, "replacement-blue.png");
        if (File.Exists(bluePng) && ImageItems.FirstOrDefault(i => i.IsSupported) is { } firstSupported)
        {
            SelectedItem = firstSupported;
            StageReplacementImage(bluePng);
        }
    }

    public bool StageReplacementImage(string replacementImagePath)
    {
        if (SelectedItem is null)
        {
            return false;
        }

        ImageReviewActionOutcome res = _useCase.StageReplacement(
            SelectedItem.Item,
            replacementImagePath,
            "desktop-translator",
            PreserveExtent,
            PreserveCrop);

        SelectedItem.Item = res.Item;
        if (res.Succeeded)
        {
            _stagedReplacementPath = res.Item.StagedReplacementPath ?? string.Empty;
            OnPropertyChanged(nameof(StagedReplacementPath));
        }

        if (res.AuditEvent is not null)
        {
            PersistedAuditRecords.Add(res.AuditEvent);
            AuditEvents.Insert(0, $"[{res.AuditEvent.TimeUtc:HH:mm:ss}] {res.AuditEvent.Action} target={SelectedItem.DocPrName ?? SelectedItem.DrawingPath}");
        }

        ActionFeedback = res.Message;
        UpdateSummaryStrip();
        RaiseCommandStates();
        return res.Succeeded;
    }

    public bool ExecuteConfirmSelected()
    {
        if (SelectedItem is null)
        {
            return false;
        }

        ImageInventoryReviewSession liveSession = _useCase.LoadInventoryForReview(_projectId, SourceDocxPath);
        ImageReviewItem? liveItem = liveSession.Items.FirstOrDefault(i =>
            string.Equals(i.DrawingPath, SelectedItem.DrawingPath, StringComparison.Ordinal) &&
            i.DocPrId == SelectedItem.DocPrId);

        ImageReviewActionOutcome res = _useCase.ConfirmReplacement(
            SelectedItem.Item,
            "desktop-translator",
            liveSession.SourceDocxSha256,
            liveItem?.MediaSha256);

        SelectedItem.Item = res.Item;
        if (res.AuditEvent is not null)
        {
            PersistedAuditRecords.Add(res.AuditEvent);
            AuditEvents.Insert(0, $"[{res.AuditEvent.TimeUtc:HH:mm:ss}] {res.AuditEvent.Action} target={SelectedItem.DocPrName ?? SelectedItem.DrawingPath} rev#{res.Item.RevisionNo}");
        }

        ActionFeedback = res.Message;
        UpdateSummaryStrip();
        RaiseCommandStates();
        return res.Succeeded;
    }

    public bool ExecuteReopenSelected()
    {
        if (SelectedItem is null)
        {
            return false;
        }

        ImageReviewActionOutcome res = _useCase.ReopenItem(
            SelectedItem.Item,
            "desktop-translator",
            "Reopened for image replacement re-verification");

        SelectedItem.Item = res.Item;
        if (res.AuditEvent is not null)
        {
            PersistedAuditRecords.Add(res.AuditEvent);
            AuditEvents.Insert(0, $"[{res.AuditEvent.TimeUtc:HH:mm:ss}] {res.AuditEvent.Action} target={SelectedItem.DocPrName ?? SelectedItem.DrawingPath}");
        }

        ActionFeedback = res.Message;
        UpdateSummaryStrip();
        RaiseCommandStates();
        return res.Succeeded;
    }

    public bool ExecuteSimulateStale()
    {
        if (SelectedItem is null)
        {
            return false;
        }

        ImageReviewActionOutcome res = _useCase.ValidateFreshness(
            SelectedItem.Item,
            "simulated-source-hash-drift",
            "simulated-media-hash-drift",
            "system-watch");

        SelectedItem.Item = res.Item;
        if (res.AuditEvent is not null)
        {
            PersistedAuditRecords.Add(res.AuditEvent);
            AuditEvents.Insert(0, $"[{res.AuditEvent.TimeUtc:HH:mm:ss}] {res.AuditEvent.Action} target={SelectedItem.DocPrName ?? SelectedItem.DrawingPath}");
        }

        ActionFeedback = res.Message;
        UpdateSummaryStrip();
        RaiseCommandStates();
        return res.Succeeded;
    }

    public ImageReplaceExecutionResult ApplyConfirmedReplacements(string outputDocxPath)
    {
        var items = ImageItems.Select(i => i.Item).ToArray();
        ImageReplaceExecutionResult res = _useCase.ApplyConfirmedReplacements(new ApplyImageReplacementsRequest(
            _projectId,
            SourceDocxPath,
            outputDocxPath,
            items,
            "DeltaCAT-Desktop"));

        for (int i = 0; i < ImageItems.Count && i < res.UpdatedItems.Count; i++)
        {
            ImageItems[i].Item = res.UpdatedItems[i];
        }

        foreach (AuditEventRecord ev in res.AuditEvents)
        {
            PersistedAuditRecords.Add(ev);
            AuditEvents.Insert(0, $"[{ev.TimeUtc:HH:mm:ss}] {ev.Action} -> {Path.GetFileName(outputDocxPath)}");
        }

        if (res.OutputSession is not null)
        {
            RefreshRelationshipGraph(res.OutputSession.RelationshipGraph);
        }

        ActionFeedback = res.PatchResult.Succeeded
            ? $"Applied {res.PatchResult.ReplacedImageCount} confirmed image replacement(s) cleanly to {outputDocxPath} (new parts: {string.Join(", ", res.PatchResult.CreatedMediaPartUris)}; new SDK errors: {res.PatchResult.NewSdkErrors.Count})."
            : $"Image replacement blocked: {string.Join("; ", res.PatchResult.Errors)}";

        UpdateSummaryStrip();
        RaiseCommandStates();
        return res;
    }

    public void ExportAuditJson(string outputJsonPath)
    {
        string fullOut = Path.GetFullPath(outputJsonPath);
        Directory.CreateDirectory(Path.GetDirectoryName(fullOut)!);

        File.WriteAllText(fullOut, JsonSerializer.Serialize(new
        {
            projectId = _projectId,
            sourceDocxPath = SourceDocxPath,
            sourceDocxSha256 = SourceDocxSha256,
            summary = SummaryStripText,
            imageItems = ImageItems.Select(i => i.Item).ToArray(),
            relationshipGraph = RelationshipGraphNodes.ToArray(),
            auditEvents = PersistedAuditRecords
        }, JsonOpts));
    }

    private void RefreshRelationshipGraph(IReadOnlyList<ImageRelationshipNode> nodes)
    {
        RelationshipGraphNodes.Clear();
        foreach (ImageRelationshipNode n in nodes)
        {
            RelationshipGraphNodes.Add(new ImageRelationshipNodeViewModel(n));
        }
    }

    private void UpdateSummaryStrip()
    {
        int total = ImageItems.Count;
        int supported = ImageItems.Count(i => i.IsSupported);
        int blocked = ImageItems.Count(i => i.IsBlocked);
        int confirmed = ImageItems.Count(i => i.Disposition == ImageReviewDisposition.Confirmed);
        int applied = ImageItems.Count(i => i.Disposition == ImageReviewDisposition.Applied);
        SummaryStripText = $"Images: {total}  •  Supported: {supported}  •  Blocked: {blocked}  •  Confirmed: {confirmed}  •  Applied: {applied}";
    }

    private void RaiseCommandStates()
    {
        StageReplacementCommand.RaiseCanExecuteChanged();
        ConfirmSelectedCommand.RaiseCanExecuteChanged();
        ReopenSelectedCommand.RaiseCanExecuteChanged();
        SimulateStaleCommand.RaiseCanExecuteChanged();
    }
}
