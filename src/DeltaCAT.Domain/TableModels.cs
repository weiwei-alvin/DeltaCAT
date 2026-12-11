namespace DeltaCAT.Domain;

public sealed record TableCellInfo(
    int LogicalRowIndex,
    int LogicalColumnIndex,
    int PhysicalCellIndex,
    int GridSpan,
    string? VerticalMerge,
    bool IsMergedContinuation,
    string CellStructuralPath,
    string CellHash,
    IReadOnlyList<string> ParagraphPaths,
    IReadOnlyList<string> ParagraphTexts,
    long? WidthDxa,
    string? ShadingFill);

public sealed record TableRowInfo(
    int RowIndex,
    bool IsHeaderRow,
    bool CantSplit,
    int GridBefore,
    int GridAfter,
    IReadOnlyList<TableCellInfo> Cells);

public sealed record TableInventory(
    string TableStructuralPath,
    int TableIndex,
    int GridColumnCount,
    IReadOnlyList<long> GridColumnWidthsDxa,
    bool HasNestedTables,
    bool HasIrregularGrid,
    string? IrregularReason,
    IReadOnlyList<TableRowInfo> Rows);

public sealed record DocxTableInventoryReport(
    string FilePath,
    string FileSha256,
    IReadOnlyList<TableInventory> Tables);

public sealed record CellLocator(
    string PartUri,
    string TableStructuralPath,
    int LogicalRowIndex,
    int LogicalColumnIndex,
    int ParagraphIndex,
    string ExpectedCellHash,
    string ExpectedTextHash);

public sealed record ReplaceCellTextPatch(
    Guid PatchId,
    CellLocator Locator,
    int StartUtf16,
    int EndUtf16,
    string ExpectedOriginalSlice,
    string ReplacementText,
    ColorConflictPolicy ConflictPolicy = ColorConflictPolicy.Block);

public sealed record TableStructureEditRequest(
    Guid PatchId,
    string TableStructuralPath,
    string RequestedOperation);
