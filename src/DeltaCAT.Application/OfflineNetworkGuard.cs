using DeltaCAT.Domain;

namespace DeltaCAT.Application;

public interface IOutboundTransport
{
    string Send(string endpoint, string payload);
}

public sealed record OutboundCallResult(
    bool Allowed,
    BlockReason BlockReason,
    string? ResponseText,
    string Reason);

public sealed record OutboundCallAttempt(
    DateTimeOffset TimestampUtc,
    string Endpoint,
    bool Allowed,
    BlockReason BlockReason);

public sealed class OfflineNetworkGuard(IOutboundTransport transport)
{
    private readonly List<OutboundCallAttempt> _attempts = [];

    public IReadOnlyList<OutboundCallAttempt> Attempts => _attempts;

    public OutboundCallResult SendSnippetIfAuthorized(
        OfflinePolicy policy,
        string endpoint,
        string snippet)
    {
        ArgumentNullException.ThrowIfNull(policy);

        if (!policy.CanPerformOutboundCall())
        {
            _attempts.Add(new OutboundCallAttempt(
                DateTimeOffset.UtcNow,
                endpoint,
                Allowed: false,
                BlockReason.OfflinePolicyBlocked));

            return new OutboundCallResult(
                Allowed: false,
                BlockReason: BlockReason.OfflinePolicyBlocked,
                ResponseText: null,
                Reason: "Outbound network call blocked: offline-by-default policy requires explicit AI consent.");
        }

        string response = transport.Send(endpoint, snippet);
        _attempts.Add(new OutboundCallAttempt(
            DateTimeOffset.UtcNow,
            endpoint,
            Allowed: true,
            BlockReason.None));

        return new OutboundCallResult(
            Allowed: true,
            BlockReason: BlockReason.None,
            ResponseText: response,
            Reason: "Authorized suggestion-only snippet transmission succeeded (AI has no document write authority).");
    }
}
