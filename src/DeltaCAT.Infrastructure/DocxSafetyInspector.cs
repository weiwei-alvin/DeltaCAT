using System.IO.Compression;
using System.Xml;
using DeltaCAT.Application;
using DeltaCAT.Domain;

namespace DeltaCAT.Infrastructure;

public sealed record DocxSafetyLimits(
    int MaxEntries = 4096,
    long MaxEntryUncompressedBytes = 50L * 1024 * 1024,
    long MaxTotalUncompressedBytes = 100L * 1024 * 1024,
    double MaxCompressionRatio = 100.0,
    long RatioCheckMinBytes = 1024 * 1024);

public sealed class DocxSafetyInspector : IDocxSafetyInspector
{
    private static readonly byte[] Ole2Magic = [0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1];
    private static readonly byte[] ZipLocalHeaderMagic = [0x50, 0x4B, 0x03, 0x04];
    private static readonly byte[] ZipEmptyMagic = [0x50, 0x4B, 0x05, 0x06];
    private static readonly byte[] ZipSpannedMagic = [0x50, 0x4B, 0x07, 0x08];

    private readonly Sha256FileHasher _hasher = new();
    private readonly DocxSafetyLimits _limits;

    public DocxSafetyInspector(DocxSafetyLimits? limits = null)
    {
        _limits = limits ?? new DocxSafetyLimits();
    }

    public SafetyValidationResult Inspect(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
        {
            return SafetyValidationResult.Block(
                string.Empty,
                0,
                [BlockReason.FileNotFound],
                [$"File not found: {filePath}"]);
        }

        var fileInfo = new FileInfo(filePath);
        long byteSize = fileInfo.Length;
        string sha256 = _hasher.ComputeSha256(filePath);

        if (byteSize == 0)
        {
            return SafetyValidationResult.Block(
                sha256,
                0,
                [BlockReason.EmptyFile],
                ["File is empty (0 bytes)."]);
        }

        byte[] header = new byte[Math.Min(8, byteSize)];
        using (var headerStream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            int read = headerStream.Read(header, 0, header.Length);
            if (read < header.Length)
            {
                return SafetyValidationResult.Block(
                    sha256,
                    byteSize,
                    [BlockReason.IoError],
                    ["Unable to read file header."]);
            }
        }

        if (header.Length >= 8 && header.AsSpan(0, 8).SequenceEqual(Ole2Magic))
        {
            return SafetyValidationResult.Block(
                sha256,
                byteSize,
                [BlockReason.EncryptedOle2],
                ["OLE2 compound file signature detected (encrypted or legacy binary Office document)."]);
        }

        if (!StartsWithZipMagic(header))
        {
            return SafetyValidationResult.Block(
                sha256,
                byteSize,
                [BlockReason.NotADocx],
                ["File does not have a valid DOCX/ZIP package signature."]);
        }

        var reasons = new List<BlockReason>();
        var details = new List<string>();

        try
        {
            using var zipStream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read);
            using var archive = new ZipArchive(zipStream, ZipArchiveMode.Read, leaveOpen: false);

            if (archive.Entries.Count > _limits.MaxEntries)
            {
                reasons.Add(BlockReason.ZipBombLimitExceeded);
                details.Add($"Entry count {archive.Entries.Count} exceeds limit {_limits.MaxEntries}.");
            }

            long totalStreamedBytes = 0;
            bool hasContentTypes = false;
            bool hasRootRels = false;
            bool hasWordDocument = false;

            foreach (ZipArchiveEntry entry in archive.Entries)
            {
                string fullName = entry.FullName;

                if (IsZipSlipPath(fullName))
                {
                    reasons.Add(BlockReason.ZipSlipPathTraversal);
                    details.Add($"Unsafe ZIP entry path traversal detected: '{fullName}'.");
                    continue;
                }

                string normalized = NormalizeEntryPath(fullName);
                if (IsMacroPart(normalized))
                {
                    reasons.Add(BlockReason.EmbeddedMacro);
                    details.Add($"Embedded macro artifact detected: '{normalized}'.");
                }

                if (string.Equals(normalized, "[Content_Types].xml", StringComparison.OrdinalIgnoreCase))
                {
                    hasContentTypes = true;
                }
                else if (string.Equals(normalized, "_rels/.rels", StringComparison.OrdinalIgnoreCase))
                {
                    hasRootRels = true;
                }
                else if (string.Equals(normalized, "word/document.xml", StringComparison.OrdinalIgnoreCase))
                {
                    hasWordDocument = true;
                }

                if (entry.Length > _limits.MaxEntryUncompressedBytes)
                {
                    reasons.Add(BlockReason.ZipBombLimitExceeded);
                    details.Add($"Entry '{normalized}' declared size {entry.Length} exceeds max {_limits.MaxEntryUncompressedBytes}.");
                    continue;
                }

                if (IsRatioExceeded(entry.Length, entry.CompressedLength))
                {
                    reasons.Add(BlockReason.ZipBombLimitExceeded);
                    details.Add($"Entry '{normalized}' compression ratio exceeds {_limits.MaxCompressionRatio}:1.");
                    continue;
                }

                bool inspectXml = normalized.EndsWith(".xml", StringComparison.OrdinalIgnoreCase) ||
                                  normalized.EndsWith(".rels", StringComparison.OrdinalIgnoreCase);

                byte[]? xmlBytes = ReadEntryBounded(
                    entry,
                    captureBytes: inspectXml,
                    ref totalStreamedBytes,
                    out bool sizeExceeded);

                if (sizeExceeded)
                {
                    reasons.Add(BlockReason.ZipBombLimitExceeded);
                    details.Add($"Entry '{normalized}' exceeded decompressed size/ratio safety limit.");
                    break;
                }

                if (inspectXml && xmlBytes is not null)
                {
                    InspectXmlEntry(normalized, xmlBytes, reasons, details);
                }
            }

            if (!reasons.Contains(BlockReason.ZipBombLimitExceeded) &&
                (!hasContentTypes || !hasRootRels || !hasWordDocument))
            {
                reasons.Add(BlockReason.NotADocx);
                details.Add("ZIP archive is missing required DOCX parts ([Content_Types].xml, _rels/.rels, or word/document.xml).");
            }
        }
        catch (InvalidDataException ex)
        {
            reasons.Add(BlockReason.InvalidZip);
            details.Add($"Corrupt or invalid ZIP archive: {ex.Message}");
        }
        catch (Exception ex)
        {
            reasons.Add(BlockReason.IoError);
            details.Add($"Failed to inspect package: {ex.Message}");
        }

        if (reasons.Count > 0)
        {
            return SafetyValidationResult.Block(
                sha256,
                byteSize,
                reasons.Distinct().ToArray(),
                details.Distinct().ToArray());
        }

        return SafetyValidationResult.Pass(sha256, byteSize);
    }

    private static bool StartsWithZipMagic(ReadOnlySpan<byte> header)
    {
        if (header.Length < 4)
        {
            return false;
        }

        ReadOnlySpan<byte> prefix = header[..4];
        return prefix.SequenceEqual(ZipLocalHeaderMagic) ||
               prefix.SequenceEqual(ZipEmptyMagic) ||
               prefix.SequenceEqual(ZipSpannedMagic);
    }

    private static string NormalizeEntryPath(string rawPath) =>
        rawPath.Replace('\\', '/').TrimStart('/');

    private static bool IsZipSlipPath(string rawPath)
    {
        if (string.IsNullOrEmpty(rawPath) || rawPath.Contains('\0'))
        {
            return true;
        }

        if (rawPath.StartsWith('/') || rawPath.StartsWith('\\') || rawPath.Contains(':'))
        {
            return true;
        }

        string[] segments = rawPath.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries);
        foreach (string seg in segments)
        {
            if (seg == "..")
            {
                return true;
            }
        }

        string sandboxRoot = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "deltacat-zip-sandbox"))
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        string combined = Path.GetFullPath(Path.Combine(sandboxRoot, rawPath.Replace('/', Path.DirectorySeparatorChar)));
        return !combined.StartsWith(sandboxRoot, StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsMacroPart(string normalizedPath) =>
        normalizedPath.EndsWith("vbaProject.bin", StringComparison.OrdinalIgnoreCase) ||
        normalizedPath.EndsWith("vbaData.xml", StringComparison.OrdinalIgnoreCase) ||
        (normalizedPath.StartsWith("word/vba", StringComparison.OrdinalIgnoreCase) &&
         normalizedPath.EndsWith(".bin", StringComparison.OrdinalIgnoreCase));

    private bool IsRatioExceeded(long uncompressedBytes, long compressedBytes)
    {
        if (uncompressedBytes <= _limits.RatioCheckMinBytes || compressedBytes <= 0)
        {
            return false;
        }

        return (double)uncompressedBytes / compressedBytes > _limits.MaxCompressionRatio;
    }

    private byte[]? ReadEntryBounded(
        ZipArchiveEntry entry,
        bool captureBytes,
        ref long totalStreamedBytes,
        out bool exceeded)
    {
        exceeded = false;
        using Stream stream = entry.Open();
        using var capture = captureBytes ? new MemoryStream() : null;

        byte[] buffer = new byte[81920];
        long entryBytes = 0;
        int read;
        while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
        {
            entryBytes += read;
            totalStreamedBytes += read;

            if (entryBytes > _limits.MaxEntryUncompressedBytes ||
                totalStreamedBytes > _limits.MaxTotalUncompressedBytes ||
                IsRatioExceeded(entryBytes, entry.CompressedLength))
            {
                exceeded = true;
                return null;
            }

            capture?.Write(buffer, 0, read);
        }

        return capture?.ToArray();
    }

    private static void InspectXmlEntry(
        string normalizedPath,
        byte[] xmlBytes,
        List<BlockReason> reasons,
        List<string> details)
    {
        var settings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            IgnoreComments = true,
            IgnoreWhitespace = true,
            MaxCharactersFromEntities = 1024
        };

        try
        {
            using var ms = new MemoryStream(xmlBytes, writable: false);
            using var reader = XmlReader.Create(ms, settings);

            bool isRels = normalizedPath.EndsWith(".rels", StringComparison.OrdinalIgnoreCase);
            bool isContentTypes = string.Equals(normalizedPath, "[Content_Types].xml", StringComparison.OrdinalIgnoreCase);

            while (reader.Read())
            {
                if (reader.NodeType != XmlNodeType.Element)
                {
                    continue;
                }

                if (isRels && string.Equals(reader.LocalName, "Relationship", StringComparison.Ordinal))
                {
                    string? targetMode = reader.GetAttribute("TargetMode");
                    string? target = reader.GetAttribute("Target");
                    string? relType = reader.GetAttribute("Type");

                    bool isExternal = string.Equals(targetMode, "External", StringComparison.OrdinalIgnoreCase) ||
                                      IsExternalTargetUri(target);

                    // Plain hyperlinks are inert references, not loaded content:
                    // allow hyperlink relationships to http/https/mailto targets.
                    // Every other external relationship (attachedTemplate,
                    // external image/object, altChunk, oleObject, ...) can make
                    // Word fetch or embed outside content and stays blocked.
                    if (isExternal && !IsAllowedHyperlink(relType, target))
                    {
                        reasons.Add(BlockReason.UnsafeExternalRelationship);
                        details.Add($"External relationship blocked in '{normalizedPath}': Type='{relType}'.");
                    }
                }
                else if (isContentTypes &&
                         (string.Equals(reader.LocalName, "Override", StringComparison.Ordinal) ||
                          string.Equals(reader.LocalName, "Default", StringComparison.Ordinal)))
                {
                    string? contentType = reader.GetAttribute("ContentType");
                    if (!string.IsNullOrWhiteSpace(contentType) &&
                        (contentType.Contains("vbaProject", StringComparison.OrdinalIgnoreCase) ||
                         contentType.Contains("macroEnabled", StringComparison.OrdinalIgnoreCase)))
                    {
                        reasons.Add(BlockReason.EmbeddedMacro);
                        details.Add($"Macro content type declared in '{normalizedPath}': '{contentType}'.");
                    }
                }
            }
        }
        catch (XmlException ex)
        {
            if (ex.Message.Contains("DTD", StringComparison.OrdinalIgnoreCase))
            {
                reasons.Add(BlockReason.UnsafeXmlDtd);
                details.Add($"XML DTD prohibited in '{normalizedPath}': {ex.Message}");
            }
            else
            {
                reasons.Add(BlockReason.InvalidZip);
                details.Add($"Malformed XML in '{normalizedPath}': {ex.Message}");
            }
        }
    }

    private static bool IsAllowedHyperlink(string? relType, string? target)
    {
        if (string.IsNullOrWhiteSpace(relType) ||
            !relType.EndsWith("/hyperlink", StringComparison.OrdinalIgnoreCase) ||
            string.IsNullOrWhiteSpace(target))
        {
            return false;
        }

        return Uri.TryCreate(target.Trim(), UriKind.Absolute, out Uri? uri) &&
               uri.Scheme is "http" or "https" or "mailto";
    }

    private static bool IsExternalTargetUri(string? target)
    {
        if (string.IsNullOrWhiteSpace(target))
        {
            return false;
        }

        string trimmed = target.Trim();
        if (trimmed.StartsWith(@"\\", StringComparison.Ordinal) ||
            trimmed.StartsWith("//", StringComparison.Ordinal))
        {
            return true;
        }

        // A leading "/" is a package-absolute OPC part URI (e.g. the
        // "/word/settings.xml" target the OpenXML SDK writes when a
        // settings part is created), not an external file path. Uri
        // parsing would otherwise misread it as a file:// URI. An
        // explicit TargetMode="External" is still blocked by the caller.
        if (trimmed.StartsWith("/", StringComparison.Ordinal))
        {
            return false;
        }

        return Uri.TryCreate(trimmed, UriKind.Absolute, out Uri? uri) &&
               !string.IsNullOrEmpty(uri.Scheme);
    }
}
