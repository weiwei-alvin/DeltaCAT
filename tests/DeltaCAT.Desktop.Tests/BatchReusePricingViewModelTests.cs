using System.IO;
using System.Threading;
using System.Windows;
using DeltaCAT.Desktop.Services;
using DeltaCAT.Desktop.ViewModels;
using DeltaCAT.Desktop.Views;
using DeltaCAT.Domain;
using DeltaCAT.FixtureGenerator;
using DeltaCAT.Infrastructure;

namespace DeltaCAT.Desktop.Tests;

public sealed class BatchReusePricingViewModelTests : IDisposable
{
    private readonly string _rootDir;
    private readonly Sha256FileHasher _hasher = new();

    public BatchReusePricingViewModelTests()
    {
        _rootDir = Path.Combine(Path.GetTempPath(), $"deltacat-t18-ui-{Guid.NewGuid():N}");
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
    public void BatchReusePricingViewModel_EnforcesBaselineGate_ComputesItemizedPricing_AndRollsBackToSnapshot()
    {
        string s08Dir = Path.Combine(_rootDir, "s08-align");
        var hashes = SyntheticFixtureGenerator.GenerateS08AlignFixtures(s08Dir);
        string wsDir = Path.Combine(_rootDir, "ws");

        DesktopServices services = DesktopServiceFactory.CreateImportOrchestrator();
        var vm = new BatchReusePricingViewModel(services);
        vm.LoadDemoScenario(s08Dir, wsDir);

        Assert.False(vm.IsBlocked);
        Assert.NotNull(vm.ActiveBatch);
        Assert.NotNull(vm.CurrentPricingSummary);
        Assert.NotNull(vm.ActivePolicy);
        Assert.True(vm.ActivePolicy!.IsClientConfirmed);

        var summary = vm.CurrentPricingSummary!;
        Assert.True(summary.ReusedConfirmedCount >= 1);
        Assert.True(summary.AddedCount >= 1);
        Assert.True(summary.ModifiedCount >= 1);
        Assert.True(summary.DeletedCount >= 1);
        Assert.True(summary.RepeatedCount >= 1);
        Assert.Equal(0m, summary.ReusedConfirmedAmount);
        Assert.True(summary.TotalBillableAmount > 0m);
        Assert.NotEmpty(vm.CarriedForwardUnits);

        // Selecting the snapshot with unaccepted revisions must fail closed both on accept & on next batch creation.
        BatchSnapshotRowViewModel dirtyRow = vm.Snapshots.First(s => s.ContainsUnacceptedRevisions);
        vm.SelectedSnapshot = dirtyRow;
        var acceptDirty = vm.ExecuteAcceptSelectedSnapshot();
        Assert.False(acceptDirty.Succeeded);
        Assert.Contains(BlockReason.PreExistingRevisionsRequireBaseline, acceptDirty.BlockReasons);

        var batchDirty = vm.ExecuteCreateNextBatch();
        Assert.False(batchDirty.Succeeded);
        Assert.Contains(BlockReason.PreExistingRevisionsRequireBaseline, batchDirty.BlockReasons);
        Assert.True(vm.IsBlocked);

        // Selecting unaccepted draft snapshot must fail closed without explicit acceptance.
        BatchSnapshotRowViewModel draftRow = vm.Snapshots.First(s => !s.IsExplicitlyAccepted && !s.ContainsUnacceptedRevisions && s.Snapshot.Status == BatchSnapshotStatus.Draft && s.Snapshot.ParentBatchId is null);
        vm.SelectedSnapshot = draftRow;
        var batchDraft = vm.ExecuteCreateNextBatch();
        Assert.False(batchDraft.Succeeded);
        Assert.Contains(BlockReason.UnacceptedBaselineSnapshot, batchDraft.BlockReasons);

        // Rollback back to the accepted baseline snapshot restores clean state & writes SQLite audit trail.
        BatchSnapshotRowViewModel acceptedRow = vm.Snapshots.First(s => s.SnapshotLabel == "v2025-Accepted-Baseline");
        vm.SelectedSnapshot = acceptedRow;
        vm.RollbackReasonInput = "Verify deterministic rollback in Desktop ViewModel test";
        var rbRes = vm.ExecuteRollbackToSelected();
        Assert.True(rbRes.Succeeded, string.Join("; ", rbRes.Errors));
        Assert.False(vm.IsBlocked);
        Assert.Single(services.ProjectRepository.GetSnapshotRollbacks(vm.ProjectId));
        Assert.Contains(services.ProjectRepository.GetAuditEvents(vm.ProjectId), e => e.Action == "BATCH_SNAPSHOT_ROLLED_BACK");

        string ledgerJson = Path.Combine(_rootDir, "pricing-ledger.json");
        string auditJson = Path.Combine(_rootDir, "batch-audit.json");
        vm.ExportLedgerAndAuditJson(ledgerJson, auditJson);
        Assert.True(File.Exists(ledgerJson));
        Assert.True(File.Exists(auditJson));

        // Input fixtures remain byte-identical.
        Assert.Equal(hashes["old_en.docx"], _hasher.ComputeSha256(Path.Combine(s08Dir, "old_en.docx")));
        Assert.Equal(hashes["new_zh.docx"], _hasher.ComputeSha256(Path.Combine(s08Dir, "new_zh.docx")));
    }

    [Fact]
    public void StaBatchReusePricingView_And_MainWindow_RenderCleanScreenshots()
    {
        string s08Dir = Path.Combine(_rootDir, "s08-ui");
        SyntheticFixtureGenerator.GenerateS08AlignFixtures(s08Dir);
        string wsDir = Path.Combine(_rootDir, "ws-ui");
        string viewPng = Path.Combine(_rootDir, "t18-view.png");
        string mainPng = Path.Combine(_rootDir, "t18-main.png");
        Exception? staEx = null;

        var thread = new Thread(() =>
        {
            try
            {
                var shell = new MainShellViewModel(DesktopServiceFactory.CreateImportOrchestrator());
                var window = new MainWindow(shell);
                shell.LoadBatchPricingDemo(s08Dir, wsDir);
                Assert.True(shell.IsPricingActive);
                Assert.False(shell.BatchReusePricingViewModel.IsBlocked);

                WindowScreenshotService.CaptureToPng(window, mainPng, 1480, 900);
                window.Close();

                var standalone = new Window
                {
                    Title = "DeltaCAT — Next-Batch Reuse & Diff Pricing",
                    Content = new BatchReusePricingView { DataContext = shell.BatchReusePricingViewModel },
                    Width = 1480,
                    Height = 900
                };
                WindowScreenshotService.CaptureToPng(standalone, viewPng, 1480, 900);
                standalone.Close();
            }
            catch (Exception ex)
            {
                staEx = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        Assert.Null(staEx);
        Assert.True(File.Exists(mainPng));
        Assert.True(new FileInfo(mainPng).Length > 10_000);
        Assert.True(File.Exists(viewPng));
        Assert.True(new FileInfo(viewPng).Length > 10_000);
    }
}
