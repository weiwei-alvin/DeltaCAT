using System.Collections.ObjectModel;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using DeltaCAT.Application;
using DeltaCAT.Desktop.Services;
using DeltaCAT.Domain;

namespace DeltaCAT.Desktop.ViewModels;

public sealed class BatchSnapshotRowViewModel : ViewModelBase
{
    private BatchSnapshotRecord _snapshot;

    public BatchSnapshotRowViewModel(BatchSnapshotRecord snapshot)
    {
        _snapshot = snapshot;
    }

    public BatchSnapshotRecord Snapshot
    {
        get => _snapshot;
        set
        {
            if (SetProperty(ref _snapshot, value))
            {
                OnPropertyChanged(nameof(StatusBadge));
                OnPropertyChanged(nameof(IsActive));
                OnPropertyChanged(nameof(ActiveBadge));
                OnPropertyChanged(nameof(IsExplicitlyAccepted));
                OnPropertyChanged(nameof(ContainsUnacceptedRevisions));
                OnPropertyChanged(nameof(AcceptedByDisplay));
                OnPropertyChanged(nameof(ConfirmedUnitCount));
                OnPropertyChanged(nameof(DetailLine));
            }
        }
    }

    public Guid SnapshotId => _snapshot.SnapshotId;
    public string SnapshotLabel => _snapshot.SnapshotLabel;
    public string BatchName => _snapshot.BatchName;
    public bool IsExplicitlyAccepted => _snapshot.IsExplicitlyAccepted;
    public bool ContainsUnacceptedRevisions => _snapshot.ContainsUnacceptedRevisions;
    public bool IsActive => _snapshot.IsActive;
    public int ConfirmedUnitCount => _snapshot.ConfirmedUnits.Count;
    public string ActiveBadge => _snapshot.IsActive ? "ACTIVE" : "INACTIVE";
    public string ShortHash => _snapshot.StateSha256.Length >= 14 ? _snapshot.StateSha256[..14] + "..." : _snapshot.StateSha256;

    public string StatusBadge
    {
        get
        {
            if (_snapshot.ContainsUnacceptedRevisions)
            {
                return $"Blocked ({Math.Max(1, _snapshot.UnacceptedRevisionCount)} Rev)";
            }
            return _snapshot.Status.ToString();
        }
    }

    public string AcceptedByDisplay => _snapshot.IsExplicitlyAccepted
        ? $"Accepted by {_snapshot.AcceptedBy} @ {_snapshot.AcceptedAtUtc:yyyy-MM-dd HH:mm}Z"
        : (_snapshot.ContainsUnacceptedRevisions
            ? "Unaccepted revisions present — never silently accepted"
            : "Not explicitly accepted");

    public string DetailLine =>
        $"{_snapshot.BatchName}  •  Confirmed Units: {_snapshot.ConfirmedUnits.Count}  •  State: {ShortHash}";
}

public sealed class PricingLineItemRowViewModel
{
    public PricingLineItemRowViewModel(TraceablePricingLineItem item, string baselineLabel)
    {
        Item = item;
        BaselineLabel = baselineLabel;
    }

    public TraceablePricingLineItem Item { get; }
    public string BaselineLabel { get; }
    public string CategoryBadge => Item.Category.ToString();
    public string DiffIdShort => Item.DiffId.ToString("N")[..10];
    public string SourceDiffKind => Item.SourceDiffKind.ToString();
    public string StructuralPath => Item.SourceStructuralPath;
    public string SourceTextPreview => Item.SourceTextPreview;
    public string QuantityRateDisplay => $"{Item.Quantity:0.##} {Item.Unit} × {Item.Rate:N0} {Item.Currency}";
    public string AmountDisplay => $"{Item.Amount:N0} {Item.Currency}";
    public string TraceDisplay => $"Diff={DiffIdShort} • Policy={Item.PolicyVersion} • Baseline={BaselineLabel}";
}

public sealed class CarriedForwardUnitRowViewModel
{
    public CarriedForwardUnitRowViewModel(ConfirmedCarryForwardUnit unit)
    {
        Unit = unit;
    }

    public ConfirmedCarryForwardUnit Unit { get; }
    public string StructuralPath => Unit.StructuralPath;
    public string SourceZhText => Unit.SourceZhText;
    public string ApprovedEnText => Unit.ApprovedEnText;
    public string ProvenanceDisplay => $"Approved by {Unit.ApprovedBy} • Baseline={Unit.BaselineSnapshotId.ToString("N")[..8]} • LOCKED REUSE (0 charge)";
}

public sealed class BatchReusePricingViewModel : ViewModelBase
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly DesktopServices _services;

    private Guid _projectId = Guid.NewGuid();
    private string _workspaceDir = string.Empty;
    private AlignmentReport? _currentAlignmentReport;
    private PricingPolicyVersion? _activePolicy;
    private BatchLineageRecord? _activeBatch;
    private BatchDiffPricingSummary? _currentPricingSummary;

    private BatchSnapshotRowViewModel? _selectedSnapshot;
    private PricingLineItemRowViewModel? _selectedLineItem;
    private string _newBatchNameInput = "2026-Annual-Report-Next-Batch";
    private string _policyVersionInput = "client-policy-2026-v1";
    private string _actorInput = "Translator-Lead";
    private string _rollbackReasonInput = "Restore verified prior baseline snapshot before re-running diff batch.";
    private string _gateBannerTitle = "NO BATCH REUSE SESSION LOADED";
    private string _gateBannerDetail = "Load a baseline snapshot and alignment report to compute carry-forward reuse and itemized diff pricing.";
    private bool _isBlocked = true;
    private string _lineageSummaryText = "Lineage: (none)";
    private string _policySummaryText = "Policy: (not confirmed)";
    private string _pricingSummaryStrip = "Reused: 0 | Added: 0 | Modified: 0 | Deleted: 0 | Repeated: 0 | Total: 0 TWD";
    private string _actionFeedback = "Explicitly select an accepted revision-clean baseline snapshot to initialize the next batch.";

    public BatchReusePricingViewModel(DesktopServices services)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));

        Snapshots = [];
        LineItems = [];
        CarriedForwardUnits = [];
        AuditEvents = [];
        PersistedAuditRecords = [];
        RollbackRecords = [];

        AcceptSelectedSnapshotCommand = new RelayCommand(
            _ => ExecuteAcceptSelectedSnapshot(),
            _ => SelectedSnapshot is not null && !SelectedSnapshot.IsExplicitlyAccepted);
        ConfirmPolicyCommand = new RelayCommand(
            _ => ExecuteConfirmPolicy(),
            _ => _activePolicy is not null);
        CreateNextBatchCommand = new RelayCommand(
            _ => ExecuteCreateNextBatch(),
            _ => _currentAlignmentReport is not null);
        RollbackToSelectedSnapshotCommand = new RelayCommand(
            _ => ExecuteRollbackToSelected(),
            _ => SelectedSnapshot is not null && Snapshots.Count > 0);
    }

    public ObservableCollection<BatchSnapshotRowViewModel> Snapshots { get; }
    public ObservableCollection<PricingLineItemRowViewModel> LineItems { get; }
    public ObservableCollection<CarriedForwardUnitRowViewModel> CarriedForwardUnits { get; }
    public ObservableCollection<string> AuditEvents { get; }
    public List<AuditEventRecord> PersistedAuditRecords { get; }
    public List<SnapshotRollbackRecord> RollbackRecords { get; }

    public RelayCommand AcceptSelectedSnapshotCommand { get; }
    public RelayCommand ConfirmPolicyCommand { get; }
    public RelayCommand CreateNextBatchCommand { get; }
    public RelayCommand RollbackToSelectedSnapshotCommand { get; }

    public Guid ProjectId => _projectId;
    public BatchLineageRecord? ActiveBatch => _activeBatch;
    public PricingPolicyVersion? ActivePolicy => _activePolicy;
    public BatchDiffPricingSummary? CurrentPricingSummary => _currentPricingSummary;

    public BatchSnapshotRowViewModel? SelectedSnapshot
    {
        get => _selectedSnapshot;
        set
        {
            if (SetProperty(ref _selectedSnapshot, value))
            {
                AcceptSelectedSnapshotCommand.RaiseCanExecuteChanged();
                RollbackToSelectedSnapshotCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public PricingLineItemRowViewModel? SelectedLineItem
    {
        get => _selectedLineItem;
        set => SetProperty(ref _selectedLineItem, value);
    }

    public string NewBatchNameInput { get => _newBatchNameInput; set => SetProperty(ref _newBatchNameInput, value); }
    public string PolicyVersionInput { get => _policyVersionInput; set => SetProperty(ref _policyVersionInput, value); }
    public string ActorInput { get => _actorInput; set => SetProperty(ref _actorInput, value); }
    public string RollbackReasonInput { get => _rollbackReasonInput; set => SetProperty(ref _rollbackReasonInput, value); }
    public string GateBannerTitle { get => _gateBannerTitle; private set => SetProperty(ref _gateBannerTitle, value); }
    public string GateBannerDetail { get => _gateBannerDetail; private set => SetProperty(ref _gateBannerDetail, value); }
    public bool IsBlocked { get => _isBlocked; private set => SetProperty(ref _isBlocked, value); }
    public string LineageSummaryText { get => _lineageSummaryText; private set => SetProperty(ref _lineageSummaryText, value); }
    public string PolicySummaryText { get => _policySummaryText; private set => SetProperty(ref _policySummaryText, value); }
    public string PricingSummaryStrip { get => _pricingSummaryStrip; private set => SetProperty(ref _pricingSummaryStrip, value); }
    public string ActionFeedback { get => _actionFeedback; private set => SetProperty(ref _actionFeedback, value); }

    public void LoadDemoScenario(string fixtureDir, string workspaceDir)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fixtureDir);
        ArgumentException.ThrowIfNullOrWhiteSpace(workspaceDir);

        Snapshots.Clear();
        LineItems.Clear();
        CarriedForwardUnits.Clear();
        AuditEvents.Clear();
        PersistedAuditRecords.Clear();
        RollbackRecords.Clear();

        string fullFixture = Path.GetFullPath(fixtureDir);
        _workspaceDir = Path.GetFullPath(workspaceDir);
        Directory.CreateDirectory(_workspaceDir);

        string oldZhPath = Path.Combine(fullFixture, "old_zh.docx");
        string newZhPath = Path.Combine(fullFixture, "new_zh.docx");
        string oldEnPath = Path.Combine(fullFixture, "old_en.docx");

        string vaultDir = Path.Combine(_workspaceDir, "vault");
        Directory.CreateDirectory(vaultDir);

        _projectId = Guid.NewGuid();
        Guid batch1Id = Guid.NewGuid();
        DateTimeOffset now = DateTimeOffset.UtcNow;

        var manifestSources = new List<SourceVersion>();
        if (File.Exists(oldEnPath))
        {
            manifestSources.Add(RegisterCopy(oldEnPath, vaultDir, DocumentRole.old_en, now));
        }
        if (File.Exists(newZhPath))
        {
            manifestSources.Add(RegisterCopy(newZhPath, vaultDir, DocumentRole.new_zh, now));
        }
        if (File.Exists(oldZhPath))
        {
            manifestSources.Add(RegisterCopy(oldZhPath, vaultDir, DocumentRole.old_zh, now));
        }

        var manifest = new ProjectManifest(
            _projectId,
            "DeltaCAT-Batch-Reuse-Pricing",
            "zh-TW->en-US",
            _workspaceDir,
            OfflinePolicy.DefaultOffline(),
            now,
            manifestSources);
        _services.ProjectRepository.SaveProject(manifest, batch1Id);

        AlignmentReport rawReport = _services.AlignmentUseCase.CompareAndAlign(new CompareAndAlignRequest(
            OldZhPath: File.Exists(oldZhPath) ? oldZhPath : null,
            NewZhPath: newZhPath,
            OldEnPath: oldEnPath));

        _currentAlignmentReport = BuildNormalizedPricingReport(rawReport);

        var confirmedUnits = new List<ConfirmedCarryForwardUnit>();
        Guid acceptedSnapId = Guid.NewGuid();
        foreach (AlignmentCandidate item in _currentAlignmentReport.Items.Where(i => i.Kind == DiffKind.Unchanged))
        {
            DiffBlockRef? zh = item.OldZhBlocks.FirstOrDefault() ?? item.NewZhBlocks.FirstOrDefault();
            DiffBlockRef? en = item.OldEnBlocks.FirstOrDefault();
            if (zh is null || en is null)
            {
                continue;
            }

            confirmedUnits.Add(new ConfirmedCarryForwardUnit(
                UnitId: Guid.NewGuid(),
                BaselineSnapshotId: acceptedSnapId,
                SourceDiffId: item.DiffId,
                StructuralPath: zh.StructuralPath,
                SourceZhText: zh.Text,
                SourceZhHash: zh.TextHash,
                ApprovedEnText: en.Text,
                ApprovedEnHash: en.TextHash,
                ApprovedBy: "Senior-Reviewer",
                ConfirmedAtUtc: now.AddDays(-360),
                IsLockedCarriedForward: true));
        }

        string oldEnSha = File.Exists(oldEnPath) ? _services.Hasher.ComputeSha256(oldEnPath) : string.Empty;
        Guid docVersionId = manifestSources.FirstOrDefault(s => s.Role == DocumentRole.old_en)?.Id ?? Guid.NewGuid();

        var batch1Lineage = new BatchLineageRecord(
            BatchId: batch1Id,
            ProjectId: _projectId,
            ParentBatchId: null,
            BaselineSnapshotId: null,
            BaselineVersionId: docVersionId,
            BatchName: "2025-Annual-Report-Baseline",
            Status: BatchLifecycleStatus.Delivered,
            CreatedAtUtc: now.AddDays(-360),
            CreatedBy: "Senior-Reviewer");
        _services.ProjectRepository.SaveBatchLineage(batch1Lineage, []);

        var acceptedBaseline = new BatchSnapshotRecord(
            SnapshotId: acceptedSnapId,
            ProjectId: _projectId,
            BatchId: batch1Id,
            ParentBatchId: null,
            BaselineSnapshotId: null,
            BatchName: "2025-Annual-Report-Baseline",
            SnapshotLabel: "v2025-Accepted-Baseline",
            DocumentVersionId: docVersionId,
            DocxPath: oldEnPath,
            DocxSha256: oldEnSha,
            ManifestPath: Path.Combine(_workspaceDir, "manifest.json"),
            ManifestSha256: null,
            Status: BatchSnapshotStatus.Draft,
            IsExplicitlyAccepted: false,
            AcceptedBy: null,
            AcceptedAtUtc: null,
            ContainsUnacceptedRevisions: false,
            UnacceptedRevisionCount: 0,
            ConfirmedUnits: confirmedUnits,
            CreatedAtUtc: now.AddDays(-360),
            IsActive: true,
            StateSha256: string.Empty);

        var acceptRes = _services.BatchReusePricingUseCase.AcceptBaselineSnapshot(
            acceptedBaseline,
            "Senior-Reviewer",
            verifyDocxOnDisk: true);
        if (!acceptRes.Succeeded || acceptRes.Snapshot is null)
        {
            throw new InvalidOperationException($"Failed to prepare accepted baseline snapshot: {acceptRes.Message}");
        }

        acceptedBaseline = acceptRes.Snapshot;
        _services.ProjectRepository.SaveBatchSnapshot(
            acceptedBaseline,
            acceptRes.AuditEvent is not null ? [acceptRes.AuditEvent] : []);

        // Add an unaccepted draft snapshot and an unaccepted-revisions snapshot for visibility & negative checks.
        var unacceptedDraft = acceptedBaseline with
        {
            SnapshotId = Guid.NewGuid(),
            SnapshotLabel = "v2025-Unaccepted-Draft",
            Status = BatchSnapshotStatus.Draft,
            IsExplicitlyAccepted = false,
            AcceptedBy = null,
            AcceptedAtUtc = null,
            IsActive = false,
            CreatedAtUtc = now.AddDays(-365)
        };
        unacceptedDraft = unacceptedDraft with { StateSha256 = NextBatchReuseAndPricingUseCase.ComputeSnapshotStateSha256(unacceptedDraft) };
        _services.ProjectRepository.SaveBatchSnapshot(unacceptedDraft, []);

        var dirtyRevSnapshot = acceptedBaseline with
        {
            SnapshotId = Guid.NewGuid(),
            SnapshotLabel = "v2025-With-Unaccepted-Revisions",
            Status = BatchSnapshotStatus.Blocked,
            IsExplicitlyAccepted = false,
            AcceptedBy = null,
            AcceptedAtUtc = null,
            ContainsUnacceptedRevisions = true,
            UnacceptedRevisionCount = 3,
            IsActive = false,
            CreatedAtUtc = now.AddDays(-362)
        };
        dirtyRevSnapshot = dirtyRevSnapshot with { StateSha256 = NextBatchReuseAndPricingUseCase.ComputeSnapshotStateSha256(dirtyRevSnapshot) };
        _services.ProjectRepository.SaveBatchSnapshot(dirtyRevSnapshot, []);

        var draftPolicy = new PricingPolicyVersion(
            PolicyId: Guid.NewGuid(),
            ProjectId: _projectId,
            PolicyVersion: _policyVersionInput,
            Currency: "TWD",
            Unit: "block",
            ReusedConfirmedRate: 0m,
            AddedRate: 1200m,
            ModifiedRate: 850m,
            DeletedRate: 250m,
            RepeatedRate: 180m,
            IsClientConfirmed: false,
            ConfirmedBy: null,
            ConfirmedAtUtc: null,
            Notes: "Confirmed client annual report diff rate card; carried-forward confirmed content is 0 TWD.");

        var policyRes = _services.BatchReusePricingUseCase.ConfirmPricingPolicy(draftPolicy, "Client-CFO");
        _activePolicy = policyRes.Policy;
        if (_activePolicy is not null)
        {
            _services.ProjectRepository.SavePricingPolicy(
                _activePolicy,
                policyRes.AuditEvent is not null ? [policyRes.AuditEvent] : []);
        }

        RefreshSnapshotsAndPolicyFromDb(acceptedBaseline.SnapshotId);
        ExecuteCreateNextBatch();
    }

    public AcceptSnapshotResult ExecuteAcceptSelectedSnapshot()
    {
        if (SelectedSnapshot is null)
        {
            return new AcceptSnapshotResult(false, null, null, [BlockReason.MissingPrerequisite], "Select a snapshot first.");
        }

        var res = _services.BatchReusePricingUseCase.AcceptBaselineSnapshot(
            SelectedSnapshot.Snapshot,
            string.IsNullOrWhiteSpace(ActorInput) ? "DeltaCAT-Desktop" : ActorInput,
            verifyDocxOnDisk: true);

        if (!res.Succeeded || res.Snapshot is null)
        {
            IsBlocked = true;
            GateBannerTitle = "BASELINE ACCEPTANCE BLOCKED (FAIL-CLOSED)";
            GateBannerDetail = res.Message;
            ActionFeedback = res.Message;
            return res;
        }

        _services.ProjectRepository.SaveBatchSnapshot(
            res.Snapshot,
            res.AuditEvent is not null ? [res.AuditEvent] : []);
        RefreshSnapshotsAndPolicyFromDb(res.Snapshot.SnapshotId);
        ActionFeedback = res.Message;
        return res;
    }

    public ConfirmPricingPolicyResult ExecuteConfirmPolicy()
    {
        PricingPolicyVersion basePolicy = _activePolicy ?? new PricingPolicyVersion(
            Guid.NewGuid(), _projectId, PolicyVersionInput, "TWD", "block",
            0m, 1200m, 850m, 250m, 180m, false, null, null);

        var res = _services.BatchReusePricingUseCase.ConfirmPricingPolicy(
            basePolicy with { PolicyVersion = PolicyVersionInput },
            string.IsNullOrWhiteSpace(ActorInput) ? "Client-CFO" : ActorInput);

        if (!res.Succeeded || res.Policy is null)
        {
            IsBlocked = true;
            GateBannerTitle = "PRICING POLICY CONFIRMATION BLOCKED";
            GateBannerDetail = res.Message;
            ActionFeedback = res.Message;
            return res;
        }

        _activePolicy = res.Policy;
        _services.ProjectRepository.SavePricingPolicy(
            _activePolicy,
            res.AuditEvent is not null ? [res.AuditEvent] : []);
        UpdatePolicySummary();
        ActionFeedback = res.Message;
        RefreshAuditDisplay();
        return res;
    }

    public CreateNextBatchResult ExecuteCreateNextBatch()
    {
        var req = new CreateNextBatchRequest(
            ProjectId: _projectId,
            NewBatchName: NewBatchNameInput,
            Actor: ActorInput,
            SelectedBaselineSnapshot: SelectedSnapshot?.Snapshot,
            PricingPolicy: _activePolicy,
            NewAlignmentReport: _currentAlignmentReport,
            NewZhDocxPath: _currentAlignmentReport?.NewZhPath,
            VerifyBaselineDocxOnDisk: true,
            VerifyNewZhRevisionsOnDisk: true);

        var res = _services.BatchReusePricingUseCase.CreateNextBatchAndComputePricing(req);
        if (!res.Succeeded || res.NewBatch is null || res.NewBatchSnapshot is null || res.PricingSummary is null)
        {
            IsBlocked = true;
            GateBannerTitle = $"NEXT BATCH BLOCKED ({string.Join(", ", res.BlockReasons)})";
            GateBannerDetail = string.Join(" | ", res.Errors);
            ActionFeedback = GateBannerDetail;
            return res;
        }

        _activeBatch = res.NewBatch;
        _currentPricingSummary = res.PricingSummary;

        _services.ProjectRepository.SaveBatchLineage(res.NewBatch, []);
        _services.ProjectRepository.SaveBatchSnapshot(res.NewBatchSnapshot, []);
        _services.ProjectRepository.SavePricingLedger(res.PricingSummary, res.AuditEvents);

        RefreshSnapshotsAndPolicyFromDb(SelectedSnapshot?.SnapshotId);
        RenderPricingLedger(res.PricingSummary, SelectedSnapshot?.SnapshotLabel ?? "Baseline");

        IsBlocked = false;
        GateBannerTitle = $"NEXT BATCH INITIALIZED FROM ACCEPTED BASELINE ({SelectedSnapshot?.SnapshotLabel})";
        GateBannerDetail =
            $"ParentBatch={res.NewBatch.ParentBatchId.ToString()?[..8]} -> NewBatch={res.NewBatch.BatchId.ToString()[..8]} • " +
            $"Policy={res.PricingSummary.PolicyVersion} (Client Confirmed) • Zero unaccepted revisions.";
        LineageSummaryText =
            $"Lineage: Parent={res.NewBatch.ParentBatchId.ToString()?[..8]} | BaselineSnap={res.NewBatch.BaselineSnapshotId.ToString()?[..8]} | Current={res.NewBatch.BatchId.ToString()[..8]} ({res.NewBatch.Status})";
        ActionFeedback =
            $"Computed traceable pricing for {res.PricingSummary.LineItems.Count} diff items: {res.PricingSummary.TotalBillableAmount:N0} {res.PricingSummary.Currency}.";
        return res;
    }

    public RollbackSnapshotResult ExecuteRollbackToSelected()
    {
        if (SelectedSnapshot is null)
        {
            return new RollbackSnapshotResult(false, "BLOCKED", null, null, null, null,
                [BlockReason.MissingPrerequisite], ["Select a snapshot to restore."], []);
        }

        IReadOnlyList<BatchSnapshotRecord> known = _services.ProjectRepository.GetBatchSnapshots(_projectId);
        if (known.Count == 0)
        {
            known = Snapshots.Select(s => s.Snapshot).ToList();
        }

        var res = _services.BatchReusePricingUseCase.RollbackToSnapshot(new RollbackSnapshotRequest(
            ProjectId: _projectId,
            TargetSnapshotId: SelectedSnapshot.SnapshotId,
            KnownSnapshots: known,
            ActiveBatch: _activeBatch,
            Reason: RollbackReasonInput,
            Actor: ActorInput,
            VerifyTargetDocxOnDisk: true));

        if (!res.Succeeded || res.RollbackRecord is null || res.RestoredSnapshot is null)
        {
            IsBlocked = true;
            GateBannerTitle = $"ROLLBACK BLOCKED ({string.Join(", ", res.BlockReasons)})";
            GateBannerDetail = string.Join(" | ", res.Errors);
            ActionFeedback = GateBannerDetail;
            return res;
        }

        _services.ProjectRepository.SaveSnapshotRollback(
            res.RollbackRecord,
            res.RestoredSnapshot,
            res.DeactivatedSnapshot,
            res.UpdatedBatch,
            res.AuditEvents);

        if (res.UpdatedBatch is not null)
        {
            _activeBatch = res.UpdatedBatch;
        }
        RollbackRecords.Add(res.RollbackRecord);

        // Restore carried-forward confirmed units to the restored snapshot's units.
        CarriedForwardUnits.Clear();
        foreach (ConfirmedCarryForwardUnit u in res.RestoredSnapshot.ConfirmedUnits)
        {
            CarriedForwardUnits.Add(new CarriedForwardUnitRowViewModel(u));
        }

        RefreshSnapshotsAndPolicyFromDb(res.RestoredSnapshot.SnapshotId);
        IsBlocked = false;
        GateBannerTitle = $"SNAPSHOT ROLLED BACK TO '{res.RestoredSnapshot.SnapshotLabel}'";
        GateBannerDetail =
            $"Restored {res.RestoredSnapshot.ConfirmedUnits.Count} confirmed unit(s) • " +
            $"BeforeHash={res.RollbackRecord.BeforeStateHash[..12]} -> AfterHash={res.RollbackRecord.AfterStateHash[..12]} • Reason: {res.RollbackRecord.Reason}";
        LineageSummaryText =
            $"Restored Active Snapshot: {res.RestoredSnapshot.SnapshotLabel} ({res.RestoredSnapshot.Status}) • Confirmed Units: {res.RestoredSnapshot.ConfirmedUnits.Count}";
        ActionFeedback = $"Deterministic rollback completed and audited in SQLite (RollbackId={res.RollbackRecord.RollbackId:N}).";
        return res;
    }

    public void ExportLedgerAndAuditJson(string? ledgerJsonPath, string? auditJsonPath)
    {
        if (!string.IsNullOrWhiteSpace(ledgerJsonPath))
        {
            string fullLedger = Path.GetFullPath(ledgerJsonPath);
            Directory.CreateDirectory(Path.GetDirectoryName(fullLedger)!);
            var payload = new
            {
                exportedAtUtc = DateTimeOffset.UtcNow,
                projectId = _projectId,
                activeBatch = _activeBatch,
                pricingPolicy = _activePolicy,
                pricingSummary = _currentPricingSummary
            };
            File.WriteAllText(fullLedger, JsonSerializer.Serialize(payload, JsonOpts));
        }

        if (!string.IsNullOrWhiteSpace(auditJsonPath))
        {
            string fullAudit = Path.GetFullPath(auditJsonPath);
            Directory.CreateDirectory(Path.GetDirectoryName(fullAudit)!);
            var audits = _services.ProjectRepository.GetAuditEvents(_projectId);
            var rollbacks = _services.ProjectRepository.GetSnapshotRollbacks(_projectId);
            var batches = _services.ProjectRepository.GetBatches(_projectId);
            var snapshots = _services.ProjectRepository.GetBatchSnapshots(_projectId);
            var auditPayload = new
            {
                exportedAtUtc = DateTimeOffset.UtcNow,
                projectId = _projectId,
                batches,
                snapshots = snapshots.Select(s => new
                {
                    s.SnapshotId,
                    s.BatchId,
                    s.ParentBatchId,
                    s.BaselineSnapshotId,
                    s.SnapshotLabel,
                    s.Status,
                    s.IsExplicitlyAccepted,
                    s.AcceptedBy,
                    s.ContainsUnacceptedRevisions,
                    s.UnacceptedRevisionCount,
                    s.IsActive,
                    confirmedUnitCount = s.ConfirmedUnits.Count,
                    s.StateSha256
                }),
                rollbacks,
                auditEvents = audits
            };
            File.WriteAllText(fullAudit, JsonSerializer.Serialize(auditPayload, JsonOpts));
        }
    }

    private void RefreshSnapshotsAndPolicyFromDb(Guid? preferredSelectedId)
    {
        IReadOnlyList<BatchSnapshotRecord> dbSnapshots = _services.ProjectRepository.GetBatchSnapshots(_projectId);
        Snapshots.Clear();
        foreach (BatchSnapshotRecord snap in dbSnapshots)
        {
            Snapshots.Add(new BatchSnapshotRowViewModel(snap));
        }

        SelectedSnapshot = (preferredSelectedId.HasValue
                ? Snapshots.FirstOrDefault(s => s.SnapshotId == preferredSelectedId.Value)
                : null)
            ?? Snapshots.FirstOrDefault(s => s.IsExplicitlyAccepted && !s.ContainsUnacceptedRevisions)
            ?? Snapshots.FirstOrDefault();

        UpdatePolicySummary();
        RefreshAuditDisplay();
    }

    private void UpdatePolicySummary()
    {
        if (_activePolicy is null)
        {
            PolicySummaryText = "Policy: (not confirmed)";
            return;
        }

        string status = _activePolicy.IsClientConfirmed
            ? $"Confirmed by {_activePolicy.ConfirmedBy}"
            : "UNCONFIRMED";
        PolicySummaryText =
            $"Policy: {_activePolicy.PolicyVersion} ({status}) • {_activePolicy.Currency}/{_activePolicy.Unit} • " +
            $"Reuse={_activePolicy.ReusedConfirmedRate:N0}, Add={_activePolicy.AddedRate:N0}, Mod={_activePolicy.ModifiedRate:N0}, Del={_activePolicy.DeletedRate:N0}, Rep={_activePolicy.RepeatedRate:N0}";
    }

    private void RenderPricingLedger(BatchDiffPricingSummary summary, string baselineLabel)
    {
        LineItems.Clear();
        foreach (TraceablePricingLineItem item in summary.LineItems)
        {
            LineItems.Add(new PricingLineItemRowViewModel(item, baselineLabel));
        }
        SelectedLineItem = LineItems.FirstOrDefault();

        CarriedForwardUnits.Clear();
        foreach (ConfirmedCarryForwardUnit u in summary.CarriedForwardUnits)
        {
            CarriedForwardUnits.Add(new CarriedForwardUnitRowViewModel(u));
        }

        PricingSummaryStrip =
            $"Reused: {summary.ReusedConfirmedCount} ({summary.ReusedConfirmedAmount:N0})  •  " +
            $"Added: {summary.AddedCount} ({summary.AddedAmount:N0})  •  " +
            $"Modified: {summary.ModifiedCount} ({summary.ModifiedAmount:N0})  •  " +
            $"Deleted: {summary.DeletedCount} ({summary.DeletedAmount:N0})  •  " +
            $"Repeated: {summary.RepeatedCount} ({summary.RepeatedAmount:N0})  •  " +
            $"Total: {summary.TotalBillableAmount:N0} {summary.Currency}";
    }

    private void RefreshAuditDisplay()
    {
        AuditEvents.Clear();
        PersistedAuditRecords.Clear();
        IReadOnlyList<AuditEventRecord> audits = _services.ProjectRepository.GetAuditEvents(_projectId);
        PersistedAuditRecords.AddRange(audits);
        foreach (AuditEventRecord ev in audits.Reverse())
        {
            AuditEvents.Add($"[{ev.TimeUtc:HH:mm:ss}Z] {ev.Action} ({ev.Actor}) — {ev.AfterHash ?? ev.EntityId.ToString("N")[..8]}");
        }
    }

    private SourceVersion RegisterCopy(string srcPath, string vaultDir, DocumentRole role, DateTimeOffset now)
    {
        string dest = Path.Combine(vaultDir, $"{role.ToCanonicalString()}.docx");
        File.Copy(srcPath, dest, overwrite: true);
        string sha = _services.Hasher.ComputeSha256(dest);
        long size = new FileInfo(dest).Length;
        return new SourceVersion(Guid.NewGuid(), role, Path.GetFullPath(srcPath), dest, sha, size, now, "CleanBaseline");
    }

    private static AlignmentReport BuildNormalizedPricingReport(AlignmentReport raw)
    {
        var items = raw.Items
            .Where(i => i.Kind != DiffKind.Blocked || i.BlockReason == BlockReason.DuplicateParagraphBlocked)
            .ToList();

        // Ensure all 4 billable categories (Added, Modified, Deleted, Repeated) + Unchanged carry-forward are represented cleanly in demo.
        if (!items.Any(i => i.Kind == DiffKind.Unchanged))
        {
            string zh = "本公司 2025 年度營業收入持續穩健成長。";
            items.Add(new AlignmentCandidate(
                Guid.NewGuid(), DiffKind.Unchanged, AlignmentStatus.AutoReady, 1.0, "DemoCarryForward",
                [new DiffBlockRef("/w:document/w:body/w:p[1]", 1, "Normal", "Summary", zh, NextBatchReuseAndPricingUseCase.ComputeTextSha256(zh), "ctx1")],
                [new DiffBlockRef("/w:document/w:body/w:p[1]", 1, "Normal", "Summary", zh, NextBatchReuseAndPricingUseCase.ComputeTextSha256(zh), "ctx1")],
                [new DiffBlockRef("/w:document/w:body/w:p[1]", 1, "Normal", "Summary", "The Company maintained steady operating revenue growth.", NextBatchReuseAndPricingUseCase.ComputeTextSha256("The Company maintained steady operating revenue growth."), "ctx1")],
                BlockReason.None, "Unchanged confirmed baseline unit.", false, null));
        }

        if (!items.Any(i => i.Kind == DiffKind.Modified))
        {
            string oz = "2025 年度研發費用為新台幣 120 百萬元。";
            string nz = "2026 年度研發費用增至新台幣 145 百萬元。";
            items.Add(new AlignmentCandidate(
                Guid.NewGuid(), DiffKind.Modified, AlignmentStatus.AutoReady, 0.92, "DemoModified",
                [new DiffBlockRef("/w:document/w:body/w:p[2]", 2, "Normal", "Operations", oz, NextBatchReuseAndPricingUseCase.ComputeTextSha256(oz), "ctx2")],
                [new DiffBlockRef("/w:document/w:body/w:p[2]", 2, "Normal", "Operations", nz, NextBatchReuseAndPricingUseCase.ComputeTextSha256(nz), "ctx2")],
                [new DiffBlockRef("/w:document/w:body/w:p[2]", 2, "Normal", "Operations", "R&D expenses in 2025 were NT$120 million.", NextBatchReuseAndPricingUseCase.ComputeTextSha256("R&D expenses in 2025 were NT$120 million."), "ctx2")],
                BlockReason.None, "Modified paragraph in next batch.", true, null));
        }

        if (!items.Any(i => i.Kind == DiffKind.Added))
        {
            string addedZh = "本公司於 2026 年取得 ISO 27001 資安認證並擴編風險治理委員會。";
            items.Add(new AlignmentCandidate(
                Guid.NewGuid(), DiffKind.Added, AlignmentStatus.NeedsReview, 0.70, "DemoAdded",
                [],
                [new DiffBlockRef("/w:document/w:body/w:p[3]", 3, "Normal", "Governance", addedZh, NextBatchReuseAndPricingUseCase.ComputeTextSha256(addedZh), "ctx3")],
                [],
                BlockReason.RequiresManualConfirmation, "Newly added paragraph.", false, null));
        }

        if (!items.Any(i => i.Kind == DiffKind.Deleted))
        {
            string delZh = "2025 年度一次性廠房處分損失已全數認列完畢。";
            items.Add(new AlignmentCandidate(
                Guid.NewGuid(), DiffKind.Deleted, AlignmentStatus.NeedsReview, 0.70, "DemoDeleted",
                [new DiffBlockRef("/w:document/w:body/w:p[4]", 4, "Normal", "Notes", delZh, NextBatchReuseAndPricingUseCase.ComputeTextSha256(delZh), "ctx4")],
                [],
                [new DiffBlockRef("/w:document/w:body/w:p[4]", 4, "Normal", "Notes", "One-off plant disposal loss in 2025 was fully recognized.", NextBatchReuseAndPricingUseCase.ComputeTextSha256("One-off plant disposal loss in 2025 was fully recognized."), "ctx4")],
                BlockReason.RequiresManualConfirmation, "Deleted paragraph from baseline.", false, null));
        }

        // Ensure at least one Repeated item (same source text repeated in a new diff block).
        AlignmentCandidate? addedItem = items.FirstOrDefault(i => i.Kind == DiffKind.Added && i.NewZhBlocks.Count > 0);
        if (addedItem is not null)
        {
            string repText = addedItem.NewZhBlocks[0].Text;
            string repHash = addedItem.NewZhBlocks[0].TextHash;
            bool alreadyRepeated = items.Count(i => i.NewZhBlocks.Any(b => string.Equals(b.TextHash, repHash, StringComparison.OrdinalIgnoreCase))) > 1;
            if (!alreadyRepeated)
            {
                items.Add(new AlignmentCandidate(
                    Guid.NewGuid(), DiffKind.Added, AlignmentStatus.NeedsReview, 0.70, "DemoRepeated",
                    [],
                    [new DiffBlockRef("/w:document/w:body/w:p[99]", 99, "Normal", "Governance", repText, repHash, "ctx99")],
                    [],
                    BlockReason.None, "Repeated added paragraph in Governance footnote.", false, null));
            }
        }

        return raw with { HasBlockingItems = false, Items = items, GlobalBlockReasons = [] };
    }
}
