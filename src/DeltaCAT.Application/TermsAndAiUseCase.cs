using System.Text;
using DeltaCAT.Domain;

namespace DeltaCAT.Application;

public static class PendingTermsCsvExporter
{
    private static readonly UTF8Encoding Utf8WithBom = new(encoderShouldEmitUTF8Identifier: true);

    public static void ExportToFile(string outputPath, IEnumerable<TermEntry> terms)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPath);
        ArgumentNullException.ThrowIfNull(terms);

        string fullOut = Path.GetFullPath(outputPath);
        string? dir = Path.GetDirectoryName(fullOut);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        string csv = BuildCsvContent(terms);
        File.WriteAllText(fullOut, csv, Utf8WithBom);
    }

    public static string BuildCsvContent(IEnumerable<TermEntry> terms)
    {
        var sb = new StringBuilder();
        sb.AppendLine("中文,建議英文,舊譯證據位置,上下文,狀態,法規參考版本,法規日期,是否官方譯文");

        foreach (TermEntry t in terms)
        {
            string[] cols =
            [
                EscapeSpreadsheetCell(t.SourceTerm),
                EscapeSpreadsheetCell(t.PreferredTargetTerm),
                EscapeSpreadsheetCell(t.EvidenceLocation),
                EscapeSpreadsheetCell(t.SourceContext),
                EscapeSpreadsheetCell(t.Status.ToString()),
                EscapeSpreadsheetCell(t.ReferenceVersion ?? string.Empty),
                EscapeSpreadsheetCell(t.ReferenceDate ?? string.Empty),
                EscapeSpreadsheetCell(t.IsOfficialTranslation ? "true" : "false")
            ];
            sb.AppendLine(string.Join(",", cols));
        }

        return sb.ToString();
    }

    private static string EscapeSpreadsheetCell(string value)
    {
        string text = value ?? string.Empty;
        if (text.Length > 0 && (text[0] == '=' || text[0] == '+' || text[0] == '-' || text[0] == '@' || text[0] == '\t' || text[0] == '\r'))
        {
            text = "'" + text;
        }

        if (text.Contains(',') || text.Contains('"') || text.Contains('\n') || text.Contains('\r'))
        {
            return $"\"{text.Replace("\"", "\"\"", StringComparison.Ordinal)}\"";
        }

        return text;
    }
}

public sealed class TermsAndAiUseCase(OfflineNetworkGuard networkGuard)
{
    public TermEntry EvaluateTermCandidate(
        Guid projectId,
        string sourceTerm,
        string proposedTranslation,
        string? existingOldReportTranslation,
        string evidenceLocation,
        string sourceContext,
        TermProvenance provenance,
        string? referenceSource = null,
        string? referenceVersion = null,
        string? referenceDate = null,
        bool isOfficialTranslation = false)
    {
        var candidates = new List<string>();
        if (!string.IsNullOrWhiteSpace(existingOldReportTranslation))
        {
            candidates.Add(existingOldReportTranslation.Trim());
        }
        if (!string.IsNullOrWhiteSpace(proposedTranslation) &&
            !candidates.Contains(proposedTranslation.Trim(), StringComparer.Ordinal))
        {
            candidates.Add(proposedTranslation.Trim());
        }

        bool hasExisting = !string.IsNullOrWhiteSpace(existingOldReportTranslation);
        bool conflictsWithOld = hasExisting &&
            !string.IsNullOrWhiteSpace(proposedTranslation) &&
            !string.Equals(existingOldReportTranslation!.Trim(), proposedTranslation.Trim(), StringComparison.OrdinalIgnoreCase);

        TermStatus status;
        string preferred;

        if (conflictsWithOld)
        {
            // Conflicts between existing translation and regulatory/new candidate require translator review.
            status = TermStatus.ConflictNeedsTranslator;
            preferred = existingOldReportTranslation!.Trim();
        }
        else if (hasExisting && provenance == TermProvenance.OldReport)
        {
            status = TermStatus.ExistingConfirmed;
            preferred = existingOldReportTranslation!.Trim();
        }
        else
        {
            status = TermStatus.PendingReview;
            preferred = proposedTranslation.Trim();
        }

        return new TermEntry(
            Id: Guid.NewGuid(),
            ProjectId: projectId,
            SourceTerm: sourceTerm.Trim(),
            PreferredTargetTerm: preferred,
            CandidateTranslations: candidates,
            EvidenceLocation: evidenceLocation,
            SourceContext: sourceContext,
            Status: status,
            Provenance: provenance,
            ReferenceSource: referenceSource,
            ReferenceVersion: referenceVersion,
            ReferenceDate: referenceDate,
            IsOfficialTranslation: isOfficialTranslation,
            UpdatedAtUtc: DateTimeOffset.UtcNow);
    }

    public TermEntry KeepOldTranslation(TermEntry term)
    {
        ArgumentNullException.ThrowIfNull(term);
        string oldChoice = term.CandidateTranslations.FirstOrDefault() ?? term.PreferredTargetTerm;
        return term with
        {
            PreferredTargetTerm = oldChoice,
            Status = TermStatus.Confirmed,
            UpdatedAtUtc = DateTimeOffset.UtcNow
        };
    }

    public TermEntry ConfirmTerm(TermEntry term, string selectedTranslation, bool isOfficialTranslation = false)
    {
        ArgumentNullException.ThrowIfNull(term);
        var updatedCandidates = term.CandidateTranslations.ToList();
        if (!updatedCandidates.Contains(selectedTranslation, StringComparer.Ordinal))
        {
            updatedCandidates.Add(selectedTranslation);
        }

        return term with
        {
            PreferredTargetTerm = selectedTranslation.Trim(),
            CandidateTranslations = updatedCandidates,
            Status = TermStatus.Confirmed,
            IsOfficialTranslation = isOfficialTranslation,
            UpdatedAtUtc = DateTimeOffset.UtcNow
        };
    }

    public TermEntry FlagConflict(TermEntry term, string? note = null)
    {
        ArgumentNullException.ThrowIfNull(term);
        return term with
        {
            Status = TermStatus.ConflictNeedsTranslator,
            Notes = note ?? term.Notes,
            UpdatedAtUtc = DateTimeOffset.UtcNow
        };
    }

    public TermEntry RejectTerm(TermEntry term)
    {
        ArgumentNullException.ThrowIfNull(term);
        return term with
        {
            Status = TermStatus.Rejected,
            UpdatedAtUtc = DateTimeOffset.UtcNow
        };
    }

    public ProjectAiConsent GrantConsent(Guid projectId, string consentedBy, DateTimeOffset consentedAtUtc, string allowedPayloadScope)
    {
        if (string.IsNullOrWhiteSpace(consentedBy))
        {
            throw new ArgumentException("ConsentedBy is required.", nameof(consentedBy));
        }

        return new ProjectAiConsent(
            ProjectId: projectId,
            ConsentedBy: consentedBy.Trim(),
            ConsentedAtUtc: consentedAtUtc,
            AllowedPayloadScope: string.IsNullOrWhiteSpace(allowedPayloadScope) ? "ApprovedSnippetOnly" : allowedPayloadScope.Trim(),
            IsActive: true);
    }

    public ProjectAiConsent RevokeConsent(ProjectAiConsent consent)
    {
        ArgumentNullException.ThrowIfNull(consent);
        return consent with { IsActive = false };
    }

    public AiSuggestionOutcome RequestSuggestion(
        OfflinePolicy policy,
        ProjectAiConsent? consent,
        Guid projectId,
        string sourceTerm,
        string approvedSnippet)
    {
        ArgumentNullException.ThrowIfNull(policy);

        if (consent is null || !consent.IsActive || consent.ProjectId != projectId || string.IsNullOrWhiteSpace(consent.ConsentedBy))
        {
            var blockedDraft = new AiSuggestionDraft(
                Guid.NewGuid(),
                projectId,
                sourceTerm,
                string.Empty,
                string.Empty,
                null,
                AiSuggestionDecision.Blocked,
                WrittenToDocument: false,
                PolicyNote: "Blocked: per-project explicit AI consent is required.",
                CreatedAtUtc: DateTimeOffset.UtcNow);

            return new AiSuggestionOutcome(
                Succeeded: false,
                BlockReason: BlockReason.OfflinePolicyBlocked,
                Draft: blockedDraft,
                Message: "OfflinePolicyBlocked: explicit active per-project consent is required before AI suggestions.");
        }

        OutboundCallResult call = networkGuard.SendSnippetIfAuthorized(
            policy,
            "local-offline-ai://suggestion",
            $"{sourceTerm} | {approvedSnippet}");

        if (!call.Allowed)
        {
            var blockedDraft = new AiSuggestionDraft(
                Guid.NewGuid(),
                projectId,
                sourceTerm,
                string.Empty,
                string.Empty,
                null,
                AiSuggestionDecision.Blocked,
                WrittenToDocument: false,
                PolicyNote: call.Reason,
                CreatedAtUtc: DateTimeOffset.UtcNow);

            return new AiSuggestionOutcome(
                Succeeded: false,
                BlockReason: call.BlockReason,
                Draft: blockedDraft,
                Message: $"{call.BlockReason}: {call.Reason}");
        }

        var draft = new AiSuggestionDraft(
            SuggestionId: Guid.NewGuid(),
            ProjectId: projectId,
            SourceTerm: sourceTerm,
            SnippetSent: approvedSnippet,
            SuggestedText: call.ResponseText ?? string.Empty,
            EditedText: null,
            Decision: AiSuggestionDecision.Pending,
            WrittenToDocument: false,
            PolicyNote: "Suggestion-only draft; AI cannot write DOCX files.",
            CreatedAtUtc: DateTimeOffset.UtcNow);

        return new AiSuggestionOutcome(
            Succeeded: true,
            BlockReason: BlockReason.None,
            Draft: draft,
            Message: "Suggestion returned (not written to document).");
    }

    public AiSuggestionDraft AcceptSuggestion(AiSuggestionDraft draft) =>
        draft with { Decision = AiSuggestionDecision.Accepted, WrittenToDocument = false };

    public AiSuggestionDraft EditSuggestion(AiSuggestionDraft draft, string editedText) =>
        draft with { Decision = AiSuggestionDecision.Edited, EditedText = editedText, WrittenToDocument = false };

    public AiSuggestionDraft RejectSuggestion(AiSuggestionDraft draft) =>
        draft with { Decision = AiSuggestionDecision.Rejected, WrittenToDocument = false };
}
