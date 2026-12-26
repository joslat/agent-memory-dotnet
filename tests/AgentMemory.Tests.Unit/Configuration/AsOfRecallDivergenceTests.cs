using System.Text.RegularExpressions;
using FluentAssertions;
using Xunit;

namespace AgentMemory.Tests.Unit.Configuration;

/// <summary>
/// 25.5. The as-of recall path honours fewer options than the live one. That set is pinned here so it
/// is visible, justified, and cannot grow by accident.
/// </summary>
/// <remarks>
/// <para>
/// <b>Why a guard rather than a fix.</b> Ten options were honoured on the live path and ignored on the
/// as-of path. One — the per-request ranking intent — was a genuine wiring gap and is now wired. The
/// rest are <i>structural</i>: the capability does not exist on the as-of path at all, and adding it
/// means new repository methods and new Cypher, not a line of plumbing. Pretending otherwise by
/// silently accepting the option is what made this invisible for so long.
/// </para>
/// <para>
/// <b>What is genuinely missing, and what it costs a caller.</b>
/// </para>
/// <list type="bullet">
/// <item><b>Semantic message search</b> is no longer missing (B-6, 2026-10-03): the as-of path runs the session's
/// relevant-message search and keeps the messages said by the transaction instant and not withdrawn by then, the rule
/// <c>GetRecentMessagesAsOf</c> applies. <c>MaxRelevantMessages</c> left the list below.</item>
/// <item><b>GraphRAG.</b> The context source has no as-of variant; a traversal cannot be replayed at a
/// past instant without temporal predicates the provider does not expose.</item>
/// <item><b>Fact expansion by predicate</b> and <b>query-relation resolution</b>, for the same reason.</item>
/// <item><b>Latency budget.</b> The live path degrades sections when a budget is exceeded; the as-of
/// path runs to completion. A caller passing a budget to an as-of recall does not get one.</item>
/// <item><b>Blend mode.</b> As-of assembles memory only, so there is nothing to blend.</item>
/// <item><b>Valid time.</b> Deliberate and correct — the as-of instant <i>is</i> the time coordinate,
/// and honouring a second one would silently pick one of two conflicting answers.</item>
/// </list>
/// <para>
/// A test asserting a list of names is normally a smell. It is right here because the failure being
/// prevented is <b>silent acceptance</b>: an option that binds, validates and does nothing on one of
/// two paths is exactly the defect this track keeps finding, and nothing else in the build notices it.
/// </para>
/// </remarks>
public sealed class AsOfRecallDivergenceTests
{
    /// <summary>Options the as-of path knowingly does not honour, each covered by the remarks above.</summary>
    private static readonly string[] KnownDivergence =
    [
        "BlendMode",
        "EnableGraphRag",
        "LatencyBudget",
        "ValidTime",

        // The explicit as-of API receives both instants from the caller. It must not
        // infer a different calendar period or choose clocks from question text.
        "ResolveHistoricalPeriods",
        "TemporalQueryClocks",
        // An event anchor uses present knowledge of its identity and filings.
        // Explicit belief reads reject the detail switch and never apply its cap.
        "MaxEventDetailFacts",

        // W1c REMOVED three entries from this list: ExpandFactsByPredicate, MaxExpandedFacts and
        // ResolveQueryRelations are now honoured on the as-of path, with both clocks carried into
        // the expanded lookup. This test failing on their removal is the guard working exactly as
        // designed -- it required the change to be deliberate rather than discovered later.
        //
        // EnableGraphRag deliberately STAYS. GraphRAG as-of is a separate surface with its own index
        // semantics, and bundling it into W1c would have shipped two capabilities under one
        // invariant test.

        // W2 derived-fact budgeting, live path only — a decision, and a temporal one.
        //
        // A derived fact is a count or sum computed by the session accountant. Which instant does it
        // belong to? It is written "now", from inputs that each have their own validity window, and
        // nothing in the derivation records the window the AGGREGATE was true over. Placing such a
        // fact into a point-in-time answer would assert a total that may never have held at that
        // instant — precisely the anachronism the two clocks exist to prevent, and one that would be
        // indistinguishable from a correct total without recomputing it.
        //
        // So as-of recall keeps derived facts out until derivation records its own valid-time window.
        // That is a substrate gap, not an oversight, and it is recorded here rather than discovered
        // later as a wrong answer.
        "MaxDerivedFacts",

        // 30.7 prospective firing, live path only — a decision, recorded here because this guard
        // exists to stop such decisions being made by omission.
        //
        // D2, 2026-09-15 — THESE FOUR WERE REMOVED FROM THIS LIST, and the reasoning they carried is
        // answered rather than deleted.
        //
        // The entry read: "an as-of recall reconstructs what was known at a past instant... volunteering
        // 'this is due now' into a historical reconstruction would splice present-tense urgency into an
        // answer about the past -- a reminder that is not merely irrelevant but actively misleading
        // about which world it describes."
        //
        // That objection is correct, and it targets firing anchored to the MACHINE clock. The as-of
        // implementation is not that: it fires over `(validAsOf - DueLookback, validAsOf]` bounded by
        // `systemAsOf`, so it answers "what had just come due at that instant, given what was believed
        // then" -- a forensic question, in the same tense as the rest of the reconstruction. `UtcNow`
        // appears nowhere in it, and two tests fail if it reappears.
        //
        // The distinction was not available when the entry was written, because there was no
        // point-in-time firing query to be anchored to anything. There is now
        // (TemporalQueries.GetDueFactsAsOf), and the prospective vertical's questions are precisely
        // "what was due as of this date" -- the one shape the old entry made unanswerable.
        //
        // Reversed under the 2026-09-15 ruling authorising firing-on-as-of, not on this desk's own
        // judgement. If it is ever reverted, put all four back together: they are meaningless apart.

        // 30.8 legible forgetting, live path only — the same reasoning one step further.
        //
        // A tombstone says "I knew things about X and have let them go", which is a statement about the
        // PRESENT state of memory. At the as-of instant those facts may well still have been live, so
        // reporting them as forgotten inside a reconstruction of that moment would be false about the
        // very moment being reconstructed. As-of recall answers "what did I know then"; forgetting
        // answers "what have I lost since".
        "LegibleForgetting",
        "TombstoneProbeTopK",

        // 36.7 relationships in recall, live path only. A relationship edge carries a valid-time window
        // (valid_until, set when it ends) but no transaction clock, so "which relationships were believed at that
        // instant" is not answerable from the edge: rendering today's edges into a reconstruction of March would
        // be the anachronism the two clocks exist to prevent. Recorded here until edges carry invalidated_at.
        "MaxRelationships",

        // SPEECH-RELATION-RECALL, live path only. The hop reads a person's facts by subject, and that read has no
        // point-in-time form: following a connection inside a reconstruction of March would add today's facts about
        // the person. Recorded here until the subject read takes the two clocks.
        "MaxConnectionFacts",
        // Only current decisions can establish both ends of a live person's role.
        "MaxRelatedPersonFacts",
        // RECALL-NAMESAKE-LEAK, live path only. What an entity is known as is read from its facts and messages as they are now,
        // so inside a reconstruction of March it could drop an item by a role learned later. Recorded here until those reads
        // take the two clocks.
        "NamesakeFilter",
        // RECALL-LINE-JUDGE and AREAS-P3-RERANK (NamesakeLineJudge with its Turns and Preferences, and
        // FactRerankPool) LEFT this list on 12 December 2026 (AREAS-P3-WHY): a question with a date in it routes to the
        // as-of path, so its namesake lines were never judged and its facts never reranked (2 of 42 questions on the v6
        // recording). Both only leave out or order what was read as of the instant; neither adds anything of the present.
        // R9-REL-BY-ID: a refinement of the relationship read, which is live-only (MaxRelationships).
        "RelationshipsByBoundIdentity",
        // REFERENT-LANE (iteration 415), live path only: whom the question refers to is read from the owner's live facts as
        // they are now, and the referent's facts are read live, so inside a reconstruction of March it would add today's
        // facts. Recorded here until those reads take the two clocks.
        "FactSelectionReferentLane",
        // RELATION-ANCHOR (architecture review 4), live path only, for the same reason: the owner's relation lines, the
        // bindings and the referents' strict facts are read live, so inside a reconstruction of March it would add today's
        // facts. Recorded here until those reads take the two clocks.
        "FactSelectionRelationAnchor",
        // RELATION-EDGES rides on the relation anchor: the owner's connections are read live with it.
        "FactSelectionRelationEdges",
        // EVIDENCE-EDITOR (24 December 2026), live path only: the people's names, the name search over the owner's messages
        // and the sessions shown are read as they are now, so inside a reconstruction of March it would show sessions said
        // after the instant. Recorded here until those reads take the two clocks.
        "ContestedEvidenceEditor",
        // EDITOR-ALLQ and EDITOR-HOP ride on the editor: its scope and the name hop read live with it.
        "EvidenceEditorEveryQuestion",
        "EvidenceEditorNameHop",
        "EvidenceEditorHopByQuestion",
        // PROFILE-GATE (strategy review 10, 25 December 2026): the as-of path shows no profile block (the compiled working
        // memory is today's), so there is nothing for the gate to leave out.
        "FactSelectionProfileMinPicks",
        // READERS-TOGETHER (strategy review 11, 26 December 2026): only when the readers start, never what they read; the as-of
        // path asks its past-message reader once the rest is done, as without the option, and has no lane or anchor.
        "ReadersTogether",
    ];

    [Fact]
    public void TheAsOfPathIgnoresExactlyTheOptionsThisTestNames()
    {
        var (live, asOf) = ReadPaths();

        var liveOptions = Referenced(live);
        var asOfOptions = Referenced(asOf);
        var diverging = liveOptions.Except(asOfOptions).OrderBy(name => name, StringComparer.Ordinal).ToArray();

        diverging.Should().BeEquivalentTo(KnownDivergence,
            "an option honoured on one recall path and silently ignored on the other must be a "
            + "documented decision, not a discovery. If this failed because you ADDED a divergence, "
            + "wire it or document it here; if it failed because you REMOVED one, delete it from the "
            + "list.");
    }

    [Fact]
    public void TheRankingIntentIsHonouredOnBothPaths()
    {
        // The one item that was a real wiring gap rather than a structural absence, called out
        // separately so that closing it cannot be undone by editing a list.
        var (live, asOf) = ReadPaths();

        Referenced(live).Should().Contain("Intent");
        Referenced(asOf).Should().Contain("Intent",
            "an as-of recall asking for a non-default ranking intent used to be ranked by the default "
            + "policy, silently");
    }

    /// <summary>The assembler source split at the as-of entry point.</summary>
    /// <remarks>
    /// Source inspection, because the quantity of interest is "does this code path read this option",
    /// which no runtime assertion can establish without exercising every option combination against a
    /// live bitemporal store.
    /// </remarks>
    private static (string Live, string AsOf) ReadPaths()
    {
        var path = Path.Combine(
            RepositoryRoot(), "src", "AgentMemory.Core", "Services", "MemoryContextAssembler.cs");
        File.Exists(path).Should().BeTrue($"the assembler must be readable at {path}");

        var source = File.ReadAllText(path);
        var split = source.IndexOf("AssembleContextAsOfAsync", StringComparison.Ordinal);
        split.Should().BeGreaterThan(0);

        return (source[..split], source[split..]);
    }

    private static HashSet<string> Referenced(string source) =>
        Regex.Matches(source, @"recallOpts\.(\w+)")
            .Select(match => match.Groups[1].Value)
            .Concat(Regex.Matches(source, @"_options\.(\w+)").Select(match => match.Groups[1].Value))
            .ToHashSet(StringComparer.Ordinal);

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !Directory.Exists(Path.Combine(directory.FullName, "src")))
            directory = directory.Parent;

        directory.Should().NotBeNull("the test must run from inside the repository");
        return directory!.FullName;
    }
}
