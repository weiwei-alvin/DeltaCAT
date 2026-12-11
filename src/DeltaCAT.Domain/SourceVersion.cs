namespace DeltaCAT.Domain;

public sealed record SourceVersion(
    Guid Id,
    DocumentRole Role,
    string OriginalPath,
    string VaultPath,
    string Sha256,
    long ByteSize,
    DateTimeOffset RegisteredAtUtc,
    string RevisionPolicy = "PreserveBaseline");
