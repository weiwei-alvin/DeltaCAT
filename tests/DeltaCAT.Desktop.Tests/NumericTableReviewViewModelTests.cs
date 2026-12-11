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

public sealed class NumericTableReviewViewModelTests : IDisposable
{
    private readonly string _rootDir;
    private readonly Sha256FileHasher _hasher = new();

    public NumericTableReviewViewModelTests()
    {
        _rootDir = Path.Combine(Path.GetTempPath(), $"deltacat-t15-ui-{Guid.NewGuid():N}");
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
    public void ViewModel_EnforcesManualConfirmation_ApproveAllExact_ReopenStale_ApplyRedlineAndTracked_AndZeroTmPollution()
    {
        string nDir = Path.Combine(_rootDir, "n01-n12");
        var hashes = SyntheticFixtureGenerator.GenerateN01ToN12Fixtures(nDir);
        string wsDir = Path.Combine(_rootDir, "ws");

        var vm = new NumericTableReviewViewModel(DesktopServiceFactory.CreateImportOrchestrator());
        vm.LoadDemoScenario(nDir, wsDir, "n02");

        Assert.Contains("n02", vm.AvailableCaseIds);
        Assert.Contains("n04", vm.AvailableCaseIds);
        Assert.Contains("n12", vm.AvailableCaseIds);

        NumericTableReviewItemViewModel revItem = Assert.Single(vm.ReviewItems, r => r.SuggestedTargetText == "56,000");
        vm.SelectedItem = revItem;
        Assert.Contains("Operating Revenue", revItem.RowLabelDisplay, StringComparison.Ordinal);
        Assert.Contains("Fiscal Year", revItem.ColumnHeadersDisplay, StringComparison.Ordinal);
        Assert.Contains("2026", revItem.ColumnHeadersDisplay, StringComparison.Ordinal);
        Assert.Contains("gridSpan=2", revItem.MergeSpanDisplay, StringComparison.Ordinal);
        Assert.NotEmpty(vm.EvidenceItems);
        Assert.Contains("Never General TM", revItem.TmRouteDisplay, StringComparison.Ordinal);

        // Approve, Reopen, Re-Approve, Simulate Stale, Re-Approve
        vm.ConfirmSelectedCommand.Execute(null);
        Assert.Equal(NumericReviewDisposition.Approved, revItem.Disposition);
        Assert.Contains("FF0000", vm.RedlinePreviewText, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("w:ins", vm.TrackedPreviewText, StringComparison.OrdinalIgnoreCase);

        vm.ReopenSelectedCommand.Execute(null);
        Assert.Equal(NumericReviewDisposition.Reopened, revItem.Disposition);
        Assert.Equal(PatchLifecycleStatus.Voided, revItem.PatchStatus);

        vm.ConfirmSelectedCommand.Execute(null);
        Assert.Equal(NumericReviewDisposition.Approved, revItem.Disposition);

        vm.SimulateStaleCommand.Execute(null);
        Assert.Equal(NumericReviewDisposition.StaleInvalidated, revItem.Disposition);
        var staleApply = vm.ApplyDraft(OutputMode.Redline, Path.Combine(_rootDir, "n02-stale.docx"));
        Assert.False(staleApply.Succeeded);

        // Reload n02 cleanly and test ApproveAllExact + Redline & Tracked apply + QA + Audit JSON
        vm.LoadDemoScenario(nDir, Path.Combine(_rootDir, "ws2"), "n02");
        vm.ApproveAllExactCommand.Execute(null);

        string n02Red = Path.Combine(_rootDir, "n02-redline.docx");
        var redRes = vm.ApplyDraft(OutputMode.Redline, n02Red, routeVerifiedProseToTm: true);
        Assert.True(redRes.Succeeded, redRes.Message);
        Assert.NotNull(vm.LastQaReport);
        Assert.True(vm.LastQaReport!.Succeeded);
        Assert.True(vm.LastQaReport.ZeroTableNumericTmPollutionVerified);
        Assert.Empty(vm.TmSink.Entries);
        Assert.NotEmpty(vm.QaItems);

        vm.LoadDemoScenario(nDir, Path.Combine(_rootDir, "ws3"), "n02");
        vm.ApproveAllExactCommand.Execute(null);
        string n02Trk = Path.Combine(_rootDir, "n02-tracked.docx");
        var trkRes = vm.ApplyDraft(OutputMode.TrackRevisions, n02Trk, routeVerifiedProseToTm: true);
        Assert.True(trkRes.Succeeded, trkRes.Message);
        Assert.True(vm.LastQaReport!.Succeeded);
        Assert.Empty(vm.TmSink.Entries);

        string auditJson = Path.Combine(_rootDir, "n02-audit.json");
        vm.ExportAuditJson(auditJson);
        Assert.True(File.Exists(auditJson));

        // Switch to N04 ambiguous 115 -> requires explicit checkbox confirmation
        vm.SelectedCaseId = "n04";
        NumericTableReviewItemViewModel n04Item = Assert.Single(vm.ReviewItems);
        Assert.Equal(NumericReviewDisposition.NeedsManualConfirmation, n04Item.Disposition);
        Assert.False(vm.IsExplicitlyConfirmed);

        vm.ConfirmSelectedCommand.Execute(null);
        Assert.Equal(NumericReviewDisposition.NeedsManualConfirmation, n04Item.Disposition);

        vm.IsExplicitlyConfirmed = true;
        vm.EditableTargetText = "115";
        vm.ConfirmSelectedCommand.Execute(null);
        Assert.Equal(NumericReviewDisposition.Approved, n04Item.Disposition);

        // Switch to N12 column mismatch -> Blocked
        vm.SelectedCaseId = "n12";
        Assert.Contains(vm.ReviewItems, r => r.IsBlocked && r.BlockReason == BlockReason.ColumnMismatchBlocked);
        var n12Blocked = vm.ApplyDraft(OutputMode.Redline, Path.Combine(_rootDir, "n12-blocked.docx"));
        Assert.False(n12Blocked.Succeeded);

        // Verify input fixtures untouched
        foreach (var kv in hashes.Where(k => k.Key.EndsWith(".docx", StringComparison.OrdinalIgnoreCase)))
        {
            Assert.Equal(kv.Value, _hasher.ComputeSha256(Path.Combine(nDir, kv.Key)));
        }
    }

    [Fact]
    public void StaUserControl_NumericTableReviewView_RendersCleanly()
    {
        string nDir = Path.Combine(_rootDir, "n01-n12-ui");
        SyntheticFixtureGenerator.GenerateN01ToN12Fixtures(nDir);
        string pngPath = Path.Combine(_rootDir, "t15-numeric-table-review.png");
        Exception? staEx = null;

        var thread = new Thread(() =>
        {
            try
            {
                var vm = new NumericTableReviewViewModel(DesktopServiceFactory.CreateImportOrchestrator());
                vm.LoadDemoScenario(nDir, Path.Combine(_rootDir, "ws-ui"), "n02");
                vm.ApproveAllExactCommand.Execute(null);
                vm.ApplyDraft(OutputMode.Redline, Path.Combine(_rootDir, "n02-ui-redline.docx"));

                var view = new NumericTableReviewView { DataContext = vm };
                var window = new Window
                {
                    Title = "T-15 Numeric & Table Review Preview",
                    Content = view
                };
                WindowScreenshotService.CaptureToPng(window, pngPath, 1480, 900);
                window.Close();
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
        Assert.True(File.Exists(pngPath));
        Assert.True(new FileInfo(pngPath).Length > 10_000);
    }
}
