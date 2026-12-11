namespace DeltaCAT.Domain;

public enum DocumentRole
{
    old_zh,
    old_en,
    new_zh,
    comparison,
    reference,
    golden_en
}

public static class DocumentRoleParser
{
    private static readonly IReadOnlyDictionary<string, DocumentRole> CanonicalMap =
        new Dictionary<string, DocumentRole>(StringComparer.OrdinalIgnoreCase)
        {
            ["old_zh"] = DocumentRole.old_zh,
            ["old_en"] = DocumentRole.old_en,
            ["new_zh"] = DocumentRole.new_zh,
            ["comparison"] = DocumentRole.comparison,
            ["reference"] = DocumentRole.reference,
            ["golden_en"] = DocumentRole.golden_en
        };

    public static bool TryParse(string? value, out DocumentRole role)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            role = default;
            return false;
        }

        return CanonicalMap.TryGetValue(value.Trim(), out role);
    }

    public static string ToCanonicalString(this DocumentRole role) => role switch
    {
        DocumentRole.old_zh => "old_zh",
        DocumentRole.old_en => "old_en",
        DocumentRole.new_zh => "new_zh",
        DocumentRole.comparison => "comparison",
        DocumentRole.reference => "reference",
        DocumentRole.golden_en => "golden_en",
        _ => throw new ArgumentOutOfRangeException(nameof(role), role, "Unsupported document role.")
    };
}
