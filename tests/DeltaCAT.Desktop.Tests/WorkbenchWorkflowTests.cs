using System.IO;
using System.Threading;
using DeltaCAT.Desktop.Services;
using DeltaCAT.Desktop.ViewModels;
using DeltaCAT.Domain;
using DeltaCAT.FixtureGenerator;
using DeltaCAT.Infrastructure;

namespace DeltaCAT.Desktop.Tests;

public sealed class WorkbenchWorkflowTests : IDisposable
{
    private readonly string _rootDir;
    private readonly Sha256FileHasher _hasher = new();

    public WorkbenchWorkflowTests()
    {
        _rootDir = Path.Combine(Path.GetTempPath(), $"deltacat-t12-tdd-{Guid.NewGuid():N}");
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
    public void Workbench_LoadsS08Align_SynchronizesFourPanes_Search_AndPrevNextNavigation()
    {
        string s08Dir = Path.Combine(_rootDir, "s08-align");
        var hashes = SyntheticFixtureGenerator.GenerateS08AlignFixtures(s08Dir);

        var wb = new WorkbenchViewModel(DesktopServiceFactory.CreateImportOrchestrator());
        wb.LoadAlignment(
            Path.Combine(s08Dir, "old_zh.docx"),
            Path.Combine(s08Dir, "new_zh.docx"),
            Path.Combine(s08Dir, "old_en.docx"),
            comparisonPath: null,
            excludeSectionsText: "壹、致股東會報告書, I. Letter to Shareholders");

        // 12 original rows plus exactly one uncovered-old-EN warning row.
        var warningRows = wb.AllDiffRows.Where(r => r.Candidate.AlignmentMethod == "UncoveredOldEn").ToList();
        DiffRowViewModel warning = Assert.Single(warningRows);
        Assert.Equal(12, wb.AllDiffRows.Count(r => r.Candidate.AlignmentMethod != "UncoveredOldEn"));
        Assert.Equal(13, wb.AllDiffRows.Count);
        Assert.Equal(13, wb.FilteredDiffRows.Count);
        var initialIds = wb.AllDiffRows.Select(r => r.DiffId).ToArray();
        Assert.Equal(initialIds.OrderBy(x => x), wb.FilteredDiffRows.Select(r => r.DiffId).OrderBy(x => x));

        // Warning row: exact old EN path (w:p[8], not duplicate w:p[7]), no Chinese, blocked, manual review only.
        Assert.Empty(warning.OldZhBlocks);
        Assert.Empty(warning.NewZhBlocks);
        Assert.Equal("/w:document/w:body/w:p[8]", Assert.Single(warning.OldEnBlocks).StructuralPath);
        Assert.Equal(DiffKind.Blocked, warning.Kind);
        Assert.True(warning.IsBlocked);
        Assert.Equal(BlockReason.RequiresManualConfirmation, warning.BlockReason);
        Assert.Equal(AlignmentStatus.NeedsReview, warning.Status);
        Assert.False(warning.CanAutoEmitPatch);
        Assert.Null(warning.Candidate.ProposedPatchLocator);

        Assert.NotEmpty(wb.OldZhPaneBlocks);
        Assert.NotEmpty(wb.NewZhPaneBlocks);
        Assert.NotEmpty(wb.OldEnPaneBlocks);
        Assert.NotEmpty(wb.NewEnPaneBlocks);

        // Excluded, Blocked/Duplicate, Split, Merged, LowConfidence/NeedsReview must all be clearly distinguishable.
        Assert.Contains(wb.AllDiffRows, r => r.Kind == DiffKind.Excluded && r.IsExcluded && !r.CanAutoEmitPatch);
        Assert.Contains(wb.AllDiffRows, r => r.BlockReason == BlockReason.DuplicateParagraphBlocked && r.IsBlocked && !r.CanAutoEmitPatch);
        Assert.Contains(wb.AllDiffRows, r => r.Kind == DiffKind.Split && r.Status == AlignmentStatus.NeedsReview);
        Assert.Contains(wb.AllDiffRows, r => r.Kind == DiffKind.Merged && r.Status == AlignmentStatus.NeedsReview);
        Assert.False(wb.HasSilentAutoApply);

        // Prev / Next navigation synchronizes active selection across all 4 panes.
        DiffRowViewModel? initial = wb.SelectedDiffRow;
        Assert.NotNull(initial);
        wb.NextDiffCommand.Execute(null);
        Assert.NotEqual(initial!.DiffId, wb.SelectedDiffRow!.DiffId);
        Assert.True(wb.OldZhPaneBlocks.Any(b => b.IsSelected) || wb.NewZhPaneBlocks.Any(b => b.IsSelected));

        wb.PreviousDiffCommand.Execute(null);
        Assert.Equal(initial.DiffId, wb.SelectedDiffRow.DiffId);

        // Search filters diff queue cleanly.
        wb.SearchText = "56億元";
        DiffRowViewModel match = Assert.Single(wb.FilteredDiffRows);
        Assert.Equal(DiffKind.Modified, match.Kind);
        Assert.Contains(wb.NewZhPaneBlocks, b => b.IsSelected && b.Text.Contains("56億元", StringComparison.Ordinal));

        wb.SearchText = string.Empty;
        Assert.Equal(13, wb.AllDiffRows.Count);
        Assert.Equal(13, wb.FilteredDiffRows.Count);
        Assert.Equal(initialIds.OrderBy(x => x), wb.FilteredDiffRows.Select(r => r.DiffId).OrderBy(x => x));

        foreach (var kv in hashes)
        {
            Assert.Equal(kv.Value, _hasher.ComputeSha256(Path.Combine(s08Dir, kv.Key)));
        }
    }

    [Fact]
    public void Workbench_ManualRealignment_1ToN_And_NTo1_ConfirmAndUndo_AndRejectExcluded()
    {
        string s08Dir = Path.Combine(_rootDir, "s08-align-manual");
        SyntheticFixtureGenerator.GenerateS08AlignFixtures(s08Dir);

        var wb = new WorkbenchViewModel(DesktopServiceFactory.CreateImportOrchestrator());
        wb.LoadAlignment(
            Path.Combine(s08Dir, "old_zh.docx"),
            Path.Combine(s08Dir, "new_zh.docx"),
            Path.Combine(s08Dir, "old_en.docx"),
            comparisonPath: null,
            excludeSectionsText: "壹、致股東會報告書, I. Letter to Shareholders");

        // 1. 1:N Split manual confirmation + Undo
        DiffRowViewModel splitRow = Assert.Single(wb.AllDiffRows, r => r.Kind == DiffKind.Split);
        wb.SelectedDiffRow = splitRow;
        Assert.Equal(2, wb.SelectableNewZhBlocks.Count(x => x.IsChecked));
        Assert.Single(wb.SelectableOldEnBlocks, x => x.IsChecked);

        wb.NewEnDraftEditorText = "R&D priorities cover AI systems. Automation workflows remain a key focus.";
        wb.ConfirmAlignmentCommand.Execute(null);

        Assert.Equal(AlignmentStatus.Confirmed, splitRow.Status);
        Assert.True(splitRow.IsManuallyConfirmed);
        Assert.Single(splitRow.VerifiedTargetLocators);
        Assert.NotEmpty(wb.AuditTrail);

        // Undo Confirmation reverts status & clears verified locators.
        wb.UndoConfirmationCommand.Execute(null);
        Assert.Equal(AlignmentStatus.NeedsReview, splitRow.Status);
        Assert.False(splitRow.IsManuallyConfirmed);
        Assert.Empty(splitRow.VerifiedTargetLocators);

        // 2. N:1 Merged manual confirmation
        DiffRowViewModel mergedRow = Assert.Single(wb.AllDiffRows, r => r.Kind == DiffKind.Merged);
        wb.SelectedDiffRow = mergedRow;
        Assert.Single(wb.SelectableNewZhBlocks, x => x.IsChecked);
        Assert.Equal(2, wb.SelectableOldEnBlocks.Count(x => x.IsChecked));

        wb.NewEnDraftEditorText = "Sustainability goals are consolidated into dual carbon-reduction and water-conservation tracks.";
        wb.ConfirmAlignmentCommand.Execute(null);

        Assert.Equal(AlignmentStatus.Confirmed, mergedRow.Status);
        Assert.Equal(2, mergedRow.VerifiedTargetLocators.Count);

        // 3. Excluded section confirmation MUST be blocked (cannot mutate excluded section).
        DiffRowViewModel excludedRow = wb.AllDiffRows.First(r => r.Kind == DiffKind.Excluded && r.OldEnBlocks.Count > 0);
        wb.SelectedDiffRow = excludedRow;
        wb.ConfirmAlignmentCommand.Execute(null);
        Assert.Equal(AlignmentStatus.Excluded, excludedRow.Status);
        Assert.False(excludedRow.IsManuallyConfirmed);
        Assert.Contains("ProtectedBoundaryCrossed", wb.ActionFeedback, StringComparison.Ordinal);
    }

    [Fact]
    public void StaMainWindow_WorkbenchNavigation_ResponsiveResize_AndScreenshots_WorkCleanly()
    {
        string s08Dir = Path.Combine(_rootDir, "s08-ui");
        SyntheticFixtureGenerator.GenerateS08AlignFixtures(s08Dir);

        string pngWide = Path.Combine(_rootDir, "wb-1600x960.png");
        string pngCompact = Path.Combine(_rootDir, "wb-1280x800.png");
        Exception? staEx = null;
        int workbenchBindings = 0;

        var thread = new Thread(() =>
        {
            try
            {
                DesktopServices services = DesktopServiceFactory.CreateImportOrchestrator();
                var shellVm = new MainShellViewModel(services);
                var window = new MainWindow(shellVm);
                shellVm.LoadWorkbenchDemo(s08Dir, "壹、致股東會報告書, I. Letter to Shareholders");
                workbenchBindings = window.InputBindings.Count;

                WindowScreenshotService.CaptureToPng(window, pngWide, 1600, 960);
                WindowScreenshotService.CaptureToPng(window, pngCompact, 1280, 800);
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
        Assert.True(workbenchBindings >= 4);
        Assert.True(File.Exists(pngWide));
        Assert.True(File.Exists(pngCompact));
        Assert.True(new FileInfo(pngWide).Length > 10_000);
        Assert.True(new FileInfo(pngCompact).Length > 10_000);
    }
}
