namespace DeltaCAT.Domain;

public enum TermStatus
{
    ExistingConfirmed,
    PendingReview,
    Confirmed,
    ConflictNeedsTranslator,
    Rejected
}

public enum TermProvenance
{
    OldReport,
    ClientGlossary,
    RegulatoryRef,
    AiSuggestion
}

public enum AiSuggestionDecision
{
    Pending,
    Accepted,
    Edited,
    Rejected,
    Blocked
}

public sealed record TermEntry(
    Guid Id,
    Guid ProjectId,
    string SourceTerm,
    string PreferredTargetTerm,
    IReadOnlyList<string> CandidateTranslations,
    string EvidenceLocation,
    string SourceContext,
    TermStatus Status,
    TermProvenance Provenance,
    string? ReferenceSource,
    string? ReferenceVersion,
    string? ReferenceDate,
    bool IsOfficialTranslation,
    DateTimeOffset UpdatedAtUtc,
    string? Notes = null);

public sealed record ProjectAiConsent(
    Guid ProjectId,
    string ConsentedBy,
    DateTimeOffset ConsentedAtUtc,
    string AllowedPayloadScope,
    bool IsActive);

public sealed record AiSuggestionDraft(
    Guid SuggestionId,
    Guid ProjectId,
    string SourceTerm,
    string SnippetSent,
    string SuggestedText,
    string? EditedText,
    AiSuggestionDecision Decision,
    bool WrittenToDocument,
    string PolicyNote,
    DateTimeOffset CreatedAtUtc);

public sealed record AiSuggestionOutcome(
    bool Succeeded,
    BlockReason BlockReason,
    AiSuggestionDraft Draft,
    string Message);

public interface ITermRepository
{
    void SaveTerms(Guid projectId, IEnumerable<TermEntry> terms);
    IReadOnlyList<TermEntry> GetTerms(Guid projectId);
    void SaveAiConsent(ProjectAiConsent consent);
    ProjectAiConsent? GetAiConsent(Guid projectId);
}
