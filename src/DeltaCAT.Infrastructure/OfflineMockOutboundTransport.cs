using DeltaCAT.Application;

namespace DeltaCAT.Infrastructure;

public sealed class OfflineMockOutboundTransport : IOutboundTransport
{
    public int SendCount { get; private set; }
    public List<(string Endpoint, string Payload)> SentRequests { get; } = [];

    public string Send(string endpoint, string payload)
    {
        SendCount++;
        SentRequests.Add((endpoint, payload));

        string term = payload.Split('|', 2)[0].Trim();
        return term switch
        {
            "公司治理評鑑" => "Corporate Governance Evaluation (unverified AI draft; check G0400022)",
            "永續發展目標" => "Sustainability Goals (dual-track carbon reduction & water conservation)",
            "供應鏈韌性" => "Supply Chain Resilience",
            _ => $"[AI Draft Suggestion] {term}"
        };
    }
}
