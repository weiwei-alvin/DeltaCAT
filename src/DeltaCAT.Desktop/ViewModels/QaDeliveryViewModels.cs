using System.Collections.ObjectModel;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using DeltaCAT.Application;
using DeltaCAT.Desktop.Services;
using DeltaCAT.Domain;
using DeltaCAT.Infrastructure;

namespace DeltaCAT.Desktop.ViewModels;

public sealed class QaFindingRowViewModel : ViewModelBase
{
    private QaFindingItem _item;

    public QaFindingRowViewModel(QaFindingItem item)
    {
        _item = item;
    }

    public QaFindingItem Item
    {
        get => _item;
        set
        {
            if (SetProperty(ref _item, value))
            {
                OnPropertyChanged(nameof(Disposition));
                OnPropertyChanged(nameof(DispositionBadge));
                OnPropertyChanged(nameof(IsUnresolvedBlocker));
                OnPropertyChanged(nameof(ResolutionNote));
                OnPropertyChanged(nameof(ResolvedByDisplay));
            }
        }
    }

    public Guid Id => _item.Id;
    public QaCategory Category => _item.Category;
    public string CategoryBadge => _item.Category.ToString();
    public QaFindingSeverity Severity => _item.Severity;
    public string SeverityBadge => _item.Severity.ToString();
    public QaFindingDisposition Disposition => _item.Disposition;
    public string DispositionBadge => _item.Disposition.ToString();
    public bool IsUnresolvedBlocker => _item.IsUnresolvedBlocker;
    public string Title => _item.Title;
    public string Detail => _item.Detail;
    public string StructuralPath => _item.StructuralPath;
    public string PartUri => _item.PartUri ?? "/word/document.xml";
    public string BlockReasonDisplay => _item.BlockReason == BlockReason.None ? "None" : _item.BlockReason.ToString();
    public string ResolutionNote => _item.ResolutionNote ?? string.Empty;
    public string ResolvedByDisplay => string.IsNullOrWhiteSpace(_item.ResolvedBy)
        ? "(unresolved)"
        : $"{_item.ResolvedBy} @ {_item.ResolvedAtUtc:yyyy-MM-dd HH:mm:ss}Z";
}

public sealed class QaCategorySummaryRowViewModel
{
    public QaCategorySummaryRowViewModel(QaCategorySummary s)
    {
        Category = s.Category.ToString();
        TotalCount = s.TotalCount;
        BlockingOpenCount = s.BlockingOpenCount;
        WarningOpenCount = s.WarningOpenCount;
        ResolvedOrWaivedCount = s.ResolvedOrWaivedCount;
    }

    public string Category { get; }
    public int TotalCount { get; }
    public int BlockingOpenCount { get; }
    public int WarningOpenCount { get; }
    public int ResolvedOrWaivedCount { get; }
    public string SummaryText => $"{Category}: {TotalCount} ({BlockingOpenCount} block / {WarningOpenCount} warn / {ResolvedOrWaivedCount} ok)";
}

public sealed class BundleArtifactRowViewModel
{
    public BundleArtifactRowViewModel(DeliveryBundleArtifact artifact)
    {
        Kind = artifact.Kind.ToString();
        RelativePath = artifact.RelativePath;
        FullPath = artifact.FullPath;
        Sha256 = artifact.Sha256;
        Sha256Short = artifact.Sha256.Length >= 16 ? artifact.Sha256[..16] + "..." : artifact.Sha256;
        ByteSizeDisplay = artifact.ByteSize >= 1024
            ? $"{artifact.ByteSize / 1024.0:F1} KB"
            : $"{artifact.ByteSize} B";
    }

    public string Kind { get; }
    public string RelativePath { get; }
    public string FullPath { get; }
    public string Sha256 { get; }
    public string Sha256Short { get; }
    public string ByteSizeDisplay { get; }
}

public sealed class QaDeliveryViewModel : ViewModelBase
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly DesktopServices _services;

    private Guid _projectId = Guid.NewGuid();
    private string _batchName = "2026-Annual-Report-Delivery";
    private string _workspaceDir = string.Empty;
    private string _sourceDocxPath = string.Empty;
    private OutputMode _outputMode = OutputMode.TrackRevisions;
    private PatchPlan? _stagedPatchPlan;
    private List<TextReviewItem> _textItems = [];
    private List<NumericTableReviewItem> _numericItems = [];
    private List<TermEntry> _terms = [];
    private ImageInventoryReviewSession? _imageSession;

    private QaAggregateReport? _currentQaReport;
    private DeliveryBundleManifest? _currentManifest;
    private DeliverySnapshotRecord? _currentSnapshot;
    private WordVerificationTraceRecord? _currentWordTrace;

    private QaFindingRowViewModel? _selectedFinding;
    private string _selectedCategoryFilter = "All";
    private bool _showUnresolvedOnly;
    private string _resolutionNoteInput = "Verified in desktop QA & Windows Word layout inspection.";
    private string _summaryStripText = "No QA session loaded.";
    private string _gateStatusBannerTitle = "QA DASHBOARD NOT LOADED";
    private string _gateStatusBannerDetail = "Load a project or demo scenario to inspect itemized QA across all stages.";
    private bool _isPublishBlocked = true;
    private bool _isPublished;
    private string _bundleDirectoryDisplay = "(not published yet)";
    private string _wordTraceSummaryText = "No Windows Word COM verification trace linked yet.";
    private string _actionFeedback = "Inspect itemized QA findings across text, numeric, terminology, image, structure, revision, and layout.";

    public QaDeliveryViewModel(DesktopServices services)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));

        AllFindings = [];
        FilteredFindings = [];
        CategorySummaries = [];
        BundleArtifacts = [];
        AuditEvents = [];
        PersistedAuditRecords = [];
        AvailableCategoryFilters = ["All", .. Enum.GetNames<QaCategory>()];

        ResolveSelectedCommand = new RelayCommand(
            _ => ExecuteResolveSelected(QaFindingDisposition.Resolved),
            _ => SelectedFinding is not null && SelectedFinding.Disposition != QaFindingDisposition.Resolved);
        WaiveSelectedCommand = new RelayCommand(
            _ => ExecuteResolveSelected(QaFindingDisposition.Waived),
            _ => SelectedFinding is not null && SelectedFinding.Disposition != QaFindingDisposition.Waived);
        ResolveAllBlockersCommand = new RelayCommand(
            _ => ResolveAllBlockers(ResolutionNoteInput, "DeltaCAT-Desktop"),
            _ => _currentQaReport is { BlockingOpenCount: > 0 });
    }

    public ObservableCollection<QaFindingRowViewModel> AllFindings { get; }
    public ObservableCollection<QaFindingRowViewModel> FilteredFindings { get; }
    public ObservableCollection<QaCategorySummaryRowViewModel> CategorySummaries { get; }
    public ObservableCollection<BundleArtifactRowViewModel> BundleArtifacts { get; }
    public ObservableCollection<string> AuditEvents { get; }
    public List<AuditEventRecord> PersistedAuditRecords { get; }
    public IReadOnlyList<string> AvailableCategoryFilters { get; }

    public RelayCommand ResolveSelectedCommand { get; }
    public RelayCommand WaiveSelectedCommand { get; }
    public RelayCommand ResolveAllBlockersCommand { get; }

    public QaAggregateReport? CurrentQaReport => _currentQaReport;
    public DeliveryBundleManifest? CurrentManifest => _currentManifest;
    public DeliverySnapshotRecord? CurrentSnapshot => _currentSnapshot;
    public WordVerificationTraceRecord? CurrentWordTrace => _currentWordTrace;

    public QaFindingRowViewModel? SelectedFinding
    {
        get => _selectedFinding;
        set
        {
            if (SetProperty(ref _selectedFinding, value))
            {
                if (!string.IsNullOrWhiteSpace(value?.ResolutionNote))
                {
                    ResolutionNoteInput = value.ResolutionNote;
                }
                ResolveSelectedCommand.RaiseCanExecuteChanged();
                WaiveSelectedCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public string SelectedCategoryFilter
    {
        get => _selectedCategoryFilter;
        set
        {
            if (SetProperty(ref _selectedCategoryFilter, value))
            {
                ApplyFilter();
            }
        }
    }

    public bool ShowUnresolvedOnly
    {
        get => _showUnresolvedOnly;
        set
        {
            if (SetProperty(ref _showUnresolvedOnly, value))
            {
                ApplyFilter();
            }
        }
    }

    public string ResolutionNoteInput { get => _resolutionNoteInput; set => SetProperty(ref _resolutionNoteInput, value); }
    public string SummaryStripText { get => _summaryStripText; private set => SetProperty(ref _summaryStripText, value); }
    public string GateStatusBannerTitle { get => _gateStatusBannerTitle; private set => SetProperty(ref _gateStatusBannerTitle, value); }
    public string GateStatusBannerDetail { get => _gateStatusBannerDetail; private set => SetProperty(ref _gateStatusBannerDetail, value); }
    public bool IsPublishBlocked { get => _isPublishBlocked; private set => SetProperty(ref _isPublishBlocked, value); }
    public bool IsPublished { get => _isPublished; private set => SetProperty(ref _isPublished, value); }
    public string BundleDirectoryDisplay { get => _bundleDirectoryDisplay; private set => SetProperty(ref _bundleDirectoryDisplay, value); }
    public string WordTraceSummaryText { get => _wordTraceSummaryText; private set => SetProperty(ref _wordTraceSummaryText, value); }
    public string ActionFeedback { get => _actionFeedback; private set => SetProperty(ref _actionFeedback, value); }

    public void LoadDemoScenario(string fixtureDir, string workspaceDir)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fixtureDir);
        ArgumentException.ThrowIfNullOrWhiteSpace(workspaceDir);

        AllFindings.Clear();
        FilteredFindings.Clear();
        CategorySummaries.Clear();
        BundleArtifacts.Clear();
        AuditEvents.Clear();
        PersistedAuditRecords.Clear();
        _currentManifest = null;
        _currentSnapshot = null;
        _currentWordTrace = null;
        IsPublished = false;
        BundleDirectoryDisplay = "(not published yet)";
        WordTraceSummaryText = "No Windows Word COM verification trace linked yet.";

        string fullFixture = Path.GetFullPath(fixtureDir);
        _workspaceDir = Path.GetFullPath(workspaceDir);
        _sourceDocxPath = Path.Combine(fullFixture, "old_en.docx");
        string? newZhPath = File.Exists(Path.Combine(fullFixture, "new_zh.docx")) ? Path.Combine(fullFixture, "new_zh.docx") : null;
        string? oldZhPath = File.Exists(Path.Combine(fullFixture, "old_zh.docx")) ? Path.Combine(fullFixture, "old_zh.docx") : null;

        if (!File.Exists(_sourceDocxPath))
        {
            throw new FileNotFoundException($"Source fixture DOCX not found at '{_sourceDocxPath}'.");
        }

        _batchName = $"T17-Delivery-{Path.GetFileName(fullFixture)}";
        var docInputs = new List<DocumentInput> { new("old_en", _sourceDocxPath) };
        if (newZhPath is not null) docInputs.Add(new DocumentInput("new_zh", newZhPath));
        if (oldZhPath is not null) docInputs.Add(new DocumentInput("old_zh", oldZhPath));

        ProjectCreationResult created = _services.ProjectCreator.Execute(new CreateProjectRequest(
            _workspaceDir,
            _batchName,
            docInputs));
        _projectId = created.Manifest?.ProjectId ?? Guid.NewGuid();

        DocxStructureInventory inv = _services.InventoryReader.ReadInventory(_sourceDocxPath);
        DocxTableInventoryReport tables = _services.TableReader.ReadTables(_sourceDocxPath);
        RevisionProjectionResult revProj = new OpenXmlRevisionProjector(new DocxSafetyInspector(), _services.Hasher).ProjectRevisions(_sourceDocxPath);
        _imageSession = _services.ImageReviewUseCase.LoadInventoryForReview(_projectId, _sourceDocxPath);

        _textItems = [];
        _numericItems = [];
        _terms = [];
        var patches = new List<ReplaceTextPatch>();
        var cellPatches = new List<ReplaceCellTextPatch>();

        if (newZhPath is not null && inv.MainBodyBlocks.Count >= 2 && tables.Tables.Count > 0)
        {
            // p0-009 style multi-stage fixture: text, numeric, table, terms, structure, revision, layout.
            var policy = NumericTableReviewViewModel.DefaultApprovedPolicy();
            NumericTableReviewSession numSession = _services.NumericTableReviewUseCase.LoadReviewSession(
                new LoadNumericTableReviewRequest(_projectId, Path.GetFileName(fullFixture), oldZhPath, newZhPath, _sourceDocxPath, policy));
            var (approvedSession, _, _, _) = _services.NumericTableReviewUseCase.ApproveAllExact(numSession, "DeltaCAT-Desktop");
            _numericItems = approvedSession.Items.ToList();

            DocxBlock p1 = inv.MainBodyBlocks[0];
            _textItems.Add(_services.ReviewApplyUseCase.ApproveItem(
                _services.ReviewApplyUseCase.CreateReviewItem(
                    _projectId, Guid.NewGuid(), ReviewOperationKind.Modify, p1.StructuralPath,
                    "年度標題更新", p1.Text, p1.Text.Replace("2025", "2026", StringComparison.Ordinal), 0.98, false),
                p1.Text.Replace("2025", "2026", StringComparison.Ordinal),
                "DeltaCAT-Desktop",
                _services.Hasher.ComputeSha256(_sourceDocxPath),
                p1.TextHash).Item);

            // Build non-overlapping tracked PatchPlan from approved prose & cell items on old_en.docx.
            var blockByPath = inv.MainBodyBlocks.ToDictionary(b => b.StructuralPath, b => b, StringComparer.Ordinal);
            var patchedCells = new HashSet<string>(StringComparer.Ordinal);
            foreach (NumericTableReviewItem item in _numericItems.Where(i => i.Disposition == NumericReviewDisposition.Approved))
            {
                if (item.CellLocator is not null && blockByPath.TryGetValue(item.TargetLocator!.StructuralPath, out DocxBlock? cBlk))
                {
                    if (patchedCells.Add(cBlk.StructuralPath) && !string.Equals(cBlk.Text, item.ApprovedTargetText, StringComparison.Ordinal))
                    {
                        cellPatches.Add(new ReplaceCellTextPatch(
                            item.ActivePatchId ?? Guid.NewGuid(),
                            item.CellLocator,
                            0,
                            cBlk.Text.Length,
                            cBlk.Text,
                            item.ApprovedTargetText));
                    }
                }
                else if (item.TargetLocator is not null && blockByPath.TryGetValue(item.TargetLocator.StructuralPath, out DocxBlock? pBlk))
                {
                    int s = item.TargetSpanStartUtf16 ?? 0;
                    int e = item.TargetSpanEndUtf16 ?? pBlk.Text.Length;
                    if (s >= 0 && e > s && e <= pBlk.Text.Length)
                    {
                        string originalSlice = pBlk.Text[s..e];
                        bool overlapsExisting = patches.Any(existing =>
                            string.Equals(existing.Locator.StructuralPath, pBlk.StructuralPath, StringComparison.Ordinal) &&
                            s < existing.EndUtf16 && existing.StartUtf16 < e);

                        if (!overlapsExisting && !string.Equals(originalSlice, item.ApprovedTargetText, StringComparison.Ordinal))
                        {
                            patches.Add(new ReplaceTextPatch(
                                item.ActivePatchId ?? Guid.NewGuid(),
                                new BlockLocator(pBlk.PartUri, pBlk.StructuralPath, pBlk.TextHash, pBlk.ContextHash),
                                s,
                                e,
                                originalSlice,
                                item.ApprovedTargetText));
                        }
                    }
                }
            }

            _terms =
            [
                _services.TermsUseCase.EvaluateTermCandidate(
                    _projectId, "合併營業收入", "consolidated operating revenue", "consolidated operating revenue",
                    p1.StructuralPath, "114年度合併營業收入為新台幣56億元。", TermProvenance.OldReport),
                _services.TermsUseCase.EvaluateTermCandidate(
                    _projectId, "營業毛利率", "gross profit margin", null,
                    inv.MainBodyBlocks[1].StructuralPath, "營業毛利率提升至13.0%。", TermProvenance.ClientGlossary),
                _services.TermsUseCase.EvaluateTermCandidate(
                    _projectId, "淨損", "net loss", "operating deficit",
                    tables.Tables[0].TableStructuralPath, "歸屬母公司淨損(1,500)千元。", TermProvenance.RegulatoryRef,
                    "FSC IFRS-TW", "2026.1", "2026-01-01")
            ];
        }
        else
        {
            // Fallback for single-document fixtures (e.g. s05).
            DocxBlock targetBlk = inv.MainBodyBlocks.Last();
            string updatedText = $"{targetBlk.Text} [QA Verified]";
            TextReviewItem approvedText = _services.ReviewApplyUseCase.ApproveItem(
                _services.ReviewApplyUseCase.CreateReviewItem(
                    _projectId, Guid.NewGuid(), ReviewOperationKind.Modify, targetBlk.StructuralPath,
                    "結尾段落校對更新", targetBlk.Text, updatedText, 0.96, false),
                updatedText,
                "DeltaCAT-Desktop",
                _services.Hasher.ComputeSha256(_sourceDocxPath),
                targetBlk.TextHash).Item;
            _textItems.Add(approvedText);

            patches.Add(new ReplaceTextPatch(
                approvedText.ActivePatchId ?? Guid.NewGuid(),
                new BlockLocator(targetBlk.PartUri, targetBlk.StructuralPath, targetBlk.TextHash, targetBlk.ContextHash),
                0,
                targetBlk.Text.Length,
                targetBlk.Text,
                updatedText));

            _terms =
            [
                _services.TermsUseCase.EvaluateTermCandidate(
                    _projectId, "股東會報告書", "Shareholders' Report", null,
                    targetBlk.StructuralPath, "致股東會報告書摘要。", TermProvenance.ClientGlossary)
            ];
        }

        _outputMode = OutputMode.TrackRevisions;
        _stagedPatchPlan = new PatchPlan(
            PlanId: Guid.NewGuid(),
            SourceDocxPath: _sourceDocxPath,
            OutputDocxPath: Path.Combine(_workspaceDir, "staged-placeholder.docx"),
            Mode: _outputMode,
            Patches: patches,
            RevisionAuthor: "DeltaCAT-T17",
            RevisionTimestampUtc: DateTimeOffset.UtcNow,
            ReplaceCellPatches: cellPatches);

        QaAggregateReport initialQa = _services.QaDeliveryUseCase.AggregateQaFindings(new AggregateQaRequest(
            ProjectId: _projectId,
            SourceDocxPath: _sourceDocxPath,
            TextReviewItems: _textItems,
            NumericReviewItems: _numericItems,
            Terms: _terms,
            ImageSession: _imageSession,
            StructureInventory: inv,
            TableInventory: tables,
            RevisionProjection: revProj,
            LayoutVerificationCompleted: false));

        ApplyQaReportToState(initialQa);
        PersistFindingsAndAudits(initialQa.Findings, []);
        ActionFeedback = $"Loaded T-17 QA Dashboard ({initialQa.Findings.Count} findings, {initialQa.BlockingOpenCount} unresolved blocker(s)).";
    }

    public ResolveQaFindingResult ResolveFinding(
        Guid findingId,
        QaFindingDisposition disposition,
        string resolutionNote,
        string actor = "DeltaCAT-Desktop")
    {
        if (_currentQaReport is null)
        {
            throw new InvalidOperationException("No QA report is loaded.");
        }

        ResolveQaFindingResult res = _services.QaDeliveryUseCase.ResolveFinding(
            _currentQaReport,
            findingId,
            disposition,
            resolutionNote,
            actor);

        if (res.Succeeded)
        {
            ApplyQaReportToState(res.Report);
            if (res.AuditEvent is not null)
            {
                RecordAudit(res.AuditEvent);
                PersistFindingsAndAudits(res.Report.Findings, [res.AuditEvent]);
            }
        }

        ActionFeedback = res.Message;
        return res;
    }

    public int ResolveAllBlockers(string note, string actor = "DeltaCAT-Desktop")
    {
        if (_currentQaReport is null)
        {
            return 0;
        }

        string effectiveNote = string.IsNullOrWhiteSpace(note)
            ? "Reviewed and verified in T-17 QA Dashboard."
            : note.Trim();

        QaAggregateReport current = _currentQaReport;
        var audits = new List<AuditEventRecord>();
        int count = 0;

        foreach (QaFindingItem item in _currentQaReport.Findings.Where(f => f.IsUnresolvedBlocker).ToList())
        {
            ResolveQaFindingResult res = _services.QaDeliveryUseCase.ResolveFinding(
                current,
                item.Id,
                item.Disposition == QaFindingDisposition.Blocked ? QaFindingDisposition.Waived : QaFindingDisposition.Resolved,
                effectiveNote,
                actor);
            if (res.Succeeded)
            {
                current = res.Report;
                count++;
                if (res.AuditEvent is not null)
                {
                    audits.Add(res.AuditEvent);
                }
            }
        }

        ApplyQaReportToState(current);
        foreach (AuditEventRecord ev in audits)
        {
            RecordAudit(ev);
        }
        PersistFindingsAndAudits(current.Findings, audits);
        ActionFeedback = $"Resolved {count} blocking QA finding(s). {current.Summary}";
        return count;
    }

    public PublishDeliveryBundleResult PublishDeliveryBundle(
        string bundleDirectory,
        bool allowDraftWhenBlocked = false,
        BundleFaultInjectionKind faultInjection = BundleFaultInjectionKind.None)
    {
        if (_currentQaReport is null)
        {
            throw new InvalidOperationException("No QA report is loaded.");
        }

        PublishDeliveryBundleResult res = _services.QaDeliveryUseCase.PublishDeliveryBundle(
            new PublishDeliveryBundleRequest(
                ProjectId: _projectId,
                BatchName: _batchName,
                SourceDocxPath: _sourceDocxPath,
                BundleDirectory: bundleDirectory,
                Mode: _outputMode,
                QaReport: _currentQaReport,
                Actor: "DeltaCAT-Desktop",
                PatchPlan: _stagedPatchPlan,
                Terms: _terms,
                TextReviewItems: _textItems,
                NumericReviewItems: _numericItems,
                ImageReviewItems: _imageSession?.Items,
                WordVerificationTrace: _currentWordTrace,
                AllowDraftBundleWhenBlocked: allowDraftWhenBlocked,
                FaultInjection: faultInjection));

        foreach (AuditEventRecord ev in res.AuditEvents)
        {
            RecordAudit(ev);
        }

        if (res.Succeeded && res.Manifest is not null && res.Snapshot is not null)
        {
            _currentManifest = res.Manifest;
            _currentSnapshot = res.Snapshot;
            IsPublished = true;
            IsPublishBlocked = false;
            BundleDirectoryDisplay = res.BundleDirectory;
            GateStatusBannerTitle = res.Manifest.IsDraftOnly ? "DRAFT BUNDLE PUBLISHED (WARNINGS/BLOCKERS)" : "FORMAL DELIVERY BUNDLE PUBLISHED";
            GateStatusBannerDetail = $"BundleId={res.Manifest.BundleId:N} | Artifacts={res.Manifest.Artifacts.Count} | OutputSHA={res.Manifest.OutputDocxSha256[..16]}...";
            RefreshArtifacts(res.Manifest);

            try
            {
                _services.ProjectRepository.SaveDeliverySnapshot(res.Snapshot, _currentWordTrace, res.AuditEvents);
            }
            catch
            {
                // Ignore if repository workspace is not initialized.
            }
        }
        else
        {
            ActionFeedback = $"Publish blocked ({string.Join(", ", res.BlockReasons)}): {string.Join("; ", res.Errors)}";
            return res;
        }

        ActionFeedback = $"Published delivery bundle to '{res.BundleDirectory}' ({res.Manifest.Artifacts.Count} artifacts + manifest).";
        return res;
    }

    public WordTraceLinkResult AttachWordVerificationTrace(WordVerificationTraceRecord trace, string actor = "DeltaCAT-Desktop")
    {
        if (_currentManifest is null)
        {
            return new WordTraceLinkResult(false, null, null, null, "Publish a delivery bundle before attaching a Word trace.");
        }

        WordTraceLinkResult res = _services.QaDeliveryUseCase.AttachWordVerificationTrace(
            _currentManifest.BundleDirectory,
            trace,
            actor);

        if (res.Succeeded && res.UpdatedManifest is not null && res.UpdatedSnapshot is not null)
        {
            _currentManifest = res.UpdatedManifest;
            _currentSnapshot = res.UpdatedSnapshot;
            _currentWordTrace = res.UpdatedManifest.WordVerificationTrace;
            RefreshArtifacts(res.UpdatedManifest);
            UpdateWordTraceSummary(_currentWordTrace);

            if (res.AuditEvent is not null)
            {
                RecordAudit(res.AuditEvent);
                try
                {
                    _services.ProjectRepository.SaveDeliverySnapshot(res.UpdatedSnapshot, _currentWordTrace, [res.AuditEvent]);
                }
                catch
                {
                    // Ignore if workspace repo not attached.
                }
            }
        }

        ActionFeedback = res.Message;
        return res;
    }

    public WordTraceLinkResult AttachWordCheckJsonToExistingBundle(
        string bundleDirectory,
        string wordCheckJsonPath,
        string actor = "DeltaCAT-Desktop")
    {
        string bundleDirFull = Path.GetFullPath(bundleDirectory);
        string manifestPath = Path.Combine(bundleDirFull, "delivery-manifest.json");
        if (!File.Exists(manifestPath))
        {
            return new WordTraceLinkResult(false, null, null, null, $"Bundle manifest not found at '{manifestPath}'.");
        }

        DeliveryBundleManifest? manifest = JsonSerializer.Deserialize<DeliveryBundleManifest>(
            File.ReadAllText(manifestPath),
            JsonOpts);
        if (manifest is null)
        {
            return new WordTraceLinkResult(false, null, null, null, "Could not deserialize existing delivery-manifest.json.");
        }

        _currentManifest = manifest;
        IsPublished = true;
        IsPublishBlocked = false;
        BundleDirectoryDisplay = manifest.BundleDirectory;
        GateStatusBannerTitle = manifest.IsDraftOnly ? "DRAFT BUNDLE PUBLISHED (WARNINGS/BLOCKERS)" : "FORMAL DELIVERY BUNDLE PUBLISHED";
        GateStatusBannerDetail = $"BundleId={manifest.BundleId:N} | Artifacts={manifest.Artifacts.Count} | OutputSHA={manifest.OutputDocxSha256[..16]}...";
        RefreshArtifacts(manifest);

        return AttachWordCheckJson(wordCheckJsonPath, actor);
    }

    public WordTraceLinkResult AttachWordCheckJson(string wordCheckJsonPath, string actor = "DeltaCAT-Desktop")
    {
        if (_currentManifest is null)
        {
            return new WordTraceLinkResult(false, null, null, null, "Publish a delivery bundle before loading word-check.json.");
        }

        string fullJsonPath = Path.GetFullPath(wordCheckJsonPath);
        if (!File.Exists(fullJsonPath))
        {
            return new WordTraceLinkResult(false, null, null, null, $"Word check JSON not found: '{fullJsonPath}'.");
        }

        using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(fullJsonPath));
        JsonElement root = doc.RootElement;

        string wordVersion = root.TryGetProperty("wordVersion", out JsonElement wv) ? (wv.GetString() ?? "16.0") : "16.0";
        string wordBuild = root.TryGetProperty("wordBuild", out JsonElement wb) ? (wb.GetString() ?? "16.0") : wordVersion;
        bool openedWithoutRepair = root.TryGetProperty("openedWithoutRepair", out JsonElement owr) && owr.GetBoolean();
        bool trackEnabled = root.TryGetProperty("trackRevisionsEnabled", out JsonElement tre) && tre.GetBoolean();
        int revCount = root.TryGetProperty("revisionCount", out JsonElement rc) ? rc.GetInt32() : 0;
        bool acceptVerified = root.TryGetProperty("acceptAllVerified", out JsonElement aav) && aav.GetBoolean();
        bool rejectVerified = root.TryGetProperty("rejectAllVerified", out JsonElement rav) && rav.GetBoolean();
        string acceptSummary = root.TryGetProperty("acceptOutcomeSummary", out JsonElement aos) ? (aos.GetString() ?? "AcceptAll verified") : "AcceptAll verified";
        string rejectSummary = root.TryGetProperty("rejectOutcomeSummary", out JsonElement ros) ? (ros.GetString() ?? "RejectAll verified") : "RejectAll verified";

        int[] beforePids = ReadIntArray(root, "beforeWinwordPids");
        int[] afterPids = ReadIntArray(root, "afterWinwordPids");
        int[] newPids = ReadIntArray(root, "newLingeringWinwordPids");

        var trace = new WordVerificationTraceRecord(
            TraceId: Guid.NewGuid(),
            ProjectId: _currentManifest.ProjectId,
            BundleId: _currentManifest.BundleId,
            WordVersion: wordVersion,
            WordBuild: wordBuild,
            DocxPath: _currentManifest.OutputDocxPath,
            DocxSha256: _services.Hasher.ComputeSha256(_currentManifest.OutputDocxPath),
            OpenedWithoutRepair: openedWithoutRepair,
            TrackRevisionsEnabled: trackEnabled,
            RevisionCount: revCount,
            AcceptAllVerified: acceptVerified,
            RejectAllVerified: rejectVerified,
            AcceptOutcomeSummary: acceptSummary,
            RejectOutcomeSummary: rejectSummary,
            BeforeWinwordPids: beforePids,
            AfterWinwordPids: afterPids,
            NewLingeringWinwordPids: newPids,
            TraceArtifactPath: fullJsonPath,
            TraceArtifactSha256: _services.Hasher.ComputeSha256(fullJsonPath),
            VerifiedAtUtc: DateTimeOffset.UtcNow,
            VerifiedBy: actor);

        return AttachWordVerificationTrace(trace, actor);
    }

    public void ExportDashboardAuditJson(string outputJsonPath)
    {
        string fullOut = Path.GetFullPath(outputJsonPath);
        Directory.CreateDirectory(Path.GetDirectoryName(fullOut)!);

        var payload = new
        {
            projectId = _projectId,
            batchName = _batchName,
            workspaceDir = _workspaceDir,
            sourceDocxPath = _sourceDocxPath,
            qaReport = _currentQaReport,
            deliveryManifest = _currentManifest,
            deliverySnapshot = _currentSnapshot,
            wordVerificationTrace = _currentWordTrace,
            auditEvents = PersistedAuditRecords
        };
        File.WriteAllText(fullOut, JsonSerializer.Serialize(payload, JsonOpts));
    }

    private void ExecuteResolveSelected(QaFindingDisposition targetDisposition)
    {
        if (SelectedFinding is null)
        {
            return;
        }
        ResolveFinding(SelectedFinding.Id, targetDisposition, ResolutionNoteInput, "DeltaCAT-Desktop");
    }

    private void ApplyQaReportToState(QaAggregateReport report)
    {
        _currentQaReport = report;
        Guid? prevSelected = SelectedFinding?.Id;

        AllFindings.Clear();
        foreach (QaFindingItem item in report.Findings)
        {
            AllFindings.Add(new QaFindingRowViewModel(item));
        }

        CategorySummaries.Clear();
        foreach (QaCategorySummary sum in report.CategorySummaries)
        {
            CategorySummaries.Add(new QaCategorySummaryRowViewModel(sum));
        }

        ApplyFilter();

        SelectedFinding = prevSelected.HasValue
            ? FilteredFindings.FirstOrDefault(f => f.Id == prevSelected.Value) ?? FilteredFindings.FirstOrDefault()
            : FilteredFindings.FirstOrDefault();

        SummaryStripText = report.Summary;
        IsPublishBlocked = !report.CanPublishFormalDelivery;
        if (!IsPublished)
        {
            GateStatusBannerTitle = report.CanPublishFormalDelivery
                ? "READY FOR FORMAL DELIVERY"
                : $"FORMAL DELIVERY BLOCKED ({report.BlockingOpenCount} BLOCKER(S))";
            GateStatusBannerDetail = report.CanPublishFormalDelivery
                ? "All blocking QA findings are resolved. Atomic stage -> verify -> bundle publish is unlocked."
                : "Resolve or waive every blocking QA item across all categories before formal delivery.";
        }

        ResolveAllBlockersCommand.RaiseCanExecuteChanged();
        ResolveSelectedCommand.RaiseCanExecuteChanged();
        WaiveSelectedCommand.RaiseCanExecuteChanged();
    }

    private void ApplyFilter()
    {
        QaFindingRowViewModel? prev = SelectedFinding;
        FilteredFindings.Clear();

        foreach (QaFindingRowViewModel row in AllFindings)
        {
            bool matchesCategory = string.Equals(SelectedCategoryFilter, "All", StringComparison.OrdinalIgnoreCase) ||
                                   string.Equals(row.CategoryBadge, SelectedCategoryFilter, StringComparison.OrdinalIgnoreCase);
            bool matchesState = !ShowUnresolvedOnly || row.Disposition is QaFindingDisposition.Open or QaFindingDisposition.Blocked;

            if (matchesCategory && matchesState)
            {
                FilteredFindings.Add(row);
            }
        }

        if (prev is not null && FilteredFindings.Contains(prev))
        {
            SelectedFinding = prev;
        }
        else
        {
            SelectedFinding = FilteredFindings.FirstOrDefault();
        }
    }

    private void RefreshArtifacts(DeliveryBundleManifest manifest)
    {
        BundleArtifacts.Clear();
        foreach (DeliveryBundleArtifact a in manifest.Artifacts)
        {
            BundleArtifacts.Add(new BundleArtifactRowViewModel(a));
        }
    }

    private void UpdateWordTraceSummary(WordVerificationTraceRecord? trace)
    {
        if (trace is null)
        {
            WordTraceSummaryText = "No Windows Word COM verification trace linked yet.";
            return;
        }

        WordTraceSummaryText =
            $"Word {trace.WordBuild} | OpenedWithoutRepair={trace.OpenedWithoutRepair} | TrackRevisions={trace.TrackRevisionsEnabled} ({trace.RevisionCount} rev) | AcceptAll={trace.AcceptAllVerified} | RejectAll={trace.RejectAllVerified} | NewLingeringPIDs=[{string.Join(",", trace.NewLingeringWinwordPids)}] | Artifact={Path.GetFileName(trace.TraceArtifactPath)}";
    }

    private void RecordAudit(AuditEventRecord ev)
    {
        PersistedAuditRecords.Add(ev);
        AuditEvents.Insert(0, $"[{ev.TimeUtc:HH:mm:ss}] {ev.Action} entity={ev.EntityId.ToString()[..8]}");
    }

    private void PersistFindingsAndAudits(IEnumerable<QaFindingItem> findings, IEnumerable<AuditEventRecord> audits)
    {
        try
        {
            _services.ProjectRepository.SaveQaFindings(_projectId, findings, audits);
        }
        catch
        {
            // Ignore when running without an initialized SQLite workspace.
        }
    }

    private static int[] ReadIntArray(JsonElement root, string propName)
    {
        if (!root.TryGetProperty(propName, out JsonElement el) || el.ValueKind != JsonValueKind.Array)
        {
            return [];
        }
        return el.EnumerateArray().Where(x => x.TryGetInt32(out _)).Select(x => x.GetInt32()).ToArray();
    }
}
