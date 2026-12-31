using AgentMemory.Abstractions.Domain;
using AgentMemory.Core.Memory;
using AgentMemory.Core.Resolution;

namespace AgentMemory.Core.Extraction;

/// <summary>A person mention of a turn with the decision planned for it and whether it was kept as judged a different person (B4a).</summary>
internal sealed record IdentityProofMention(IdentityDecisionWrite Plan, ExtractedEntity Mention, bool KeptAsJudgedDifferent);

/// <summary>
/// <see cref="Abstractions.Options.IdentityProofOptions.Enabled"/> (B-IDENT-1, design 53 section 4.2): the record of each decision the
/// turn saves, its proof class, basis, decider and candidates, written in the turn's identity transaction right after the decision.
/// Read from what today's code decided (<see cref="IdentityProofMapper"/>): no decision, binding or request changes, and no model is called.
/// </summary>
internal sealed partial class IdentityIngestion
{
    private readonly IIdentityProofStore? _proofs;

    /// <summary>Whether this ingestion records why each decision holds.</summary>
    internal bool RecordsProof => Enabled && _configuration.Proof.Enabled && _proofs is not null;

    /// <summary>
    /// Writes the record of one decision this turn saved: <paramref name="saved"/> is the decision as the store holds it (a replay of
    /// a reviewed decision records its reviewed state), <paramref name="plan"/> the plan the turn made for it.
    /// </summary>
    private async Task RecordProofAsync(IdentityDecisionWrite plan, IdentityDecision saved, ExtractionStageResult extraction, string? ownerId,
        CancellationToken cancellationToken)
    {
        if (!RecordsProof || string.IsNullOrEmpty(ownerId) || !_proofs!.IsEnabled || saved.Version is < 1 or > int.MaxValue) return;
        var start = _trace is null ? 0 : IdentityTrace.Start();
        var mention = extraction.ProofMentions?.FirstOrDefault(item => item.Plan.Decision.DecisionId == plan.Decision.DecisionId);
        var input = new IdentityProofInput
        {
            Decision = saved, MatchKey = IdentityMatchKey.For(saved), Candidates = plan.ExpectedCandidates,
            Said = SaidFormOf(extraction.SaidForms, plan), Reference = mention?.Mention.Reference,
            KeptAsJudgedDifferent = mention?.KeptAsJudgedDifferent == true, OwnerId = ownerId,
        };
        var verdict = IdentityProofMapper.Map(input);
        var now = _clock.GetUtcNow();
        var written = await _proofs.SaveAsync(ownerId, new IdentityProofWrite
        {
            DecisionId = saved.DecisionId, Revision = (int)saved.Version, Verdict = verdict,
            SaidCanonical = input.Said?.SaidCanonical, DecidedAtUtc = saved.UpdatedAtUtc, CreatedAtUtc = now,
            Hypotheses = IdentityProofHypotheses.Build(input, verdict),
        }, cancellationToken).ConfigureAwait(false);
        // Codes only: the class and the basis, never the said words.
        if (written && _trace is not null)
            IdentityTrace.Emit(_trace, new IdentityTraceRecord
            {
                Stage = IdentityTraceStage.Identify, Component = "IdentityIngestion.IdentityProof", OwnerId = ownerId,
                SourceId = saved.Context.SourceMessageIds.FirstOrDefault(), MentionKey = saved.ObservationKey, Decision = verdict.ProofClass,
                ReasonCodes = ["proof:" + verdict.ProofClass, "basis:" + verdict.Basis], ChosenEntityId = verdict.ChosenEntityId,
                InputIds = saved.Context.SourceMessageIds, OutputIds = [saved.DecisionId],
                ElapsedMs = IdentityTrace.ElapsedMs(start), TimestampUtc = now,
            });
    }

    /// <summary>The said form of the plan's person mention, found as the mention store finds it; null when the turn kept no said form for it.</summary>
    private static ProofSaidForm? SaidFormOf(SaidFormTurn? turn, IdentityDecisionWrite plan)
    {
        if (turn is null || string.IsNullOrWhiteSpace(turn.Message.Content) || string.IsNullOrWhiteSpace(turn.Message.MessageId)) return null;
        var input = turn.Mentions.FirstOrDefault(item => item.Plan.Decision.DecisionId == plan.Decision.DecisionId);
        var observation = plan.Decision.Observation;
        if (input is null || !string.Equals(observation.Type, "PERSON", StringComparison.OrdinalIgnoreCase) || string.IsNullOrWhiteSpace(observation.Name) ||
            !plan.Decision.Context.SourceMessageIds.Contains(turn.Message.MessageId, StringComparer.Ordinal)) return null;
        var (quoteStart, quoteEnd) = QuoteSpan(turn.Message.Content, input.Mention.Reference?.Quote);
        var said = SaidFormLocator.Locate(turn.Message.Content, quoteStart, quoteEnd, observation.Name, observation.Aliases);
        return new ProofSaidForm(said.Form, said.Located, said.SaidCanonical);
    }
}
