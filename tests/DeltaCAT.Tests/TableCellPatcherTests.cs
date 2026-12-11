using DeltaCAT.Application;
using DeltaCAT.Domain;
using DeltaCAT.FixtureGenerator;
using DeltaCAT.Infrastructure;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;

namespace DeltaCAT.Tests;

public sealed class TableCellPatcherTests : IDisposable
{
    private readonly string _rootDir;
    private readonly string _s06Dir;
    private readonly string _sourcePath;
    private readonly string _goldenPath;
    private readonly Sha256FileHasher _hasher = new();
    private readonly DocxSafetyInspector _safety = new();

    public TableCellPatcherTests()
    {
        _rootDir = Path.Combine(Path.GetTempPath(), "deltacat-p0-006-tests-" + Guid.NewGuid().ToString("N"));
        _s06Dir = Path.Combine(_rootDir, "s06");
        SyntheticFixtureGenerator.GenerateS06Fixtures(_s06Dir);
        _sourcePath = Path.Combine(_s06Dir, "old_en.docx");
        _goldenPath = Path.Combine(_s06Dir, "golden_en.docx");
    }

    public void Dispose()
    {
        if (Directory.Exists(_rootDir))
        {
            Directory.Delete(_rootDir, recursive: true);
        }
    }

    [Fact]
    public void S06_TableInventory_CapturesLogicalCoordsGridSpanVMergeNestedAndIrregularTables()
    {
        var reader = new OpenXmlTableInventoryReader(_safety, _hasher);
        DocxTableInventoryReport report = reader.ReadTables(_sourcePath);

        Assert.Equal(3, report.Tables.Count);

        TableInventory t1 = report.Tables[0];
        Assert.False(t1.HasNestedTables);
        Assert.False(t1.HasIrregularGrid);
        Assert.Equal(3, t1.GridColumnCount);
        Assert.Equal([2400L, 2400L, 2400L], t1.GridColumnWidthsDxa);
        Assert.Equal(4, t1.Rows.Count);

        Assert.True(t1.Rows[0].IsHeaderRow);
        Assert.True(t1.Rows[0].CantSplit);
        Assert.Equal(1, t1.Rows[0].Cells[1].LogicalColumnIndex);
        Assert.Equal(2, t1.Rows[0].Cells[1].GridSpan);
        Assert.Equal("D9E1F2", t1.Rows[0].Cells[1].ShadingFill);

        Assert.Equal("restart", t1.Rows[1].Cells[0].VerticalMerge);
        Assert.Equal("continue", t1.Rows[2].Cells[0].VerticalMerge);
        Assert.True(t1.Rows[2].Cells[0].IsMergedContinuation);

        Assert.True(report.Tables[1].HasNestedTables);
        Assert.True(report.Tables[2].HasIrregularGrid);
    }

    [Fact]
    public void S06_ReplaceCellText_Redline_PreservesGridMergedPropertiesAndNonTargetCells()
    {
        var tableReader = new OpenXmlTableInventoryReader(_safety, _hasher);
        var invReader = new OpenXmlDocxInventoryReader(_safety, _hasher);
        DocxTableInventoryReport tables = tableReader.ReadTables(_sourcePath);
        DocxTableInventoryReport goldenTables = tableReader.ReadTables(_goldenPath);
        TableInventory t1 = tables.Tables[0];

        var cell01 = t1.Rows[0].Cells[1];
        var cell10 = t1.Rows[1].Cells[0];
        var cell31 = t1.Rows[3].Cells[1];

        var inv = invReader.ReadInventory(_sourcePath);
        DocxBlock b01 = inv.MainBodyBlocks.Single(b => b.StructuralPath == cell01.ParagraphPaths[0]);
        DocxBlock b10 = inv.MainBodyBlocks.Single(b => b.StructuralPath == cell10.ParagraphPaths[0]);
        DocxBlock b31 = inv.MainBodyBlocks.Single(b => b.StructuralPath == cell31.ParagraphPaths[0]);

        string outPath = Path.Combine(_rootDir, "s06-redline.docx");
        FileIntegritySnapshot preSnap = _hasher.CaptureSnapshot(_sourcePath);

        var plan = new PatchPlan(
            PlanId: Guid.NewGuid(),
            SourceDocxPath: _sourcePath,
            OutputDocxPath: outPath,
            Mode: OutputMode.Redline,
            Patches: [],
            ReplaceCellPatches:
            [
                new ReplaceCellTextPatch(
                    Guid.NewGuid(),
                    new CellLocator("/word/document.xml", t1.TableStructuralPath, 0, 1, 0, cell01.CellHash, b01.TextHash),
                    0, "Merged Period".Length, "Merged Period", "Updated Period"),
                new ReplaceCellTextPatch(
                    Guid.NewGuid(),
                    new CellLocator("/word/document.xml", t1.TableStructuralPath, 1, 0, 0, cell10.CellHash, b10.TextHash),
                    0, "Revenue".Length, "Revenue", "Total Revenue"),
                new ReplaceCellTextPatch(
                    Guid.NewGuid(),
                    new CellLocator("/word/document.xml", t1.TableStructuralPath, 3, 1, 0, cell31.CellHash, b31.TextHash),
                    0, "Target merged cell text".Length, "Target merged cell text", "Updated merged cell text")
            ]);

        var useCase = new ApplyPatchPlanUseCase(_hasher, _safety, new OpenXmlRedlinePatcher(_safety, _hasher));
        PatchExecutionResult result = useCase.Execute(plan);

        FileIntegritySnapshot postSnap = _hasher.CaptureSnapshot(_sourcePath);
        Assert.Equal(preSnap.Sha256, postSnap.Sha256);
        Assert.Equal(preSnap.LastWriteTimeUtc, postSnap.LastWriteTimeUtc);

        Assert.True(result.Succeeded);
        Assert.Equal(3, result.ReplacedCellCount);
        Assert.Empty(result.NewSdkErrors);

        DocxTableInventoryReport outTables = tableReader.ReadTables(outPath);
        TableInventory outT1 = outTables.Tables[0];
        TableInventory goldT1 = goldenTables.Tables[0];

        Assert.Equal(goldT1.GridColumnWidthsDxa, outT1.GridColumnWidthsDxa);
        for (int r = 0; r < goldT1.Rows.Count; r++)
        {
            Assert.Equal(goldT1.Rows[r].IsHeaderRow, outT1.Rows[r].IsHeaderRow);
            Assert.Equal(goldT1.Rows[r].CantSplit, outT1.Rows[r].CantSplit);
            for (int c = 0; c < goldT1.Rows[r].Cells.Count; c++)
            {
                Assert.Equal(goldT1.Rows[r].Cells[c].ParagraphTexts, outT1.Rows[r].Cells[c].ParagraphTexts);
                Assert.Equal(goldT1.Rows[r].Cells[c].GridSpan, outT1.Rows[r].Cells[c].GridSpan);
                Assert.Equal(goldT1.Rows[r].Cells[c].VerticalMerge, outT1.Rows[r].Cells[c].VerticalMerge);
                Assert.Equal(goldT1.Rows[r].Cells[c].WidthDxa, outT1.Rows[r].Cells[c].WidthDxa);
                Assert.Equal(goldT1.Rows[r].Cells[c].ShadingFill, outT1.Rows[r].Cells[c].ShadingFill);
            }
        }

        using var outDoc = WordprocessingDocument.Open(outPath, false);
        Table tbl1 = outDoc.MainDocumentPart!.Document!.Body!.Elements<Table>().First();
        Run updatedHeaderRun = tbl1.Elements<TableRow>().First().Elements<TableCell>().ElementAt(1)
            .Elements<Paragraph>().First().Elements<Run>().Single();
        Assert.NotNull(updatedHeaderRun.RunProperties?.Bold);
        Assert.Equal("FF0000", updatedHeaderRun.RunProperties?.Color?.Val?.Value);
    }

    [Fact]
    public void S06_ReplaceCellText_TrackRevisions_EmitsTrackedRevisionsAndPreservesTableGrid()
    {
        var tableReader = new OpenXmlTableInventoryReader(_safety, _hasher);
        var invReader = new OpenXmlDocxInventoryReader(_safety, _hasher);
        DocxTableInventoryReport tables = tableReader.ReadTables(_sourcePath);
        TableInventory t1 = tables.Tables[0];

        var cell01 = t1.Rows[0].Cells[1];
        var cell10 = t1.Rows[1].Cells[0];
        var cell31 = t1.Rows[3].Cells[1];

        var inv = invReader.ReadInventory(_sourcePath);
        DocxBlock b01 = inv.MainBodyBlocks.Single(b => b.StructuralPath == cell01.ParagraphPaths[0]);
        DocxBlock b10 = inv.MainBodyBlocks.Single(b => b.StructuralPath == cell10.ParagraphPaths[0]);
        DocxBlock b31 = inv.MainBodyBlocks.Single(b => b.StructuralPath == cell31.ParagraphPaths[0]);

        string outPath = Path.Combine(_rootDir, "s06-tracked.docx");
        var plan = new PatchPlan(
            PlanId: Guid.NewGuid(),
            SourceDocxPath: _sourcePath,
            OutputDocxPath: outPath,
            Mode: OutputMode.TrackRevisions,
            Patches: [],
            RevisionAuthor: "DeltaCAT-Tester",
            RevisionTimestampUtc: new DateTimeOffset(2026, 12, 9, 1, 35, 0, TimeSpan.Zero),
            ReplaceCellPatches:
            [
                new ReplaceCellTextPatch(
                    Guid.NewGuid(),
                    new CellLocator("/word/document.xml", t1.TableStructuralPath, 0, 1, 0, cell01.CellHash, b01.TextHash),
                    0, "Merged Period".Length, "Merged Period", "Updated Period"),
                new ReplaceCellTextPatch(
                    Guid.NewGuid(),
                    new CellLocator("/word/document.xml", t1.TableStructuralPath, 1, 0, 0, cell10.CellHash, b10.TextHash),
                    0, "Revenue".Length, "Revenue", "Total Revenue"),
                new ReplaceCellTextPatch(
                    Guid.NewGuid(),
                    new CellLocator("/word/document.xml", t1.TableStructuralPath, 3, 1, 0, cell31.CellHash, b31.TextHash),
                    0, "Target merged cell text".Length, "Target merged cell text", "Updated merged cell text")
            ]);

        var useCase = new ApplyPatchPlanUseCase(_hasher, _safety, new OpenXmlTrackedRevisionPatcher(_safety, _hasher));
        PatchExecutionResult result = useCase.Execute(plan);

        Assert.True(result.Succeeded);
        Assert.True(result.TrackRevisionsSettingEnabled);
        Assert.Equal(3, result.ReplacedCellCount);
        Assert.Equal(3, result.EmittedInsertionCount);
        Assert.Equal(3, result.EmittedDeletionCount);
        Assert.Empty(result.NewSdkErrors);

        RevisionProjectionResult proj = new OpenXmlRevisionProjector(_safety, _hasher).ProjectRevisions(outPath);
        Assert.False(proj.HasBlockingRevisions);
        Assert.Contains(proj.Blocks, b => b.OriginalText == "Merged Period" && b.LatestText == "Updated Period");
        Assert.Contains(proj.Blocks, b => b.OriginalText == "Revenue" && b.LatestText == "Total Revenue");
        Assert.Contains(proj.Blocks, b => b.OriginalText == "Target merged cell text" && b.LatestText == "Updated merged cell text");
    }

    [Fact]
    public void S06_NestedTable_IrregularGrid_StructureEdit_AndStaleCellHash_AreBlocked()
    {
        var tableReader = new OpenXmlTableInventoryReader(_safety, _hasher);
        DocxTableInventoryReport tables = tableReader.ReadTables(_sourcePath);
        var useCase = new ApplyPatchPlanUseCase(_hasher, _safety, new OpenXmlRedlinePatcher(_safety, _hasher));

        // 1. Nested table
        TableInventory t2 = tables.Tables[1];
        var t2Cell = t2.Rows[0].Cells[1];
        string outNested = Path.Combine(_rootDir, "blocked-nested.docx");
        PatchExecutionResult nestedRes = useCase.Execute(new PatchPlan(
            Guid.NewGuid(), _sourcePath, outNested, OutputMode.Redline, [],
            ReplaceCellPatches:
            [
                new ReplaceCellTextPatch(Guid.NewGuid(),
                    new CellLocator("/word/document.xml", t2.TableStructuralPath, 0, 1, 0, t2Cell.CellHash, "deadbeef"),
                    0, 5, "Outer", "Inner")
            ]));
        Assert.False(nestedRes.Succeeded);
        Assert.Contains(BlockReason.NestedTableUnsupported, nestedRes.BlockReasons);
        Assert.False(File.Exists(outNested));

        // 2. Irregular grid (gridBefore=1)
        TableInventory t3 = tables.Tables[2];
        var t3Cell = t3.Rows[0].Cells[0];
        string outIrreg = Path.Combine(_rootDir, "blocked-irreg.docx");
        PatchExecutionResult irregRes = useCase.Execute(new PatchPlan(
            Guid.NewGuid(), _sourcePath, outIrreg, OutputMode.Redline, [],
            ReplaceCellPatches:
            [
                new ReplaceCellTextPatch(Guid.NewGuid(),
                    new CellLocator("/word/document.xml", t3.TableStructuralPath, 0, t3Cell.LogicalColumnIndex, 0, t3Cell.CellHash, "deadbeef"),
                    0, 5, "Shift", "Fixed")
            ]));
        Assert.False(irregRes.Succeeded);
        Assert.Contains(BlockReason.IrregularTableGrid, irregRes.BlockReasons);
        Assert.False(File.Exists(outIrreg));

        // 3. Structural edit request
        TableInventory t1 = tables.Tables[0];
        string outStruct = Path.Combine(_rootDir, "blocked-struct.docx");
        PatchExecutionResult structRes = useCase.Execute(new PatchPlan(
            Guid.NewGuid(), _sourcePath, outStruct, OutputMode.Redline, [],
            TableStructureEdits: [new TableStructureEditRequest(Guid.NewGuid(), t1.TableStructuralPath, "MergeCells")]));
        Assert.False(structRes.Succeeded);
        Assert.Contains(BlockReason.TableStructureUpdateBlocked, structRes.BlockReasons);
        Assert.False(File.Exists(outStruct));

        // 4. Stale cell hash
        var t1Cell = t1.Rows[0].Cells[0];
        string outStale = Path.Combine(_rootDir, "blocked-stale.docx");
        PatchExecutionResult staleRes = useCase.Execute(new PatchPlan(
            Guid.NewGuid(), _sourcePath, outStale, OutputMode.Redline, [],
            ReplaceCellPatches:
            [
                new ReplaceCellTextPatch(Guid.NewGuid(),
                    new CellLocator("/word/document.xml", t1.TableStructuralPath, 0, 0, 0, "0000stalehash", "0000stale"),
                    0, 6, "Metric", "KPI")
            ]));
        Assert.False(staleRes.Succeeded);
        Assert.Contains(BlockReason.StaleLocator, staleRes.BlockReasons);
        Assert.False(File.Exists(outStale));
    }
}
