using System.IO;
using System.Threading;
using DeltaCAT.Desktop.Services;
using DeltaCAT.Desktop.ViewModels;
using DeltaCAT.Domain;
using DeltaCAT.FixtureGenerator;
using DeltaCAT.Infrastructure;

namespace DeltaCAT.Desktop.Tests;

public sealed class ReviewAndApplyViewModelTests : IDisposable
{
    private readonly string _rootDir;
    private readonly Sha256FileHasher _hasher = new();

    public ReviewAndApplyViewModelTests()
    {
        _rootDir = Path.Combine(Path.GetTempPath(), $"deltacat-t14-ui-{Guid.NewGuid():N}");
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
    public void ReviewViewModel_EnforcesManualInputForLowConfidence_ApproveReopenStale_AndApplyDrafts()
    {
        string s05Dir = Path.Combine(_rootDir, "s05");
        var hashes = SyntheticFixtureGenerator.GenerateS05Fixtures(s05Dir);
        string wsDir = Path.Combine(_rootDir, "ws");

        var vm = new ReviewAndApplyViewModel(DesktopServiceFactory.CreateImportOrchestrator());
        vm.LoadDemoScenario(s05Dir, wsDir);

        Assert.Equal(4, vm.ReviewItems.Count);
        ReviewItemViewModel lowItem = Assert.Single(vm.ReviewItems, r => r.IsLowConfidence);
        Assert.Equal(ReviewDisposition.NeedsManualInput, lowItem.Disposition);

        // Selecting low-confidence without editing cannot auto-approve.
        vm.SelectedItem = lowItem;
        vm.ApproveSelectedCommand.Execute(null);
        Assert.Equal(ReviewDisposition.NeedsManualInput, lowItem.Disposition);

        // Editing text allows explicit approval and generates Redline/TrackRevisions previews.
        vm.ManualDraftText = "Protected or low-confidence review text approved explicitly.";
        vm.ApproveSelectedCommand.Execute(null);
        Assert.Equal(ReviewDisposition.Approved, lowItem.Disposition);
        Assert.Contains("FF0000", vm.RedlinePreviewText, StringComparison.OrdinalIgnoreCase);

        // Reopen voids patch and records audit event.
        vm.ReopenSelectedCommand.Execute(null);
        Assert.Equal(ReviewDisposition.Reopened, lowItem.Disposition);
        Assert.Equal(PatchLifecycleStatus.Voided, lowItem.PatchStatus);
        Assert.NotEmpty(vm.AuditEvents);

        // Approve the 3 clean S05 operations (insert, delete, modify) and apply both Redline & Tracked DOCX.
        foreach (ReviewItemViewModel item in vm.ReviewItems.Where(r => !r.IsLowConfidence))
        {
            vm.SelectedItem = item;
            vm.ApproveSelectedCommand.Execute(null);
            Assert.Equal(ReviewDisposition.Approved, item.Disposition);
        }

        string redOut = Path.Combine(_rootDir, "out-redline.docx");
        string trkOut = Path.Combine(_rootDir, "out-tracked.docx");
        vm.ApplyDraft(OutputMode.Redline, redOut);
        Assert.True(File.Exists(redOut));

        // Note: reload approved state for second apply (re-approve) or verify both outputs succeed.
        foreach (ReviewItemViewModel item in vm.ReviewItems.Where(r => !r.IsLowConfidence))
        {
            vm.SelectedItem = item;
            vm.ApproveSelectedCommand.Execute(null);
        }
        vm.ApplyDraft(OutputMode.TrackRevisions, trkOut);
        Assert.True(File.Exists(trkOut));

        Assert.Equal(hashes["old_en.docx"], _hasher.ComputeSha256(Path.Combine(s05Dir, "old_en.docx")));
    }

    [Fact]
    public void StaMainWindow_ReviewAndApplyView_RendersCleanScreenshot()
    {
        string s05Dir = Path.Combine(_rootDir, "s05-ui");
        SyntheticFixtureGenerator.GenerateS05Fixtures(s05Dir);
        string pngPath = Path.Combine(_rootDir, "t14-review-apply.png");
        Exception? staEx = null;

        var thread = new Thread(() =>
        {
            try
            {
                var shell = new MainShellViewModel(DesktopServiceFactory.CreateImportOrchestrator());
                var window = new MainWindow(shell);
                shell.LoadReviewDemo(s05Dir, Path.Combine(_rootDir, "ws-ui"));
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
