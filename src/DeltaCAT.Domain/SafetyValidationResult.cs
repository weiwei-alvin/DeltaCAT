namespace DeltaCAT.Domain;

public sealed record SafetyValidationResult(
    bool IsSafe,
    string Status,
    IReadOnlyList<BlockReason> BlockReasons,
    IReadOnlyList<string> Details,
    string FileSha256,
    long ByteSize)
{
    public static SafetyValidationResult Pass(string fileSha256, long byteSize) =>
        new(
            IsSafe: true,
            Status: "PASS",
            BlockReasons: [],
            Details: [],
            FileSha256: fileSha256,
            ByteSize: byteSize);

    public static SafetyValidationResult Block(
        string fileSha256,
        long byteSize,
        IReadOnlyList<BlockReason> reasons,
        IReadOnlyList<string> details) =>
        new(
            IsSafe: false,
            Status: "BLOCKED",
            BlockReasons: reasons,
            Details: details,
            FileSha256: fileSha256,
            ByteSize: byteSize);
}
