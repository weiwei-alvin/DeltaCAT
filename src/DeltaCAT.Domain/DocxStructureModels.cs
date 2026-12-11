namespace DeltaCAT.Domain;

public sealed record PartRelationship(
    string Id,
    string RelationshipType,
    string TargetUri,
    string TargetMode);

public sealed record PartInventoryEntry(
    string PartUri,
    string ContentType,
    string UncompressedSha256,
    long UncompressedSize,
    bool IsSupportedMainStory,
    IReadOnlyList<PartRelationship> Relationships);

public enum DocxBlockKind
{
    Paragraph,
    Table,
    TableRow,
    TableCell
}

public sealed record RunSpanInfo(
    int StartUtf16,
    int EndUtf16,
    string XmlPath,
    string FormatHash,
    string? ColorHex,
    bool IsBold,
    bool IsItalic,
    string? ProtectedBoundary);

public sealed record DocxBlock(
    string Id,
    string PartUri,
    string StructuralPath,
    DocxBlockKind Kind,
    string Text,
    string TextHash,
    string ContextHash,
    string? StyleId,
    int Ordinal,
    IReadOnlyList<RunSpanInfo> RunSpans,
    int? TableRowIndex = null,
    int? TableColumnIndex = null,
    int? GridSpan = null,
    string? VerticalMerge = null);

public enum UnsupportedBoundaryKind
{
    Header,
    Footer,
    Footnotes,
    Endnotes,
    Comments,
    TextBox,
    Field,
    FloatingObject,
    InlineObject,
    ContentControl,
    DocumentProtection,
    MoveRevision,
    FormattingRevision,
    SectionRevision,
    ParagraphMarkRevision,
    UnknownRevision
}

public sealed record UnsupportedBoundaryFinding(
    UnsupportedBoundaryKind Kind,
    string PartUri,
    string StructuralPath,
    string Description,
    bool IsBlocking);

public sealed record DocxStructureInventory(
    string FilePath,
    string FileSha256,
    long ByteSize,
    IReadOnlyList<PartInventoryEntry> Parts,
    IReadOnlyList<DocxBlock> MainBodyBlocks,
    IReadOnlyList<UnsupportedBoundaryFinding> UnsupportedBoundaries,
    IReadOnlyList<string> SdkValidationErrors);

public sealed record ProjectedBlock(
    string BlockId,
    string StructuralPath,
    DocxBlockKind Kind,
    string OriginalText,
    string LatestText,
    bool HasSimpleInsertions,
    bool HasSimpleDeletions,
    IReadOnlyList<UnsupportedBoundaryFinding> BlockedRevisions);

public sealed record RevisionProjectionResult(
    string FilePath,
    string FileSha256,
    bool HasBlockingRevisions,
    IReadOnlyList<ProjectedBlock> Blocks,
    IReadOnlyList<UnsupportedBoundaryFinding> UnsupportedRevisions);
