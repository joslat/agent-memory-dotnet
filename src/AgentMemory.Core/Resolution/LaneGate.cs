using AgentMemory.Abstractions.Domain;

namespace AgentMemory.Core.Resolution;

/// <summary>
/// <see cref="Abstractions.Options.RecallProofOptions.OneGateEveryLane"/>: which items of the recalled lanes other than the
/// fact lane leave with a verdict about a fact, and with the host key's veto. Pure: the context, the line judge's lines and
/// verdict, and the ids the fact pass already read go in; the items to drop come out, each with its lane. The assembler reads
/// nothing new and calls nothing for either rule.
/// </summary>
/// <remarks>
/// Lanes that hold message-sourced items: the relevant-messages lane (the session's relevant turns and the past-conversation
/// picks share it; covered) and the recent-messages lane (the live conversation itself; not touched, the prompt needs it as
/// history). Facts, entities, preferences and relationships carry source message ids but are not message items.
/// </remarks>
internal static class LaneGate
{
    internal const string MessagesLane = "relevant_messages";
    internal const string EntitiesLane = "entities";
    internal const string RelationshipsLane = "relationships";

    /// <summary>One item to leave the prompt: the lane it sits in and its id.</summary>
    internal sealed record Drop(string Lane, string Id);

    /// <summary>
    /// The verdict follows the evidence: the relevant messages that are a source of a judged fact line the judge marked
    /// different and of no judged line it left in. A judged turn line that stays keeps its own message. Nothing when no fact
    /// line was dropped (the judge failed or found nothing), and a message that no judged line cites is untouched.
    /// </summary>
    internal static IReadOnlyList<Drop> VerdictSources(MemoryContext context, IReadOnlyList<NamesakeLineJudge.Line> lines,
        IReadOnlySet<int> different)
    {
        if (different.Count == 0 || context.RelevantMessages.Items.Count == 0) return [];
        var gone = new HashSet<string>(StringComparer.Ordinal);
        var kept = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            if (different.Contains(i + 1))
            {
                if (line.Kind == NamesakeLineJudge.LineKind.Fact) gone.UnionWith(line.SourceMessageIds);
                continue;
            }
            kept.UnionWith(line.SourceMessageIds);
            if (line.Kind == NamesakeLineJudge.LineKind.Turn) kept.Add(line.Key);
        }
        return [.. context.RelevantMessages.Items.Where(m => gone.Contains(m.MessageId) && !kept.Contains(m.MessageId))
            .Select(m => new Drop(MessagesLane, m.MessageId))];
    }

    /// <summary>
    /// The host key's veto on the lanes the fact filter did not reach. <paramref name="apartIdentities"/>: identities whose
    /// keys conflict with the asked keys. <paramref name="apartMessages"/> and <paramref name="keptMessages"/>: the source
    /// messages of the recalled facts the veto removed, and of those it left in. An entity leaves when it is such an
    /// identity; a relationship when either end is; a message when it is the source of a removed fact and of no fact that
    /// stayed. Preferences and the profile block carry no identity link and are not touched.
    /// </summary>
    internal static IReadOnlyList<Drop> KeyedVeto(MemoryContext context, IReadOnlySet<string> apartIdentities,
        IReadOnlySet<string> apartMessages, IReadOnlySet<string> keptMessages)
    {
        var drops = new List<Drop>();
        if (apartIdentities.Count > 0)
        {
            drops.AddRange(context.RelevantEntities.Items.Where(e => apartIdentities.Contains(e.EntityId))
                .Select(e => new Drop(EntitiesLane, e.EntityId)));
            drops.AddRange(context.RelevantRelationships.Items.Where(r => apartIdentities.Contains(r.Relationship.SourceEntityId)
                    || apartIdentities.Contains(r.Relationship.TargetEntityId))
                .Select(r => new Drop(RelationshipsLane, r.Relationship.RelationshipId)));
        }
        if (apartMessages.Count > 0)
            drops.AddRange(context.RelevantMessages.Items.Where(m => apartMessages.Contains(m.MessageId) && !keptMessages.Contains(m.MessageId))
                .Select(m => new Drop(MessagesLane, m.MessageId)));
        return drops;
    }

    /// <summary>The context without the listed items, from each section's items and its ranked list; all else unchanged.</summary>
    internal static MemoryContext Without(MemoryContext context, IReadOnlyCollection<Drop> drops)
    {
        if (drops.Count == 0) return context;
        HashSet<string> Ids(string lane) => drops.Where(d => d.Lane == lane).Select(d => d.Id).ToHashSet(StringComparer.Ordinal);

        static MemoryContextSection<T> Cut<T>(MemoryContextSection<T> section, Func<T, string> id, HashSet<string> gone) =>
            gone.Count == 0 || !section.Items.Any(item => gone.Contains(id(item)))
                ? section
                : section with
                {
                    Items = section.Items.Where(item => !gone.Contains(id(item))).ToList(),
                    RankedItems = section.RankedItems.Where(r => !gone.Contains(r.ItemId)).ToList(),
                };

        return context with
        {
            RelevantMessages = Cut(context.RelevantMessages, m => m.MessageId, Ids(MessagesLane)),
            RelevantEntities = Cut(context.RelevantEntities, e => e.EntityId, Ids(EntitiesLane)),
            RelevantRelationships = Cut(context.RelevantRelationships, r => r.Relationship.RelationshipId, Ids(RelationshipsLane)),
        };
    }
}
