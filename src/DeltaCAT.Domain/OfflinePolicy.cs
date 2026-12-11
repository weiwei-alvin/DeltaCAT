namespace DeltaCAT.Domain;

public sealed record OfflinePolicy
{
    public bool IsOfflineDefault { get; }
    public bool AllowOutboundNetwork { get; }
    public bool AiEnabled { get; }
    public bool AiExplicitConsentGranted { get; }
    public string? ConsentGrantedBy { get; }
    public DateTimeOffset? ConsentGrantedAtUtc { get; }
    public bool CanAiWriteDocuments => false;

    private OfflinePolicy(
        bool isOfflineDefault,
        bool allowOutboundNetwork,
        bool aiEnabled,
        bool aiExplicitConsentGranted,
        string? consentGrantedBy,
        DateTimeOffset? consentGrantedAtUtc)
    {
        IsOfflineDefault = isOfflineDefault;
        AllowOutboundNetwork = allowOutboundNetwork;
        AiEnabled = aiEnabled;
        AiExplicitConsentGranted = aiExplicitConsentGranted;
        ConsentGrantedBy = consentGrantedBy;
        ConsentGrantedAtUtc = consentGrantedAtUtc;
    }

    public static OfflinePolicy DefaultOffline() =>
        new(
            isOfflineDefault: true,
            allowOutboundNetwork: false,
            aiEnabled: false,
            aiExplicitConsentGranted: false,
            consentGrantedBy: null,
            consentGrantedAtUtc: null);

    public static OfflinePolicy WithExplicitAiConsent(string grantedBy, DateTimeOffset grantedAtUtc)
    {
        if (string.IsNullOrWhiteSpace(grantedBy))
        {
            throw new ArgumentException("Consent grantor must be provided.", nameof(grantedBy));
        }

        return new(
            isOfflineDefault: true,
            allowOutboundNetwork: true,
            aiEnabled: true,
            aiExplicitConsentGranted: true,
            consentGrantedBy: grantedBy.Trim(),
            consentGrantedAtUtc: grantedAtUtc);
    }

    public bool CanPerformOutboundCall() =>
        AllowOutboundNetwork &&
        AiEnabled &&
        AiExplicitConsentGranted &&
        !string.IsNullOrWhiteSpace(ConsentGrantedBy);
}
