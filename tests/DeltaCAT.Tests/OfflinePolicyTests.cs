using DeltaCAT.Application;
using DeltaCAT.Domain;

namespace DeltaCAT.Tests;

public sealed class OfflinePolicyTests
{
    private sealed class RecordingOutboundTransport : IOutboundTransport
    {
        public int CallCount { get; private set; }
        public List<(string Endpoint, string Payload)> Calls { get; } = [];

        public string Send(string endpoint, string payload)
        {
            CallCount++;
            Calls.Add((endpoint, payload));
            return "mock-suggestion";
        }
    }

    [Fact]
    public void DefaultOfflinePolicy_BlocksOutboundNetwork_AndDeniesAiWrite()
    {
        OfflinePolicy policy = OfflinePolicy.DefaultOffline();

        Assert.True(policy.IsOfflineDefault);
        Assert.False(policy.AllowOutboundNetwork);
        Assert.False(policy.AiEnabled);
        Assert.False(policy.AiExplicitConsentGranted);
        Assert.False(policy.CanPerformOutboundCall());
        Assert.False(policy.CanAiWriteDocuments);
    }

    [Fact]
    public void OfflineNetworkGuard_DefaultOffline_MakesZeroOutboundCalls()
    {
        var transport = new RecordingOutboundTransport();
        var guard = new OfflineNetworkGuard(transport);
        OfflinePolicy policy = OfflinePolicy.DefaultOffline();

        OutboundCallResult result = guard.SendSnippetIfAuthorized(
            policy,
            "https://ai.example.invalid/suggest",
            "Sample paragraph");

        Assert.False(result.Allowed);
        Assert.Equal(BlockReason.OfflinePolicyBlocked, result.BlockReason);
        Assert.Equal(0, transport.CallCount);
        Assert.Single(guard.Attempts);
        Assert.False(guard.Attempts[0].Allowed);
    }

    [Fact]
    public void ExplicitAiConsent_AllowsOutboundSnippetOnly_NeverDocumentWrite()
    {
        var transport = new RecordingOutboundTransport();
        var guard = new OfflineNetworkGuard(transport);
        OfflinePolicy policy = OfflinePolicy.WithExplicitAiConsent(
            "translator-lead",
            new DateTimeOffset(2026, 12, 9, 0, 0, 0, TimeSpan.Zero));

        Assert.True(policy.CanPerformOutboundCall());
        Assert.False(policy.CanAiWriteDocuments);

        OutboundCallResult result = guard.SendSnippetIfAuthorized(
            policy,
            "https://ai.example.invalid/suggest",
            "Minimal authorized snippet");

        Assert.True(result.Allowed);
        Assert.Equal(BlockReason.None, result.BlockReason);
        Assert.Equal("mock-suggestion", result.ResponseText);
        Assert.Equal(1, transport.CallCount);
    }

    [Fact]
    public void ExplicitAiConsent_RequiresNonEmptyGrantor()
    {
        Assert.Throws<ArgumentException>(() =>
            OfflinePolicy.WithExplicitAiConsent("   ", DateTimeOffset.UtcNow));
    }
}
