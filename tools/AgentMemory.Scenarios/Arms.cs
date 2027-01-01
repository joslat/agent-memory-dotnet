using AgentMemory.Abstractions.Options;
using AgentMemory.Gate;
using AgentMemory.Scenarios.Memories;

namespace AgentMemory.Scenarios;

/// <summary>
/// The arms a run can compare: two line memories as baselines, and AgentMemory configured one way per arm. Arms that
/// share a store recall from what the first of them wrote, so a recall setting is compared on the same memories.
/// </summary>
internal static class Arms
{
    public static readonly IReadOnlyList<string> Baselines = ["file", "vector"];

    /// <summary>
    /// IBP-2: whether the identity arms let the adjudicator's quoted verdict confirm places and things
    /// (<see cref="AgentMemory.Abstractions.Options.IdentityResolutionOptions.ConfirmPlacesAndThings"/>). The library's default
    /// (opt-in); <c>--identity-confirm-places-things</c> turns it on, <c>--identity-review-places-things</c> off.
    /// </summary>
    public static bool ConfirmPlacesAndThings { get; set; } =
        new AgentMemory.Abstractions.Options.IdentityResolutionOptions().ConfirmPlacesAndThings;

    /// <summary>
    /// ER-REFUSE-TO-ASK: whether the identity-writer arms offer a writer's reference turned away for its name to the
    /// adjudicator (<see cref="AgentMemory.Abstractions.Options.IdentityResolutionOptions.OfferRefusedWriterReferences"/>).
    /// The library's default (off); <c>--identity-offer-refused-references</c> turns it on.
    /// </summary>
    public static bool OfferRefusedWriterReferences { get; set; } =
        new AgentMemory.Abstractions.Options.IdentityResolutionOptions().OfferRefusedWriterReferences;

    /// <summary>
    /// ER-JOIN-EXACT: whether a thing whose only candidate has its exact proper name and type joins it
    /// (<see cref="AgentMemory.Abstractions.Options.IdentityResolutionOptions.JoinExactNameThings"/>). The library's
    /// default (off); <c>--identity-join-exact-names</c> turns it on for the identity-writer arms.
    /// </summary>
    public static bool JoinExactNameThings { get; set; } =
        new AgentMemory.Abstractions.Options.IdentityResolutionOptions().JoinExactNameThings;

    /// <summary>
    /// ER-FULL-NAME: whether the identity-writer arms' writer makes a shown person's full name said in the turn an implied
    /// reference (<see cref="AgentMemory.Extraction.Llm.LlmExtractionOptions.MemoryWriterFullNameMentions"/>). The library's
    /// default (off); <c>--writer-full-name-mentions</c> turns it on.
    /// </summary>
    public static bool FullNameMentions { get; set; } =
        new AgentMemory.Extraction.Llm.LlmExtractionOptions().MemoryWriterFullNameMentions;

    /// <summary>
    /// WRITER-VIEW: whether the identity-writer arms' writer is shown every live person a bare first name of the last message
    /// is the first name of, when two or more are (<see cref="AgentMemory.Extraction.Llm.LlmExtractionOptions.MemoryWriterNamesakeView"/>).
    /// The library's default (off); <c>--writer-namesake-view</c> turns it on.
    /// </summary>
    public static bool NamesakeView { get; set; } =
        new AgentMemory.Extraction.Llm.LlmExtractionOptions().MemoryWriterNamesakeView;

    /// <summary>
    /// LINK-SLICE: whether the identity-writer arms' writer proposes gated candidates that identity's reader decides
    /// (<see cref="AgentMemory.Extraction.Llm.LlmExtractionOptions.MemoryWriterGatedCandidates"/>). The library's default
    /// (off); <c>--identity-gated-candidates</c> turns it on.
    /// </summary>
    public static bool GatedCandidates { get; set; } =
        new AgentMemory.Extraction.Llm.LlmExtractionOptions().MemoryWriterGatedCandidates;

    /// <summary>
    /// R9-RECORD option 1: whether the identity-writer arms' writer lists the turn's names for identity's unresolved-mention
    /// records (<see cref="AgentMemory.Extraction.Llm.LlmExtractionOptions.MemoryWriterUnresolvedMentions"/>; no model call). The
    /// library's default (off); <c>--memory-writer-unresolved-mentions</c> turns it on.
    /// </summary>
    public static bool UnresolvedMentions { get; set; } =
        new AgentMemory.Extraction.Llm.LlmExtractionOptions().MemoryWriterUnresolvedMentions;

    /// <summary>
    /// LINK-FACT-ENDS (round 7): whether the identity-writer arms look up fact ends that name one live stored entity the
    /// writer was not shown, for the gated reader to decide
    /// (<see cref="AgentMemory.Abstractions.Options.IdentityResolutionOptions.DecideStoredFactEnds"/>). The library's
    /// default (off); <c>--identity-fact-ends</c> turns it on.
    /// </summary>
    public static bool DecideStoredFactEnds { get; set; } =
        new AgentMemory.Abstractions.Options.IdentityResolutionOptions().DecideStoredFactEnds;

    /// <summary>EPISODES-STATUS (<c>--ask-past-messages</c>): writes run under the owner, so their conversations are the owner's.</summary>
    public static bool StampOwner { get; set; }

    /// <summary>
    /// READ-RECORDS: scanned unresolved-mention records are read by the gated reader against their first candidate
    /// (<see cref="AgentMemory.Abstractions.Options.IdentityResolutionOptions.ReadUnresolvedMentions"/>; <c>--identity-read-records</c>).
    /// </summary>
    public static bool ReadUnresolvedMentions { get; set; } =
        new AgentMemory.Abstractions.Options.IdentityResolutionOptions().ReadUnresolvedMentions;

    /// <summary>
    /// SHARED-NAME-PLACE: the gated reader chooses among same-named candidates
    /// (<see cref="AgentMemory.Abstractions.Options.IdentityResolutionOptions.PlaceSharedNames"/>; <c>--identity-place-names</c>).
    /// </summary>
    public static bool PlaceSharedNames { get; set; } =
        new AgentMemory.Abstractions.Options.IdentityResolutionOptions().PlaceSharedNames;

    /// <summary>
    /// AREAS-P1-FILE: each fact filed under its turn's decision whose name it says, for the store only
    /// (<see cref="AgentMemory.Abstractions.Options.IdentityResolutionOptions.FileFactsByNameWord"/>; <c>--identity-file-by-name</c>).
    /// </summary>
    public static bool FileFactsByNameWord { get; set; } =
        new AgentMemory.Abstractions.Options.IdentityResolutionOptions().FileFactsByNameWord;

    /// <summary>
    /// RECALL-LINE-JUDGE (round 7): whether the identity-writer arms' recall asks the identity reader to leave out the lines
    /// about a namesake of the one the question asks about (<see cref="AgentMemory.Abstractions.Options.RecallOptions.NamesakeLineJudge"/>).
    /// The library's default (off); <c>--recall-line-judge</c> turns it on.
    /// </summary>
    public static bool LineJudge { get; set; } = new AgentMemory.Abstractions.Options.RecallOptions().NamesakeLineJudge;

    /// <summary>R9-JUDGE-TURNS: the judge also reads the recalled turns (<c>--recall-line-judge-turns</c>; the library's default, off).</summary>
    public static bool LineJudgeTurns { get; set; } = new AgentMemory.Abstractions.Options.RecallOptions().NamesakeLineJudgeTurns;

    /// <summary>
    /// AREAS-P3-RERANK: the fact pool the local cross-encoder chooses from (<c>--recall-fact-rerank-pool n</c>, with
    /// <c>--rerank-model dir</c>); the library's default, unset, is off; <c>--rerank-model</c> alone sets the measured pool, 50.
    /// </summary>
    public static int? FactRerankPool { get; set; } = new AgentMemory.Abstractions.Options.RecallOptions().FactRerankPool;

    /// <summary>AREAS-P3-RERANK: the exported model directory (model.onnx and tokenizer.json) for <see cref="FactRerankPool"/>.</summary>
    public static string? RerankModel { get; set; }

    /// <summary>AREAS-P2-JUDGE-PREFS: the judge also reads the recalled preferences (the library's default since 12 Dec, on; <c>--recall-line-judge-preferences-off</c> turns it off).</summary>
    public static bool LineJudgePreferences { get; set; } = new AgentMemory.Abstractions.Options.RecallOptions().NamesakeLineJudgePreferences;

    /// <summary>
    /// R9-EXACT-VECTOR-SCORES: the store's vector searches score the index's candidates with the exact cosine
    /// (<see cref="AgentMemory.Neo4j.Infrastructure.Neo4jOptions.ExactVectorScores"/>), so a recorded run replays exactly.
    /// </summary>
    public static bool ExactVectorScores { get; set; } = new AgentMemory.Neo4j.Infrastructure.Neo4jOptions().ExactVectorScores;

    /// <summary>
    /// DETERMINISTIC-IDS: each store's ids sort in the order they were made and are the same on every rebuild
    /// (<see cref="ScenarioIds.CreateOrdered"/>), so the store's ties end the same way each time and a recorded run replays exactly
    /// (<c>--ordered-ids</c>; off: random ids).
    /// </summary>
    public static bool OrderedIds { get; set; }

    /// <summary>
    /// ISOLATION (strategy REGISTER, 31 Dec 2026): entity and preference vector search follow G-14's owner-first plan
    /// (<see cref="AgentMemory.Abstractions.Options.MemoryOptions.OwnerFirstEntityAndPreferenceSearch"/>), so one owner's
    /// rows cannot reorder another owner's (<c>--owner-first-entities</c>; off: the library default).
    /// </summary>
    public static bool OwnerFirstEntities { get; set; }

    /// <summary>
    /// OWNERFIRST-ID (strategy REGISTER, 31 Dec 2026): identity candidate lookups score a small owner's own entities directly
    /// (<see cref="AgentMemory.Abstractions.Options.MemoryOptions.OwnerFirstIdentityCandidates"/>), so another owner's growth
    /// cannot change them (<c>--owner-first-identity</c>; off: the library default).
    /// </summary>
    public static bool OwnerFirstIdentity { get; set; }

    /// <summary>
    /// OWNERFIRST-ID, one owner only (<c>--owner-first-identity-owner &lt;part of its id&gt;</c>): the switch is set only on the
    /// memory of the owner whose id contains this, so an isolation check can replay every other owner's calls exactly.
    /// </summary>
    public static string? OwnerFirstIdentityOwner { get; set; }

    /// <summary>
    /// TRACE-2a (<c>--identity-trace-out &lt;path&gt;</c>): every store (the main one and the other owner's) registers one shared,
    /// thread-safe JSONL sink here, and each record carries its owner. Ids and codes only. Off (null): nothing is registered.
    /// </summary>
    public static string? IdentityTraceOut { get; set; }

    private static AgentMemory.Core.JsonlIdentityTraceSink? _traceSink;
    private static readonly object TraceGate = new();

    /// <summary>The run's one trace sink for <see cref="IdentityTraceOut"/>, opened on first use and flushed when the process exits.</summary>
    public static AgentMemory.Abstractions.Services.IIdentityTraceSink? IdentityTraceSink()
    {
        if (IdentityTraceOut is not { Length: > 0 } path) return null;
        lock (TraceGate)
        {
            if (_traceSink is null)
            {
                _traceSink = new AgentMemory.Core.JsonlIdentityTraceSink(path);
                AppDomain.CurrentDomain.ProcessExit += (_, _) => _traceSink.Dispose();
            }
            return _traceSink;
        }
    }

    /// <summary>NAME-WORD-REVIEW, re-measured by outcome (<c>--identity-name-word-review</c>; IdentityResolutionOptions.ReviewNameWordContainment, the library's default, off).</summary>
    public static bool NameWordReview { get; set; } = new AgentMemory.Abstractions.Options.IdentityResolutionOptions().ReviewNameWordContainment;

    /// <summary>FACT-END-BIND (<c>--identity-bind-fact-ends</c>; IdentityResolutionOptions.BindStoredFactEnds, the library's default, off).</summary>
    public static bool BindFactEnds { get; set; } = new AgentMemory.Abstractions.Options.IdentityResolutionOptions().BindStoredFactEnds;

    /// <summary>
    /// HELD-RECORD-PASS (<c>--identity-held-pass</c> and its <c>--held-pass-*</c> options; IdentityResolutionOptions.HeldRecordPass,
    /// the library's default, off): applied to every identity writer arm, so with no switch the options are untouched.
    /// </summary>
    public static HeldPassSettings HeldPass { get; set; } = HeldPassSettings.Off;

    /// <summary>
    /// MERGE-CEILING (<c>--identity-copy-join</c>; IdentityResolutionOptions.CopyJoinPass, the library's default, off): at each
    /// session's end a one-word copy joins its single full name. Applied to every identity writer arm; off, the options are untouched.
    /// </summary>
    public static bool CopyJoin { get; set; }

    /// <summary>
    /// COPY-JOIN-PENDING (<c>--identity-copy-join-pending</c>; CopyJoinPassOptions.JoinPendingIdentities, off): the copy join
    /// also treats a Pending decision's observation as an identity. Implies <see cref="CopyJoin"/>.
    /// </summary>
    public static bool CopyJoinPending { get; set; }

    /// <summary>
    /// NEW-PERSON-REVIEW (<c>--identity-new-person-review</c>; IdentityResolutionOptions.NewPersonReview, the library's default, off):
    /// at each session's end, each person the session stored as new is put to the identity reader with the session and the
    /// owner's earlier people, and joins the one it recognises. Applied to every identity writer arm; off, the options are untouched.
    /// </summary>
    public static bool NewPersonReview { get; set; }

    /// <summary>
    /// NPR-PENDING-END (<c>--identity-review-pending</c>; NewPersonReviewOptions.IncludePendingIdentities, off): the review also
    /// shows and reviews people known only through a held mention. Implies <see cref="NewPersonReview"/>.
    /// </summary>
    public static bool NewPersonReviewPending { get; set; }

    /// <summary>
    /// NPR-PENDING-END (<c>--identity-consolidate-at-end</c>, harness only): the new-person review and the copy join run once after
    /// the last session (session by session, then the copy join), not at each session's end; the held pass stays at each end.
    /// </summary>
    public static bool ConsolidateAtEnd { get; set; }

    /// <summary>
    /// F07 USER-ROUTE, the assisted workload (<c>--assist-answers</c>, harness only): after the last session and the session-end passes,
    /// the owner's open identity questions (<c>AddIdentityQuestions()</c>, registered only then) are answered one at a time from the
    /// Identity Kinds answer key by code, each as the owner, listed again after each answer. Counts only are printed.
    /// </summary>
    public static bool AssistAnswers { get; set; }

    /// <summary>
    /// The identity contract's five invariants (<c>--contract-check</c>, harness only): after the last session, the session-end passes and
    /// any assisted answers, each writing store's owner is checked (<c>AddIdentityContractCheck()</c>, registered only then). Invariant ids,
    /// countability, violations and counts only are printed.
    /// </summary>
    public static bool ContractCheck { get; set; }

    /// <summary>
    /// WHOLE-RECORD (<c>--identity-whole-record</c>; IdentityResolutionOptions.WholeRecord, design 44 phase 1, the library's default, off):
    /// a held identity record keeps its candidates (CONSIDERED) and source messages (SAID_IN) on the graph, and the held-record pass
    /// writes each answer it gives. Applied to every identity writer arm; off, the options are untouched.
    /// </summary>
    public static bool WholeRecord { get; set; }

    /// <summary>
    /// REPORT-ABOUT (<c>--report-about</c>, a report switch only): the identity snapshot also lists each live fact's ABOUT edges
    /// (fact id, entity id), the links recall's line identity reads beside the bindings. Off, the report is exactly as it was.
    /// </summary>
    public static bool ReportAbout { get; set; }

    /// <summary>R9-REL-BY-ID: connections of placed facts found by identity (<c>--recall-relationships-by-id</c>; the library's default, off).</summary>
    public static bool RelationshipsById { get; set; } = new AgentMemory.Abstractions.Options.RecallOptions().RelationshipsByBoundIdentity;

    /// <summary>R9-QUESTION-RESOLVE: contested names resolved by the question's own words (<c>--recall-resolve-contested</c>; the library's default, off).</summary>
    public static bool ResolveContested { get; set; } = new AgentMemory.Abstractions.Options.RecallOptions().ResolveContestedNames;

    /// <summary>
    /// ONE-GATE-EVERY-LANE (<c>--one-gate-every-lane</c>; <see cref="AgentMemory.Abstractions.Options.RecallProofOptions.OneGateEveryLane"/>,
    /// the library's default, off): the verdict follows a dropped fact to its source messages, and the host key's veto reaches
    /// every lane. Applied to every identity arm's recall, with and without the preset (<see cref="PresetArm.Recall"/>).
    /// </summary>
    public static bool OneGateEveryLane { get; set; } = new AgentMemory.Abstractions.Options.RecallOptions().Proof.OneGateEveryLane;

    /// <summary>
    /// CLASS-AWARE-CLOSE (<c>--class-aware-close</c>; <see cref="AgentMemory.Abstractions.Options.ExtractionOptions.ClassAwareClose"/>,
    /// the library's default, off): a close that rests on a presumed or open link, or on two people, is held and the old value stays
    /// live. Applied to the identity writer arms, with and without the preset (<see cref="PresetArm.Closing"/>), with the two switches
    /// it rests on: closure premises and identity proof classes (<see cref="PresetArm.ClosingProof"/>).
    /// </summary>
    public static bool ClassAwareClose { get; set; } = new AgentMemory.Abstractions.Options.ExtractionOptions().ClassAwareClose;

    /// <summary>
    /// CLOSE-ACROSS (<c>--class-aware-close-across-only</c>; <see cref="AgentMemory.Abstractions.Options.ExtractionOptions.ClassAwareCloseAcrossIdentitiesOnly"/>):
    /// with <see cref="ClassAwareClose"/>, only a close between two identities is held.
    /// </summary>
    public static bool CloseAcrossIdentitiesOnly { get; set; } = new AgentMemory.Abstractions.Options.ExtractionOptions().ClassAwareCloseAcrossIdentitiesOnly;

    /// <summary>
    /// <c>--closure-premises-only</c> (the free ceiling of CLOSE-ACROSS, 1 Jan 2027): closure premises and proof classes on the identity
    /// writer arms, with nothing held. Every close records its premise, and with <c>--identity-trace-out</c> a trace record with its
    /// same-person or two-people label, while the facts are closed exactly as without it.
    /// </summary>
    public static bool ClosurePremisesOnly { get; set; }

    /// <summary>
    /// B4a KEEP-DIFFERENT (<c>--keep-mentions-judged-different</c>; <see cref="IdentityResolutionOptions.KeepMentionsJudgedDifferent"/>,
    /// the library's default, off): a gated reference the identity reader judged a different person is kept as its own pending
    /// mention. Applied to the identity writer arms, with and without the preset (<see cref="PresetArm.KeepDifferent"/>).
    /// </summary>
    public static bool KeepMentionsJudgedDifferent { get; set; } = new IdentityResolutionOptions().KeepMentionsJudgedDifferent;

    private static MemoryOptions Without(MemoryOptions options, bool lookAhead) =>
        options with { Recall = options.Recall with { Upcoming = lookAhead, TimeWindows = lookAhead, OverlapExpansion = lookAhead } };

    /// <summary>
    /// The judge sees at most 20 candidates: what a store larger than the scenario's leaves it, since the wide search
    /// takes the most similar first. With the scenario's few dozen facts the default 50 takes the whole store.
    /// </summary>
    private const int NarrowWideLimit = 20;

    private static MemoryOptions IdentityMemoryOptions()
    {
        var options = MemoryOptions.CreateRecommended();
        // ILC-13: coreference ("the cutover" after "the go-live") needs the turns just before; read-only context, never
        // extracted from. Four turns, as the option documents; the frozen gold reaches 12 of 13 same-session follow-ups at 3.
        options.Extraction.ExtractionContextTurns = 4;
        // REV4-1: recall for people is opt-in; the identity arms measure it.
        return options with { Recall = options.Recall with { EventDetails = true, PersonDetails = true, NamesakeLineJudge = LineJudge, NamesakeLineJudgeTurns = LineJudgeTurns, NamesakeLineJudgePreferences = LineJudgePreferences, FactRerankPool = FactRerankPool, RelationshipsByBoundIdentity = RelationshipsById, ResolveContestedNames = ResolveContested, Proof = options.Recall.Proof with { OneGateEveryLane = OneGateEveryLane } } };
    }

    public static readonly IReadOnlyList<GraphArm> Graph =
    [
        new(
            "graph-conversational", "conversational",
            "Conversational preset (frozen): the extractors write, similarity picks what reaches the prompt",
            MemoryOptions.CreateConversational,
            o => o.ApplyConversational(),
            o => o.ApplyConversational(),
            Gate: null),
        new(
            "graph-conversational-lookahead", "conversational",
            "Conversational's store, with look-ahead recall (upcoming, time windows, overlaps) and no judge",
            () => Without(MemoryOptions.CreateConversational(), lookAhead: true),
            o => o.ApplyConversational(),
            o => o.ApplyConversational(),
            Gate: null),
        new(
            "graph-recommended", "recommended",
            "Recommended preset: the store-aware writer with dates read into fields, a judge (JEV), look-ahead recall",
            MemoryOptions.CreateRecommended,
            o => o.ApplyRecommended(),
            o => o.ApplyRecommended(),
            Gate: _ => { }),
        new(
            "graph-recommended-no-lookahead", "recommended",
            "Recommended's store and judge, without look-ahead recall",
            () => Without(MemoryOptions.CreateRecommended(), lookAhead: false),
            o => o.ApplyRecommended(),
            o => o.ApplyRecommended(),
            Gate: _ => { }),
        new(
            "graph-recommended-narrow", "recommended",
            $"Recommended, the judge seeing {NarrowWideLimit} candidates as in a larger store, with look-ahead recall",
            MemoryOptions.CreateRecommended,
            o => o.ApplyRecommended(),
            o => o.ApplyRecommended(),
            Gate: g => g.WideLimit = NarrowWideLimit),
        new(
            "graph-recommended-narrow-no-lookahead", "recommended",
            $"Recommended, the judge seeing {NarrowWideLimit} candidates as in a larger store, without look-ahead recall",
            () => Without(MemoryOptions.CreateRecommended(), lookAhead: false),
            o => o.ApplyRecommended(),
            o => o.ApplyRecommended(),
            Gate: g => g.WideLimit = NarrowWideLimit),
        new(
            "graph-identity-unified", "identity-unified",
            "Explicit unified extractor + evidence-based identity + temporal recall; not Recommended; bounded validation only",
            IdentityMemoryOptions,
            o => { o.ApplyConversational(); o.UseMemoryWriter=false; o.MaxRetries=0; o.CaptureIdentityAliases=true; },
            o => o.ApplyRecommended(),
            Gate: null,
            Identity: o =>
            {
                o.ApplyCoverageLimits();
                o.ConfirmPlacesAndThings = ConfirmPlacesAndThings;
                o.ApplyConversationalPolicies();
            }),
        new(
            "graph-legacy-writer", "legacy-writer",
            "Old model for the head-to-head: the same store-aware writer + DatesFromText + chat update-judge fallback, with the legacy similarity resolver; no evidence-based identity, no external retrieval judge",
            MemoryOptions.CreateRecommended,
            o => { o.ApplyRecommended(); o.MaxRetries=0; },
            o => o.ApplyRecommended(),
            Gate: null),
        new(
            "graph-identity-writer", "identity-writer",
            "Store-aware writer + DatesFromText + chat update-judge fallback + evidence-based identity; no external retrieval judge",
            () => PresetArm.Closing(IdentityMemoryOptions(), ClassAwareClose, CloseAcrossIdentitiesOnly, ClosurePremisesOnly),
            o => { o.ApplyRecommended(); o.MaxRetries=0; o.ApplyIdentityCoverage();
                o.MemoryWriterFullNameMentions=FullNameMentions; o.MemoryWriterNamesakeView=NamesakeView; o.MemoryWriterGatedCandidates=GatedCandidates;
                o.MemoryWriterUnresolvedMentions=UnresolvedMentions; },
            o => o.ApplyRecommended(),
            Gate: null,
            Identity: o =>
            {
                o.ApplyCoverageLimits();
                o.ConfirmPlacesAndThings = ConfirmPlacesAndThings;
                o.OfferRefusedWriterReferences = OfferRefusedWriterReferences;
                o.JoinExactNameThings = JoinExactNameThings;
                o.DecideStoredFactEnds = DecideStoredFactEnds;
                o.FileFactsByNameWord = FileFactsByNameWord;
                o.ReadUnresolvedMentions = ReadUnresolvedMentions;
                o.PlaceSharedNames = PlaceSharedNames;
                o.ReviewNameWordContainment = NameWordReview;
                o.BindStoredFactEnds = BindFactEnds;
                HeldPass.Apply(o);
                if (CopyJoin) { o.CopyJoinPass.Enabled = true; o.CopyJoinPass.JoinPendingIdentities = CopyJoinPending; }
                if (NewPersonReview) { o.NewPersonReview.Enabled = true; o.NewPersonReview.IncludePendingIdentities = NewPersonReviewPending; }
                if (WholeRecord) o.WholeRecord.Enabled = true;
                PresetArm.ClosingProof(o, ClassAwareClose, ClosurePremisesOnly);
                PresetArm.KeepDifferent(o, KeepMentionsJudgedDifferent);
                o.ApplyConversationalPolicies();
            }),
        // IBP-1b: the freed entity places given back (RecallOptions.FillFoldedEntityPlaces), recalled from the same store as
        // the arm before it, so the setting is compared on the same memories. Never in a default run (opt-in by name).
        new(
            "graph-conversational-filled", "conversational",
            "Conversational's store and recall, with the entity places the fold frees given to the next entities (IBP-1b)",
            () => Filled(MemoryOptions.CreateConversational()),
            o => o.ApplyConversational(),
            o => o.ApplyConversational(),
            Gate: null),
        new(
            "graph-identity-writer-filled", "identity-writer",
            "The identity writer's store and recall, with the entity places the fold frees given to the next entities (IBP-1b)",
            () => Filled(PresetArm.Closing(IdentityMemoryOptions(), ClassAwareClose, CloseAcrossIdentitiesOnly, ClosurePremisesOnly)),
            o => { o.ApplyRecommended(); o.MaxRetries=0; o.ApplyIdentityCoverage();
                o.MemoryWriterFullNameMentions=FullNameMentions; o.MemoryWriterNamesakeView=NamesakeView; o.MemoryWriterGatedCandidates=GatedCandidates;
                o.MemoryWriterUnresolvedMentions=UnresolvedMentions; },
            o => o.ApplyRecommended(),
            Gate: null,
            Identity: o =>
            {
                o.ApplyCoverageLimits();
                o.ConfirmPlacesAndThings = ConfirmPlacesAndThings;
                o.OfferRefusedWriterReferences = OfferRefusedWriterReferences;
                o.JoinExactNameThings = JoinExactNameThings;
                o.DecideStoredFactEnds = DecideStoredFactEnds;
                o.FileFactsByNameWord = FileFactsByNameWord;
                o.ReadUnresolvedMentions = ReadUnresolvedMentions;
                o.PlaceSharedNames = PlaceSharedNames;
                o.ReviewNameWordContainment = NameWordReview;
                o.BindStoredFactEnds = BindFactEnds;
                HeldPass.Apply(o);
                if (CopyJoin) { o.CopyJoinPass.Enabled = true; o.CopyJoinPass.JoinPendingIdentities = CopyJoinPending; }
                if (NewPersonReview) { o.NewPersonReview.Enabled = true; o.NewPersonReview.IncludePendingIdentities = NewPersonReviewPending; }
                if (WholeRecord) o.WholeRecord.Enabled = true;
                PresetArm.ClosingProof(o, ClassAwareClose, ClosurePremisesOnly);
                PresetArm.KeepDifferent(o, KeepMentionsJudgedDifferent);
                o.ApplyConversationalPolicies();
            }),
    ];

    private static MemoryOptions Filled(MemoryOptions options) => options with { Recall = options.Recall with { FillFoldedEntityPlaces = true } };

    public static IReadOnlyList<string> All => [.. Baselines, .. Graph.Select(arm => arm.Name)];

    /// <summary>
    /// ILC-21: the arm with one identity component switched off; null keeps it unchanged. IKB-TIER2-RERUN adds the one
    /// variant that switches something on: <c>namesake-filter-on</c>, RecallOptions.NamesakeFilter, measured before it can
    /// become a default.
    /// </summary>
    public static GraphArm Ablate(GraphArm arm, string? ablation) => ablation switch
    {
        null => arm,
        "namesake-filter-on" => arm with { Memory = () => { var m = arm.Memory(); return m with { Recall = m.Recall with { NamesakeFilter = true } }; } },
        "adjudicator-off" => arm with { Identity = o => { arm.Identity!(o); o.MaxAdjudicationsPerIngestion = 0; } },
        "context-turns-off" => arm with { Memory = () => { var m = arm.Memory(); m.Extraction.ExtractionContextTurns = 0; return m; } },
        "context-rooted-off" => arm with { Identity = o =>
        {
            arm.Identity!(o);
            foreach (var type in o.Policies.Keys.ToList()) o.Policies[type] = o.Policies[type] with { ReviewContextRootedCandidates = false };
        } },
        _ => throw new ArgumentException($"Unknown identity ablation '{ablation}'.", nameof(ablation)),
    };
}
