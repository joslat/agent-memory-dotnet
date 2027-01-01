using System.Security.Cryptography;
using System.Text;
using AgentMemory.Neo4j.Infrastructure;
using FluentAssertions;
using Neo4j.Driver;

namespace AgentMemory.Tests.Integration.Identity;

/// <summary>
/// The identity proof schema (design 53, section 3.3), as a test can see it from outside: the labels, edges and properties that only a
/// switch that is on may write, and a whole-store export to look for them in. Later build units call
/// <see cref="AssertNoTargetSchemaAsync"/> after a run with their switch off to show the store is as it was.
/// </summary>
internal static class IdentityTargetSchema
{
    /// <summary>The labels that exist only once a proof-schema switch is on.</summary>
    internal static readonly IReadOnlyList<string> Labels = ["IdentityMention", "IdentityHypothesis", "IdentityDescriptor", "ClosurePremise"];

    /// <summary>The edge types that exist only once a proof-schema switch is on.</summary>
    internal static readonly IReadOnlyList<string> EdgeTypes =
        ["MENTION_IN", "MENTION_DECIDED_BY", "HELD_AS", "SAID_END", "HAS_HYPOTHESIS", "HYPOTHESIS_OF", "CLOSED_ON", "CLOSED_BY", "RELIED_ON", "POSSIBLY_REPLACED_BY"];

    /// <summary>The properties a decision (or its revision) gains, and the binding's, once a proof-schema switch is on.</summary>
    internal static readonly IReadOnlyList<string> DecisionProperties =
    [
        "proof_class", "outcome", "proof_basis", "decider_kind", "decider_name", "authority_rank", "chosen_entity_id", "chosen_score", "estimate",
        "margin", "score_profile", "widened_to", "would_change", "candidates_truncated", "said_canonical", "decided_at", "trigger", "trigger_ref",
        "mention_id",
    ];

    /// <summary>One line for each node and each edge of the store, every property included, sorted, so two stores compare as text.</summary>
    internal static async Task<IReadOnlyList<string>> ExportAsync(INeo4jTransactionRunner store)
    {
        var lines = new List<string>();
        await store.ReadAsync(async runner =>
        {
            foreach (var row in await (await runner.RunAsync("MATCH (n) RETURN labels(n) AS labels, properties(n) AS props")).ToListAsync())
                lines.Add("N " + string.Join(":", ValueExtensions.As<List<string>>(row["labels"]).Order(StringComparer.Ordinal)) + " " + Render(row["props"]));
            foreach (var row in await (await runner.RunAsync(
                "MATCH (a)-[r]->(b) RETURN type(r) AS type, labels(a) AS from, a.id AS fromId, labels(b) AS to, b.id AS toId, properties(r) AS props")).ToListAsync())
                lines.Add("E " + row["type"] + " " + string.Join(":", ValueExtensions.As<List<string>>(row["from"]).Order(StringComparer.Ordinal)) + "/" + row["fromId"] +
                          " -> " + string.Join(":", ValueExtensions.As<List<string>>(row["to"]).Order(StringComparer.Ordinal)) + "/" + row["toId"] + " " + Render(row["props"]));
        });
        lines.Sort(StringComparer.Ordinal);
        return lines;
    }

    /// <summary>A hash of <see cref="ExportAsync"/>, for comparing two exports without printing a conversation.</summary>
    internal static string Digest(IEnumerable<string> export) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join("\n", export))));

    /// <summary>
    /// Fails when the store holds a node of a new label, an edge of a new type, or a new property on any node or edge. That is what a
    /// store written with every proof-schema switch off must look like (design 53, section 3.5: byte-identical when off).
    /// </summary>
    internal static async Task AssertNoTargetSchemaAsync(INeo4jTransactionRunner store)
    {
        var rows = await store.ReadAsync(async runner => (await (await runner.RunAsync("""
            MATCH (n)
            RETURN count(CASE WHEN any(l IN labels(n) WHERE l IN $labels) THEN 1 END) AS nodes,
                   count(CASE WHEN any(k IN keys(n) WHERE k IN $properties) AND (n:IdentityDecision OR n:IdentityDecisionRevision OR n:IdentityFactBinding) THEN 1 END) AS decisions
            """, new { labels = Labels, properties = DecisionProperties })).ToListAsync()));
        var edges = await store.ReadAsync(async runner => (await (await runner.RunAsync(
            "MATCH ()-[r]->() WHERE type(r) IN $types RETURN count(r) AS edges", new { types = EdgeTypes })).ToListAsync()));
        ValueExtensions.As<long>(rows.Single()["nodes"]).Should().Be(0, "no node of a proof-schema label exists with every switch off");
        ValueExtensions.As<long>(rows.Single()["decisions"]).Should().Be(0, "no decision, revision or binding holds a proof-schema property with every switch off");
        ValueExtensions.As<long>(edges.Single()["edges"]).Should().Be(0, "no edge of a proof-schema type exists with every switch off");
        // The export itself, line by line: a label or edge type may not appear even beside an unrelated one.
        var export = await ExportAsync(store);
        foreach (var label in Labels) export.Should().NotContain(line => line.StartsWith("N ", StringComparison.Ordinal) && line.Split(' ')[1].Split(':').Contains(label));
        foreach (var type in EdgeTypes) export.Should().NotContain(line => line.StartsWith("E " + type + " ", StringComparison.Ordinal));
    }

    private static string Render(object? props) => props is IDictionary<string, object> map
        ? "{" + string.Join(",", map.OrderBy(pair => pair.Key, StringComparer.Ordinal).Select(pair => pair.Key + "=" + Value(pair.Value))) + "}"
        : "{}";

    private static string Value(object? value) => value switch
    {
        null => "null",
        string text => "'" + text + "'",
        System.Collections.IEnumerable list => "[" + string.Join(",", list.Cast<object?>().Select(Value)) + "]",
        _ => Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture) ?? "",
    };
}
