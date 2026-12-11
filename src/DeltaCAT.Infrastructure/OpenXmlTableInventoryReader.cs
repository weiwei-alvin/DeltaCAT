using DeltaCAT.Application;
using DeltaCAT.Domain;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;

namespace DeltaCAT.Infrastructure;

public sealed class OpenXmlTableInventoryReader(
    IDocxSafetyInspector safetyInspector,
    IFileHasher hasher) : ITableInventoryReader
{
    public DocxTableInventoryReport ReadTables(string filePath)
    {
        SafetyValidationResult safety = safetyInspector.Inspect(filePath);
        if (!safety.IsSafe)
        {
            throw new InvalidOperationException(
                $"Cannot inspect tables in unsafe DOCX '{filePath}': {string.Join(", ", safety.BlockReasons)}");
        }

        string fullPath = Path.GetFullPath(filePath);
        string sha256 = hasher.ComputeSha256(fullPath);

        using var stream = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        using WordprocessingDocument doc = WordprocessingDocument.Open(stream, isEditable: false);

        IReadOnlyList<TableInventory> tables = doc.MainDocumentPart?.Document?.Body is Body body
            ? OpenXmlPatchHelper.ReadTableInventories(body)
            : [];

        return new DocxTableInventoryReport(
            FilePath: fullPath,
            FileSha256: sha256,
            Tables: tables);
    }
}
