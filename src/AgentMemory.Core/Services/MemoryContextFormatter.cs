using System.Globalization;
using System.Text;
using Microsoft.Extensions.Logging;
using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Options;
using AgentMemory.Core.Security;
using AgentMemory.Core.Services.Projection;

namespace AgentMemory.Core.Services;

/// <summary>
/// Renders a <see cref="RecallResult"/> into a Markdown "Memory Context" block. This presentation
/// logic lives in Core so framework adapters (e.g. the Semantic Kernel plugin) remain thin and do
/// not carry formatting code of their own.
/// </summary>
/// <remarks>
/// #92 Phase 6: entities/facts/preferences/GraphRAG are now delimited (<see cref="RecalledMemoryDelimiter"/>,
/// #92 Phase 1) and individually evaluated by an instruction-like-content admission check (#92 Phase 2/3),
/// bringing the same protections the Agent Framework adapter has had since those phases to any adapter that
/// renders recalled memory as plain text -- previously this formatter had none of them. Recalled
/// conversation history (<see cref="RecallResult"/>'s <c>RecentMessages</c>/<c>RelevantMessages</c>) is
/// admission-checked per item too (#92 Phase 8) but remains intentionally NOT delimited -- this is
/// genuinely recalled transcript rendered as individual conversation lines, not a "memory object" being
/// injected as a separate block -- and its ROLE label is gated (#92 Phase 7): see
/// <see cref="AppendMessages"/>.
/// </remarks>
internal static class MemoryContextFormatter
{
    /// <summary>
    /// Formats the recalled context as Markdown, or returns an empty string when nothing was retrieved.
    /// </summary>
    public static string FormatRecallResult(
        RecallResult result, MemoryContextFormatterOptions? options = null, ILogger? logger = null)
    {
        var opts = options ?? new MemoryContextFormatterOptions();
        // The profile block is not an "item retrieved": it is exactly what answers a question that
        // matched nothing ("what do you know about me?"), so it keeps the context alive on its own.
        var hasProfile = opts.IncludeWorkingMemory && !string.IsNullOrWhiteSpace(result.Context.WorkingMemoryBlock);
        if (result.TotalItemsRetrieved == 0 && !hasProfile)
            return string.Empty;

        var ctx = result.Context;
        var sb = new StringBuilder();
        sb.AppendLine("## Memory Context");
        // 0.6. TotalItemsRetrieved counts SimilarTraces (MemoryService), and no section below renders
        // them, so at stock settings -- RecallOptions.MaxTraces defaults to 3 -- a traces-only recall
        // produced the bare string "## Memory Context": a heading with no body, which reads to the
        // model as "memory was consulted and is empty" rather than "this formatter has no trace
        // section". Measured from here so the guard cannot drift as sections are added.
        var headerLength = sb.Length;

        // Blend policy (plan §12.5): GraphRagOnly / GraphRagThenMemory render the graph block first;
        // all other modes keep it after the memory-derived sections.
        bool graphFirst = ctx.BlendMode is RetrievalBlendMode.GraphRagOnly or RetrievalBlendMode.GraphRagThenMemory;

        // 30.2. Null unless a projection feature was enabled, and every helper below is an identity
        // when it is null -- which is what keeps the off-state byte-identical to every sealed prompt.
        var projection = ctx.Projection;

        // 30.4. Before every probabilistic section: this is the head of the question distribution and
        // is a point-read, not a vector competition.
        if (opts.IncludeWorkingMemory && !string.IsNullOrWhiteSpace(ctx.WorkingMemoryBlock))
        {
            AppendCategory(sb, "profile", "### Profile", 
                ctx.WorkingMemoryBlock!.Split('\n', StringSplitOptions.RemoveEmptyEntries),
                line => line, _ => MemoryTrustLevel.Untrusted, opts, logger);
        }

        // 30.7. Firing renders FIRST, ahead of everything the query asked for. The point of
        // volunteering is prominence: a reminder buried under the relevance-ranked answer to a
        // different question has been delivered and not received. Empty sections append nothing, so a
        // recall with firing off is byte-identical to what it always was.
        AppendCategory(sb, "due", "### Due Now", ctx.DueFacts.Items,
            f => $"- DUE: {f.Subject} {f.Predicate} {f.Object}"
                + (f.ValidFrom is { } from
                    ? $" (valid from {FactDates.Format(from, f.ValidFromPrecision)})"
                    : string.Empty),
            f => f.Metadata.GetTrustLevel(), opts, logger);
        AppendCategory(sb, "expiring", "### Expiring Soon", ctx.ExpiringFacts.Items,
            f => $"- EXPIRING: {f.Subject} {f.Predicate} {f.Object}"
                + (f.ValidUntil is { } until
                    ? $" (until {FactDates.Format(until, f.ValidUntilPrecision)})"
                    : string.Empty),
            f => f.Metadata.GetTrustLevel(), opts, logger);

        // Look-ahead: by date, each fact with its dates. Empty sections append nothing, so an unflagged recall is
        // byte-identical.
        AppendCategory(sb, "window", $"### {LookAheadText.WindowLabel(ctx.ResolvedTimeWindow)}", ctx.WindowFacts.Items,
            f => $"- {f.Subject} {f.Predicate} {f.Object}{FactDates.Suffix(f)}",
            f => f.Metadata.GetTrustLevel(), opts, logger);
        AppendCategory(sb, "upcoming", "### Coming Up", ctx.UpcomingFacts.Items,
            f => $"- {f.Subject} {f.Predicate} {f.Object}{FactDates.Suffix(f)}",
            f => f.Metadata.GetTrustLevel(), opts, logger);
        AppendCategory(sb, "overlapping", "### At The Same Time", ctx.OverlappingFacts.Items,
            f => $"- {f.Subject} {f.Predicate} {f.Object}{FactDates.Suffix(f)}",
            f => f.Metadata.GetTrustLevel(), opts, logger);

        if (graphFirst) AppendGraphRag(sb, ctx.GraphRagContext, opts, logger);
        AppendMessages(sb, "### Recent Messages", ctx.RecentMessages, ctx.SessionId, opts, logger);
        AppendMessages(sb, "### Relevant Past Messages", ctx.RelevantMessages, ctx.SessionId, opts, logger);
        // 36.3. The person's own items under the usual headings; shared ones (only when the recall separated
        // them) under their own, after. Without the flag Shared is empty and nothing changes.
        var (ownEntities, sharedEntities) = SharedKnowledge.Split(ctx, OncePerLine(ctx.RelevantEntities.Items), e => e.OwnerId);
        var (ownFacts, sharedFacts) = SharedKnowledge.Split(
            ctx, ProjectionRenderer.Reorder("facts", ctx.RelevantFacts.Items, f => f.FactId, projection), f => f.OwnerId);
        var (ownPreferences, sharedPreferences) = SharedKnowledge.Split(ctx, ctx.RelevantPreferences.Items, p => p.OwnerId);
        // EVIDENCE-EDITOR (RecallOptions.ContestedEvidenceEditor): the evidence written for this question, in place of the
        // recalled lines it was written from. Empty unless the editor ran, so a recall without it appends nothing.
        AppendCategory(sb, "evidence", "### Evidence", ctx.EditedEvidence, line => "- " + line,
            _ => MemoryTrustLevel.Untrusted, opts, logger);
        AppendCategory(sb, "entities", "### Known Entities", ownEntities, DescribeEntity,
            e => e.Metadata.GetTrustLevel(), opts, logger, projection, e => e.EntityId);
        string DescribeFact(Fact f) => MemoryContextFormatter.DescribeFact(f) + (opts.IncludeDates ? FactDates.Suffix(f) : string.Empty);
        AppendCategory(sb, "facts", "### Known Facts", ownFacts, DescribeFact,
            f => f.Metadata.GetTrustLevel(), opts, logger, projection, f => f.FactId);
        AppendCategory(sb, "preferences", "### User Preferences", ownPreferences, DescribePreference,
            p => p.Metadata.GetTrustLevel(), opts, logger, projection, p => p.PreferenceId);
        var (ownRelationships, sharedRelationships) = SharedKnowledge.Split(ctx, ctx.RelevantRelationships.Items, r => r.Relationship.OwnerId);
        AppendCategory(sb, "relationships", "### Relationships", ownRelationships, r => "- " + SharedKnowledge.Describe(r),
            r => r.Relationship.Metadata.GetTrustLevel(), opts, logger, projection, r => r.Relationship.RelationshipId);
        // A section's preamble ("nothing here matched", a conflict) belongs to the person's own section and is said
        // once; shared items keep their own annotations; an empty shared section is not rendered at all.
        if (sharedEntities.Count > 0)
            AppendCategory(sb, "entities", $"### Entities ({SharedKnowledge.Label})", sharedEntities, DescribeEntity,
                e => e.Metadata.GetTrustLevel(), opts, logger, projection, e => e.EntityId, withPreamble: false);
        if (sharedFacts.Count > 0)
            AppendCategory(sb, "facts", $"### Facts ({SharedKnowledge.Label})", sharedFacts, DescribeFact,
                f => f.Metadata.GetTrustLevel(), opts, logger, projection, f => f.FactId, withPreamble: false);
        if (sharedPreferences.Count > 0)
            AppendCategory(sb, "preferences", $"### Preferences ({SharedKnowledge.Label})", sharedPreferences, DescribePreference,
                p => p.Metadata.GetTrustLevel(), opts, logger, projection, p => p.PreferenceId, withPreamble: false);
        if (sharedRelationships.Count > 0)
            AppendCategory(sb, "relationships", $"### Relationships ({SharedKnowledge.Label})", sharedRelationships, r => "- " + SharedKnowledge.Describe(r),
                r => r.Relationship.Metadata.GetTrustLevel(), opts, logger, projection, r => r.Relationship.RelationshipId, withPreamble: false);
        // Procedural memory was invisible on this formatter, and therefore invisible to Semantic
        // Kernel and to every consumer using Core directly -- while a trace vector search ran on each
        // recall and its results were counted into TotalItemsRetrieved. The tier shipped, was tested
        // against a live database, and could not be seen by two of the four read surfaces.
        //
        // Task AND outcome, never task alone: a recalled procedure that says what was attempted and
        // drops how it went tells the model "you have done this before" and nothing useful -- the
        // product gap 7.6 spent five runs finding. The success mark is three-state because
        // ReasoningTrace.Success is bool? and null means UNRECORDED; collapsing null into failure
        // presents a precedent library in which everything failed, which is worse than showing
        // nothing, because a wrong precedent is acted on and an absent one is investigated.
        AppendCategory(sb, "traces", "### Similar Past Tasks", ctx.SimilarTraces.Items,
            t => $"- [{(t.Success switch { true => "✓", false => "✗", null => "?" })}] {t.Task}"
                + (string.IsNullOrWhiteSpace(t.Outcome) ? string.Empty : $": {t.Outcome}"),
            t => t.Metadata.GetTrustLevel(), opts, logger, projection, t => t.TraceId);
        // 30.8. A stated absence, rendered AFTER the facts section it is about — it explains what is
        // missing from what precedes it, so it has to follow it. Empty unless the probe ran and found
        // something, so an unflagged recall appends nothing.
        AppendCategory(sb, "forgotten", "### No Longer Known", ctx.ForgottenTopics,
            t => $"- I used to know {t.Count} thing(s) about {t.Topic}"
                + (t.AgedOutUtc is { } agedOut
                    ? $", last held {agedOut.UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}"
                    : string.Empty)
                + ". Those details have aged out and are no longer available.",
            // Untrusted: the topic string comes from an extracted fact's subject, so it is user text
            // like any other. Being a statement ABOUT memory does not make it trusted content.
            _ => MemoryTrustLevel.Untrusted, opts, logger);

        if (!graphFirst) AppendGraphRag(sb, ctx.GraphRagContext, opts, logger);
        // Nothing rendered under the heading: say nothing rather than announce an empty section. An
        // empty string is what a caller already handles (the zero-items early return above returns
        // it), so this collapses two indistinguishable states into the one that is honest.
        return sb.Length == headerLength ? string.Empty : sb.ToString().TrimEnd();
    }

    // Evaluates one candidate block's content against instruction-like-content admission (#92 Phase 2),
    // with a trust-level bypass (#92 Phase 3) -- the same per-item granularity rationale as the Agent
    // Framework adapter's Admit: one flagged item must not silently drop other, unrelated items rendered
    // alongside it (callers check per item, not per joined block).
    private static bool Admit(string category, string content, MemoryTrustLevel trustLevel,
        MemoryContextFormatterOptions opts, ILogger? logger)
    {
        // Not delegated to the shared RecalledMemoryAdmission.ShouldAdmit (used by Neo4jTextSearch, which
        // has no logger to plumb through): this call site additionally distinguishes "admitted outright"
        // from "flagged but included under Permissive" for observability, which the shared boolean-only
        // decision doesn't expose -- re-deriving that distinction here would mean evaluating the same
        // checks twice, so this keeps its own self-contained sequence instead.
        if (trustLevel >= opts.MinimumTrustForAdmissionBypass) return true;

        if (!InstructionLikeContentDetector.IsMatch(content)) return true;

        if (!opts.Strict)
        {
            logger?.LogDebug(
                "Recalled memory item in category '{Category}' flagged as instruction-like content " +
                "but included (Strict=false).", category);
            return true;
        }

        logger?.LogWarning(
            "Excluded a recalled memory item in category '{Category}' from context: instruction-like content.",
            category);
        return false;
    }

    private static void AppendGraphRag(
        StringBuilder sb, string? graphRagContext, MemoryContextFormatterOptions opts, ILogger? logger)
    {
        if (string.IsNullOrWhiteSpace(graphRagContext)) return;
        if (!Admit("graphrag", graphRagContext, MemoryTrustLevel.Untrusted, opts, logger)) return;
        sb.AppendLine("### Graph Context");
        sb.AppendLine(RecalledMemoryDelimiter.Wrap("graphrag", graphRagContext));
    }

    // #92 Phase 7 gates a message's ROLE label: a privileged role ("system"/"tool") persisted via a
    // caller-facing tool (memory_store_message, Neo4jMemoryPlugin.AddMessageAsync) must not resurface with
    // its label unchanged unless sufficiently trusted. #92 Phase 8 additionally admission-checks message
    // CONTENT the same way every other category is (Strict excludes instruction-like content; Permissive,
    // the default, still includes it) -- but deliberately does NOT delimit/wrap it like entities/facts/
    // preferences/GraphRAG, since a recalled message renders as an individual conversation-history line
    // here, not a separately-injected memory block; wrapping it in visible tags would make ordinary replayed
    // chat history look bizarre for little added security value once the role itself is gated.
    private static void AppendMessages(
        StringBuilder sb, string heading, MemoryContextSection<Message> section, string sessionId,
        MemoryContextFormatterOptions opts, ILogger? logger)
    {
        if (section.Items.Count == 0) return;
        var lines = new List<string>();
        foreach (var msg in section.Items)
        {
            var trustLevel = msg.Metadata.GetTrustLevel();
            if (!Admit("messages", msg.Content, trustLevel, opts, logger)) continue;
            var effectiveRole = RecalledMessageRoleGate.EffectiveRole(
                msg.Role, trustLevel, opts.MinimumTrustForSystemRole);
            // 36.1. A turn from another session says which day it was said; this session's turns need no date.
            var said = opts.IncludeDates && !string.Equals(msg.SessionId, sessionId, StringComparison.Ordinal)
                ? FactDates.MessagePrefix(msg.TimestampUtc)
                : string.Empty;
            lines.Add($"{said}[{effectiveRole}]: {msg.Content}");
        }
        if (lines.Count == 0) return;
        sb.AppendLine(heading);
        foreach (var line in lines) sb.AppendLine(line);
        sb.AppendLine();
    }

    // Renders a list-shaped category's (entities/facts/preferences) admitted items into one delimited,
    // heading-prefixed block -- mirroring AgentMemory.AgentFramework.Mapping.MafTypeMapper's generic
    // CategoryMessages<T> helper for the same three categories, instead of three near-identical
    // hand-written loops that could silently drift apart.
    /// <summary>
    /// IBP-1: each entity line once. Entities that would render alike (one thing stored as several entities) are shown
    /// once, the first, most relevant, kept; namesakes that differ in type or description keep their own lines.
    /// </summary>
    internal static IReadOnlyList<Entity> OncePerLine(IReadOnlyList<Entity> entities) =>
        entities.Count < 2 ? entities : entities.DistinctBy(EntityLine, StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>The line an entity renders as; two entities with the same line read as one (IBP-1, IBP-1b).</summary>
    internal static string EntityLine(Entity e) => DescribeEntity(e);

    private static string DescribeEntity(Entity e) =>
        string.IsNullOrWhiteSpace(e.Description) ? $"- {e.Name} ({e.Type})" : $"- {e.Name} ({e.Type}) — {e.Description}";

    private static string DescribeFact(Fact f) => DerivedFactRenderer.Append($"- {f.Subject} {f.Predicate} {f.Object}", f);

    private static string DescribePreference(Preference p) => $"- [{p.Category}] {p.PreferenceText}";

    private static void AppendCategory<T>(
        StringBuilder sb, string category, string heading, IReadOnlyList<T> items,
        Func<T, string> describe, Func<T, MemoryTrustLevel> getTrustLevel,
        MemoryContextFormatterOptions opts, ILogger? logger,
        ProjectedContext? projection = null, Func<T, string>? idOf = null, bool withPreamble = true)
    {
        var preamble = withPreamble ? ProjectionRenderer.SectionPreamble(category, projection) : null;
        // A section can be empty of items and still have something to say -- "nothing here matched" is
        // exactly the case where there are no items worth rendering.
        if (items.Count == 0 && preamble is null) return;

        var lines = new List<string>();
        foreach (var item in items)
        {
            var line = describe(item);
            var trustLevel = getTrustLevel(item);
            if (!Admit(category, line, trustLevel, opts, logger)) continue;

            lines.Add(Annotate(category, line, item, trustLevel, opts, logger, projection, idOf));
        }

        if (lines.Count == 0 && preamble is null) return;

        sb.AppendLine(heading);
        var body = preamble is null
            ? string.Join("\n", lines)
            : lines.Count == 0 ? preamble : preamble + "\n" + string.Join("\n", lines);
        sb.AppendLine(RecalledMemoryDelimiter.Wrap(category, body));
        sb.AppendLine();
    }

    /// <summary>
    /// Applies projection to an already-admitted line, re-checking admission on what it added.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>A deliberate strengthening of the design, which specified annotate-after-Admit and stopped
    /// there.</b> A source quote is recalled <i>message</i> content spliced onto a fact line. The fact's
    /// own admission check ran on a clean triple, so under Strict an instruction-like sentence could
    /// ride into the delimited block behind a line that had already passed — the check would be
    /// bypassed by construction, for exactly the content most worth checking.
    /// </para>
    /// <para>
    /// So the annotated line is admitted too, and on failure the item keeps its <b>base</b> line rather
    /// than being dropped: the memory itself was already judged admissible, and losing it because its
    /// decoration was suspect would turn a rendering feature into silent retrieval loss.
    /// </para>
    /// </remarks>
    private static string Annotate<T>(
        string category, string line, T item, MemoryTrustLevel trustLevel,
        MemoryContextFormatterOptions opts, ILogger? logger,
        ProjectedContext? projection, Func<T, string>? idOf)
    {
        if (projection is null || idOf is null) return line;

        var annotated = ProjectionRenderer.AnnotateLine(line, idOf(item), projection);
        if (string.Equals(annotated, line, StringComparison.Ordinal)) return line;

        return Admit(category, annotated, trustLevel, opts, logger) ? annotated : line;
    }
}
