using DeltaCAT.Application;
using DeltaCAT.Domain;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;

namespace DeltaCAT.Infrastructure;

public sealed class OpenXmlImageInventoryReader(
    IDocxSafetyInspector safetyInspector,
    IFileHasher hasher) : IImageInventoryReader
{
    public DocxImageInventoryReport ReadImages(string filePath)
    {
        SafetyValidationResult safety = safetyInspector.Inspect(filePath);
        if (!safety.IsSafe)
        {
            throw new InvalidOperationException(
                $"Cannot inspect images in unsafe DOCX '{filePath}': {string.Join(", ", safety.BlockReasons)}");
        }

        string fullPath = Path.GetFullPath(filePath);
        string sha256 = hasher.ComputeSha256(fullPath);

        using var stream = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        using WordprocessingDocument doc = WordprocessingDocument.Open(stream, isEditable: false);

        MainDocumentPart? mainPart = doc.MainDocumentPart;
        Body? body = mainPart?.Document?.Body;
        if (mainPart is null || body is null)
        {
            return new DocxImageInventoryReport(fullPath, sha256, [], []);
        }

        var (drawings, mediaParts) = OpenXmlPatchHelper.InspectBodyDrawings(mainPart, body);
        return new DocxImageInventoryReport(fullPath, sha256, drawings, mediaParts);
    }
}
