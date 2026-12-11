using System.Security.Cryptography;
using DeltaCAT.Application;

namespace DeltaCAT.Infrastructure;

public sealed class Sha256FileHasher : IFileHasher
{
    public string ComputeSha256(string filePath)
    {
        using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        byte[] hash = SHA256.HashData(stream);
        return Convert.ToHexStringLower(hash);
    }

    public FileIntegritySnapshot CaptureSnapshot(string filePath)
    {
        var info = new FileInfo(filePath);
        string sha256 = ComputeSha256(filePath);
        return new FileIntegritySnapshot(sha256, info.Length, info.LastWriteTimeUtc);
    }
}
