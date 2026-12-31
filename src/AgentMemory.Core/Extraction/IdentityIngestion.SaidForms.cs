using AgentMemory.Abstractions.Domain;
using AgentMemory.Core.Memory;
using AgentMemory.Core.Resolution;

namespace AgentMemory.Core.Extraction;

/// <summary>
/// <see cref="Abstractions.Options.IdentityProofOptions.Enabled"/> (opt-in, design 53 section 4.1, S1): the said form of each person
/// mention of a turn, found by <see cref="SaidFormLocator"/> and kept as an <c>IdentityMention</c> linked to the message, to the turn's
/// decision and to each fact end that names the person. A lookup in the message: no model call. Nothing reads these records.
/// </summary>
internal sealed partial class IdentityIngestion
{
    private readonly IIdentityMentionStore? _mentions;

    /// <summary>Whether this ingestion keeps the said form of its person mentions.</summary>
    internal bool KeepsSaidForms => Enabled && _configuration.Proof.Enabled && _mentions is not null;

    /// <summary>
    /// The turn's person mentions with the message they were said in, for <see cref="SaveSaidFormsAsync"/>; null when nothing is kept
    /// (the option is off, or the turn is not one owned message).
    /// </summary>
    internal static SaidFormTurn? SaidFormsOf(Message message, IReadOnlyList<SaidFormInput> mentions) =>
        mentions.Count == 0 ? null : new SaidFormTurn(message, mentions);

    /// <summary>
    /// Writes the turn's mentions in its identity transaction, after its facts are bound. Each mention is the person a plan names:
    /// the name as the message says it (the plan's quote when the writer gave one, else the whole message), the name the writer wrote,
    /// the plan's decision and each written fact whose subject or object is that name.
    /// </summary>
    public async Task SaveSaidFormsAsync(SaidFormTurn? turn, FactPersistenceResult persisted, string? ownerId, CancellationToken cancellationToken)
    {
        if (turn is null || string.IsNullOrEmpty(ownerId) || !KeepsSaidForms || !_mentions!.IsEnabled) return;
        var message = turn.Message;
        if (string.IsNullOrWhiteSpace(message.Content) || string.IsNullOrWhiteSpace(message.MessageId) || string.IsNullOrWhiteSpace(message.SessionId)) return;
        var facts = persisted.WrittenFacts.DistinctBy(fact => fact.FactId).ToList();
        var now = _clock.GetUtcNow();
        var role = string.Equals(message.Role, "assistant", StringComparison.OrdinalIgnoreCase) ? "assistant" : "user";
        var writes = new Dictionary<string, SaidMentionWrite>(StringComparer.Ordinal);
        foreach (var input in turn.Mentions)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var observation = input.Plan.Decision.Observation;
            if (!string.Equals(observation.Type, "PERSON", StringComparison.OrdinalIgnoreCase) || string.IsNullOrWhiteSpace(observation.Name) ||
                !input.Plan.Decision.Context.SourceMessageIds.Contains(message.MessageId, StringComparer.Ordinal)) continue;
            var start = _trace is null ? 0 : IdentityTrace.Start();
            var (quoteStart, quoteEnd) = QuoteSpan(message.Content, input.Mention.Reference?.Quote);
            var said = SaidFormLocator.Locate(message.Content, quoteStart, quoteEnd, observation.Name, observation.Aliases);
            var written = MemoryTripleCanonicalizer.CanonicalValue(observation.Name);
            var ends = new List<(string FactId, string Role)>();
            foreach (var fact in facts)
            {
                if (!fact.SourceMessageIds.Contains(message.MessageId, StringComparer.Ordinal)) continue;
                if (MemoryTripleCanonicalizer.CanonicalValue(fact.Subject) == written) ends.Add((fact.FactId, "subject"));
                if (MemoryTripleCanonicalizer.CanonicalValue(fact.Object) == written) ends.Add((fact.FactId, "object"));
            }
            var write = new SaidMentionWrite
            {
                MessageId = message.MessageId, SessionId = message.SessionId, Said = said.Said, SaidCanonical = said.SaidCanonical,
                SaidForm = said.Form, QuoteStart = said.Start, QuoteEnd = said.End, SaidLocated = said.Located,
                Written = observation.Name, WrittenDiffers = said.WrittenDiffers, SpeakerRole = role,
                SaidAtUtc = message.TimestampUtc == default ? null : message.TimestampUtc, CreatedAtUtc = now,
                DecisionId = input.Plan.Decision.DecisionId, FactEnds = ends,
            };
            // One node a message, span and said form: a second mention of the same words keeps the first one's decision and joins its ends.
            var key = $"{write.QuoteStart}:{write.QuoteEnd}:{write.SaidCanonical}";
            writes[key] = writes.TryGetValue(key, out var earlier)
                ? earlier with { FactEnds = [.. earlier.FactEnds.Concat(ends).Distinct()] }
                : write;
            if (_trace is not null) TraceSaidForm(input.Plan, ownerId, message.MessageId, said, start);
        }
        if (writes.Count > 0)
            await _mentions!.SaveAsync(ownerId, [.. writes.Values], cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The span of the writer's quote in the message (exact, then ignoring case), or none.</summary>
    private static (int? Start, int? End) QuoteSpan(string text, string? quote)
    {
        if (string.IsNullOrWhiteSpace(quote)) return (null, null);
        var at = text.IndexOf(quote, StringComparison.Ordinal);
        if (at < 0) at = text.IndexOf(quote, StringComparison.OrdinalIgnoreCase);
        return at < 0 ? (null, null) : (at, at + quote.Length);
    }

    /// <summary>Store step: whether a mention's said form was located, with its form and whether the writer's name differs; codes and ids only.</summary>
    private void TraceSaidForm(IdentityDecisionWrite plan, string ownerId, string messageId, SaidForm said, long start)
    {
        var codes = new List<string>(3) { "said_form:" + said.Form };
        if (said.WrittenDiffers) codes.Add("written_differs");
        if (said.SpanFallback) codes.Add("span_fallback");
        IdentityTrace.Emit(_trace, new IdentityTraceRecord
        {
            Stage = IdentityTraceStage.Store, Component = "SaidFormLocator", OwnerId = ownerId, SourceId = messageId,
            MentionKey = plan.Decision.ObservationKey, Decision = said.Located ? "located" : "unlocated", ReasonCodes = codes,
            InputIds = [messageId], ElapsedMs = IdentityTrace.ElapsedMs(start), TimestampUtc = _clock.GetUtcNow(),
        });
    }
}
