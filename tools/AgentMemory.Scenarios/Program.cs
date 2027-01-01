using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AgentMemory.Abstractions.Services;
using AgentMemory.Inference;
using AgentMemory.Scenarios;
using AgentMemory.Scenarios.Memories;
using AgentMemory.Scenarios.PublicGold;
using Microsoft.Extensions.AI;
using Testcontainers.Neo4j;

// scenarios: a scripted history, written into each memory under test, then the same questions to each. What it checks
// is deterministic: the facts the store must hold, and the facts the prompt must contain, each in one item. Answers are
// logged for a person to read and never graded. Every model call, span and log line of the run is kept beside the report.
//
//   dotnet run --project tools/AgentMemory.Scenarios -- [--scenario <file>] [--arms a,b] [--max-calls 400]
//       [--output <dir>] [--budget-from <arm>] [--no-answers] [--uri bolt://... --password ...] [--dry-run]
//
// Independent identity gold (ILC-23; optional, needs a model and the corpus, never in CI):
//   ... --identity-validation --identity-writer [--legacy-comparison] --identity-gold ecbplus|conel2 [--dataset <dir>]
//       [--identity-gold-sessions <n>]
//   ... --identity-gold-select ecbplus|conel2 [--dataset <dir>] --out <slice.json>        (no model: freeze a slice)
//   ... --identity-gold-score --report <report.json> --gold <gold.json> --scenario <scenario.json> --view decisions|entities
//
// Identity Kinds Benchmark, tier 2 (IKB-2): a scenario with an answer key beside it (<name>.gold.json), under
// --identity-validation --identity-writer [--legacy-comparison]; every store is scored against the key, no model judges:
//   ... --scenario scenarios/identity-kinds/whos-who-v1.json --identity-validation --identity-writer [--legacy-comparison]
//   ... --identity-kinds-score --report <report.json> --scenario <scenario.json> [--gold <gold.json>]   (no model: re-score)
//   ... --identity-kinds-sessions <n>: the first n sessions only and the key's mentions in them (a trial; not comparable)
//   ... --paired-namesake-filter: each question also recalled twice on the same store, NamesakeFilter off and on, scored alike
//   ... --recall-line-judge: the identity arms' recall leaves out the lines the reader lists as a namesake's (RECALL-LINE-JUDGE)
//   ... --recall-line-judge-turns: with --recall-line-judge, the judge also reads the recalled turns (R9-JUDGE-TURNS)
//   ... --recall-line-judge-preferences-off: the judge does not read the recalled preferences (AREAS-P2-JUDGE-PREFS; on by default since 12 Dec)
//   ... --rerank-model <dir> [--recall-fact-rerank-pool <n>]: the identity arms register a local cross-encoder (model.onnx and
//       tokenizer.json in dir); their fact search fetches the measured pool (50), or n (0: off), and it keeps MaxFacts (AREAS-P3-RERANK)
//   ... --recall-relationships-by-id: recall finds the connections of facts identity has placed by id, not name (R9-REL-BY-ID)
//   ... --measure: a measurement run on a test set: the identity acceptance checks are reported as a count, not a gate,
//       and never print question ids or mentions; an incomplete run still exits 1
//   ... --ask-variants [areas]: after asking, the identity arms' stores are asked again under every subset of the wave-59 recall
//       switches, the answer judge on (R9-ASK-ONLY), or with "areas" under the sealed run's six arms (AREAS-SEALED-RUN);
//       reported as variants, each prompt scored like the run's own
//   ... --one-gate-every-lane: a dropped fact takes its source messages with it; a host key's veto reaches every lane (B-JUDGE-1)
//   ... --keep-mentions-judged-different: the identity writer arms keep a gated reference the identity reader judged a different
//       person as its own pending mention (B4a) instead of dropping it
//   ... --closure-premises-only: closure premises and proof classes, nothing held (with --identity-trace-out, each close's label)
//   ... --class-aware-close-across-only: as --class-aware-close, but only a close between two different identities is held
//   ... --class-aware-close: the identity writer arms hold a close that rests on a presumed or open link, or on two people, and keep
//       the old value live (B-FILE-3); closure premises and identity proof classes are turned on with it. The store snapshot then
//       lists the held closes (HeldCloses)
//   ... --recall-resolve-contested: recall resolves a name two people hold by the question's relation or title (R9-QUESTION-RESOLVE)
//   ... --memory-writer-unresolved-mentions: the identity-writer arms keep unresolved-mention records (R9-RECORD option 1, no
//       model call); the identity kinds line then says how many are usable (records; labelled; usable; covered; by origin)
//   ... --paired-line-judge: each question also recalled twice on the same store, the line judge off and on, scored alike
//   ... --identity-kinds-other <scenario.json>: a second owner's conversation (its key beside it), written into the same store after
//       the first and scored with its own key; an identity holding both owners' things is an isolation failure (ER-KIT)
//   ... --ask-other: with --identity-kinds-other, the second owner's questions are also asked of the second owner's store
//       (the same recall, and the paired judge readings with --paired-line-judge); reported as askedOther
//   ... --identity-profile coverage|strict: the measured identity profiles by name (R9-PROFILE-COVERAGE). Coverage, the
//       recommended one: --identity-offer-refused-references --identity-join-exact-names --writer-full-name-mentions
//       --identity-gated-candidates. Strict: the same without --identity-gated-candidates. Other flags still add to it.
//
// Models come from the environment, as AgentMemory.Inference resolves them (docs/configuration/inference-providers.md).
// The Recommended arm's judge is JEV and needs TYPESAFE_API_KEY.

Console.OutputEncoding = Encoding.UTF8;
CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;
CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;

var root = RepositoryRoot();
var identityValidation = args.Contains("--identity-validation");
var identityWriter = args.Contains("--identity-writer");
// R9-PROFILE-COVERAGE: the measured profiles by name; Coverage is the recommended one (owner, 10 Dec 2026).
var profileAt = Array.IndexOf(args, "--identity-profile");
if (profileAt >= 0)
{
    var profile = profileAt + 1 < args.Length ? args[profileAt + 1] : "";
    var switches = IdentityProfiles.Resolve(profile);
    if (switches is null)
    {
        Console.Error.WriteLine("--identity-profile takes coverage or strict.");
        return 2;
    }
    Arms.OfferRefusedWriterReferences = switches.OfferRefusedWriterReferences;
    Arms.JoinExactNameThings = switches.JoinExactNameThings;
    Arms.FullNameMentions = switches.FullNameMentions;
    Arms.GatedCandidates = switches.GatedCandidates;
    Console.WriteLine($"Identity profile: {profile} (--identity-profile).");
}
if (args.Contains("--identity-confirm-places-things")) Arms.ConfirmPlacesAndThings = true;
if (args.Contains("--identity-review-places-things")) Arms.ConfirmPlacesAndThings = false;
if (identityValidation) Console.WriteLine(Arms.ConfirmPlacesAndThings
    ? "IBP-2: places and things may be confirmed by the adjudicator (--identity-confirm-places-things)."
    : "IBP-2: places and things are kept for review (the library's default).");
// ER-REFUSE-TO-ASK: the identity-writer arms offer a reference the writer contract turned away for its name to the adjudicator.
if (args.Contains("--identity-offer-refused-references")) Arms.OfferRefusedWriterReferences = true;
if (identityValidation && Arms.OfferRefusedWriterReferences)
    Console.WriteLine("ER-REFUSE-TO-ASK: a writer's reference turned away for its name is offered to the adjudicator (--identity-offer-refused-references).");
if (args.Contains("--identity-join-exact-names")) Arms.JoinExactNameThings = true;
if (identityValidation && Arms.JoinExactNameThings)
    Console.WriteLine("ER-JOIN-EXACT: a thing whose only candidate has its exact proper name and type joins it (--identity-join-exact-names).");
// ER-FULL-NAME: the identity-writer arms' writer makes a shown person's full name said in the turn an implied reference.
if (args.Contains("--writer-full-name-mentions")) Arms.FullNameMentions = true;
if (args.Contains("--writer-namesake-view")) Arms.NamesakeView = true;
if (Arms.NamesakeView) Console.WriteLine("WRITER-VIEW: a bare first name two or more stored people have shows the writer all of them (--writer-namesake-view).");
if (identityValidation && Arms.FullNameMentions)
    Console.WriteLine("ER-FULL-NAME: a shown person's full name said in the turn is an implied reference (--writer-full-name-mentions).");
// LINK-SLICE: the writer proposes gated candidates that identity's reader decides on what the store bound to the entity.
if (args.Contains("--identity-gated-candidates")) Arms.GatedCandidates = true;
// RECALL-GATE (review 11 step 1): arms without a gate of their own get the retrieval gate on recall only (RecallGate).
if (args.Contains("--recall-gate")) RecallGate.On = true;
// READERS-TOGETHER (review 11 section 2.5 row 1): every asked variant starts its independent reader calls together.
if (args.Contains("--ask-readers-together")) RecallOverride.ReadersTogether = true;
if (identityValidation && Arms.GatedCandidates)
    Console.WriteLine("LINK-SLICE: refused links and stored names the reply is silent about are gated candidates a reader decides (--identity-gated-candidates).");
// R9-RECORD option 1: the writer lists the turn's names and identity keeps records of the mentions no kept path confirms.
if (args.Contains("--memory-writer-unresolved-mentions")) Arms.UnresolvedMentions = true;
if (identityValidation && Arms.UnresolvedMentions)
    Console.WriteLine("R9-RECORD: mentions no kept identity path confirms are kept as unresolved-mention records, no model call (--memory-writer-unresolved-mentions).");
// LINK-FACT-ENDS (round 7): fact ends naming one live stored entity the writer was not shown are gated candidates too.
if (args.Contains("--identity-fact-ends")) Arms.DecideStoredFactEnds = true;
// AREAS-P1-FILE: facts filed under their turn's decision by the name they say (store only; IdentityResolutionOptions.FileFactsByNameWord).
if (args.Contains("--identity-file-by-name")) Arms.FileFactsByNameWord = true;
if (Arms.FileFactsByNameWord)
    Console.WriteLine("AREAS-P1-FILE: facts are filed under their turn's decision by the name they say (--identity-file-by-name; store only).");
if (identityValidation && Arms.DecideStoredFactEnds)
    Console.WriteLine("LINK-FACT-ENDS: fact ends naming one live stored entity the writer was not shown are looked up for the gated reader (--identity-fact-ends).");
// READ-RECORDS: opt-in identity option, off unless named.
if (args.Contains("--identity-read-records")) Arms.ReadUnresolvedMentions = true;
if (args.Contains("--identity-place-names")) Arms.PlaceSharedNames = true;
if (args.Contains("--identity-name-word-review"))
{
    Arms.NameWordReview = true;
    Console.WriteLine("NAME-WORD-REVIEW: a short form inside a stored name (or the reverse) is held for the adjudicator (--identity-name-word-review).");
}
if (args.Contains("--identity-bind-fact-ends"))
{
    Arms.BindFactEnds = true;
    Console.WriteLine("FACT-END-BIND: a fact end holding the whole name of one undisputed stored person, organisation or place is bound to it, no model call (--identity-bind-fact-ends).");
}
if (args.Contains("--identity-new-person-review"))
{
    Arms.NewPersonReview = true;
    Console.WriteLine("NEW-PERSON-REVIEW: at each session's end each person stored as new is put to the identity reader with the session and the owner's earlier people, and joins the one it recognises (--identity-new-person-review).");
}
if (args.Contains("--identity-review-pending"))
{
    Arms.NewPersonReview = true;
    Arms.NewPersonReviewPending = true;
    Console.WriteLine("NPR-PENDING-END: the new-person review also shows and reviews people known only through a held mention (--identity-review-pending, implies --identity-new-person-review).");
}
if (args.Contains("--identity-consolidate-at-end"))
{
    Arms.ConsolidateAtEnd = true;
    Console.WriteLine("NPR-PENDING-END: the new-person review and the copy join run once after the last session, session by session; the held pass stays at each session's end (--identity-consolidate-at-end).");
}
if (args.Contains("--assist-answers"))
{
    Arms.AssistAnswers = true;
    Console.WriteLine("ASSIST-ANSWERS: after the last session the owner's open identity questions are answered from the Identity Kinds key by code, as the owner, one at a time, listed again after each; counts only (--assist-answers).");
}
if (args.Contains("--contract-check"))
{
    Arms.ContractCheck = true;
    Console.WriteLine("CONTRACT-CHECK: after the last session, the passes and any assisted answers, each writing store's owner is checked against the identity contract's five invariants; ids and counts only (--contract-check).");
}
if (args.Contains("--identity-copy-join"))
{
    Arms.CopyJoin = true;
    Console.WriteLine("COPY-JOIN: at each session's end a one-word person joins the single stored full name starting with its word, never two said in one message, no model call (--identity-copy-join).");
}
if (args.Contains("--identity-copy-join-pending"))
{
    Arms.CopyJoin = true;
    Arms.CopyJoinPending = true;
    Console.WriteLine("COPY-JOIN-PENDING: the copy join also joins people kept apart by a pending decision; a confirmed decision's observation stays out (--identity-copy-join-pending, implies --identity-copy-join).");
}
if (args.Contains("--report-about"))
{
    Arms.ReportAbout = true;
    Console.WriteLine("REPORT-ABOUT: the identity snapshot lists each live fact's ABOUT edges beside its bindings (--report-about, a report switch only)");
}
if (args.Contains("--identity-whole-record"))
{
    Arms.WholeRecord = true;
    Console.WriteLine("WHOLE-RECORD: a held identity record keeps its candidates and source messages on the graph, and the held-record pass writes every answer it gives (--identity-whole-record, design 44 phase 1).");
}
// HELD-RECORD-PASS (design 41): at the end of each session the held records are decided; off unless --identity-held-pass.
HeldPassSettings heldPass;
try { heldPass = HeldPassFlags.Parse(args); }
catch (ArgumentException error) { Console.Error.WriteLine(error.Message); return 2; }
Arms.HeldPass = heldPass;
if (heldPass.Enabled) Console.WriteLine(heldPass.Describe());
if (heldPass.Model is not null && !identityValidation)
{
    Console.Error.WriteLine("--held-pass-model needs --identity-validation (the metered clients).");
    return 2;
}
if (Arms.ReadUnresolvedMentions)
    Console.WriteLine("READ-RECORDS: scanned unresolved-mention records are read by the gated reader (--identity-read-records).");
if (Arms.PlaceSharedNames)
    Console.WriteLine("SHARED-NAME-PLACE: the gated reader chooses among same-named candidates (--identity-place-names).");
var identityFullScenario = args.Contains("--identity-full-scenario");
// NAMESAKE-FILTER-WHERE-IT-LEAKS: every question is also recalled twice on the same store, RecallOptions.NamesakeFilter off
// and on, both rendered alike from the recalled items, and each scored for its needs and namesake mentions.
var pairedNamesakeFilter = args.Contains("--paired-namesake-filter");
// RECALL-LINE-JUDGE (round 7): the identity arms' recall leaves out the lines the identity reader lists as about a namesake of
// the one the question asks about; --paired-line-judge also recalls every question twice on the same store, judge off and
// on, rendered alike (profile lines included) and scored for needs and namesake mentions.
if (args.Contains("--recall-line-judge")) Arms.LineJudge = true;
if (args.Contains("--recall-line-judge-turns")) Arms.LineJudgeTurns = true;
if (args.Contains("--recall-line-judge-preferences")) Arms.LineJudgePreferences = true;
if (args.Contains("--recall-line-judge-preferences-off")) Arms.LineJudgePreferences = false;
var rerankPoolAt = Array.IndexOf(args, "--recall-fact-rerank-pool");
var rerankModelAt = Array.IndexOf(args, "--rerank-model");
if (rerankPoolAt >= 0 || rerankModelAt >= 0)
{
    // --rerank-model registers the local cross-encoder for the identity arms; the pool is then the library's default
    // (RecallOptions.DefaultFactRerankPool) unless --recall-fact-rerank-pool names one (0: off).
    int? pool = null;
    var modelOk = rerankModelAt >= 0 && rerankModelAt + 1 < args.Length && File.Exists(Path.Combine(args[rerankModelAt + 1], "model.onnx"));
    var poolOk = rerankPoolAt < 0;
    if (!poolOk && rerankPoolAt + 1 < args.Length
        && int.TryParse(args[rerankPoolAt + 1], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var named))
    {
        pool = named;
        poolOk = true;
    }
    if (!modelOk || !poolOk)
    {
        Console.Error.WriteLine("--rerank-model <dir> needs model.onnx and tokenizer.json in dir; --recall-fact-rerank-pool <n> needs --rerank-model.");
        return 2;
    }
    // The library's reranking is opt-in (since the 12 Dec sealed run): --rerank-model alone sets the measured pool.
    Arms.FactRerankPool = pool ?? AgentMemory.Abstractions.Options.RecallOptions.DefaultFactRerankPool;
    Arms.RerankModel = args[rerankModelAt + 1];
    Console.WriteLine($"AREAS-P3-RERANK: the identity arms' fact search fetches {Arms.FactRerankPool} and the local cross-encoder keeps MaxFacts (--rerank-model, --recall-fact-rerank-pool).");
}
if (Arms.LineJudgePreferences)
    Console.WriteLine("AREAS-P2-JUDGE-PREFS: the line judge also reads the recalled preferences (the default; --recall-line-judge-preferences-off; nothing without --recall-line-judge).");
if (args.Contains("--recall-relationships-by-id")) Arms.RelationshipsById = true;
// R9-EXACT-VECTOR-SCORES: exact cosine on the index's candidates (Neo4jOptions.ExactVectorScores), for exact replays.
if (args.Contains("--exact-vector-scores")) Arms.ExactVectorScores = true;
if (Arms.ExactVectorScores)
    Console.WriteLine("R9-EXACT-VECTOR-SCORES: vector searches score the index's candidates with the exact cosine (--exact-vector-scores).");
if (args.Contains("--ordered-ids")) Arms.OrderedIds = true;
// TRACE-2a: the write-time identity trace, one JSONL line per decision (ids and codes only; the owner is in each record).
if (Argument("--identity-trace-out") is { Length: > 0 } traceOut)
{
    Arms.IdentityTraceOut = traceOut;
    Console.WriteLine($"TRACE-2a: write-time identity decisions are appended to {traceOut} (--identity-trace-out).");
}
// ISOLATION: owner-first entity and preference vector search (MemoryOptions.OwnerFirstEntityAndPreferenceSearch).
if (args.Contains("--owner-first-entities")) Arms.OwnerFirstEntities = true;
if (Arms.OwnerFirstEntities)
    Console.WriteLine("ISOLATION: entity and preference vector search scan a small owner's own rows exactly (--owner-first-entities).");
// OWNERFIRST-ID: owner-first identity candidate lookups (MemoryOptions.OwnerFirstIdentityCandidates).
if (args.Contains("--owner-first-identity")) Arms.OwnerFirstIdentity = true;
if (Argument("--owner-first-identity-owner") is { Length: > 0 } ofidOwner) { Arms.OwnerFirstIdentity = true; Arms.OwnerFirstIdentityOwner = ofidOwner; }
if (Arms.OwnerFirstIdentity)
    Console.WriteLine("OWNERFIRST-ID: identity candidate lookups score a small owner's own entities directly (--owner-first-identity).");
if (Arms.OrderedIds)
    Console.WriteLine("DETERMINISTIC-IDS: each store's ids sort in the order they were made; on the run's own database they and the owner suffixes are the same on every rebuild, so a rebuilt store keeps the same ties (--ordered-ids).");
if (args.Contains("--recall-resolve-contested")) Arms.ResolveContested = true;
// ONE-GATE-EVERY-LANE: the verdict follows a dropped fact to its source messages; the host key's veto reaches every lane.
if (args.Contains("--one-gate-every-lane")) Arms.OneGateEveryLane = true;
if (Arms.OneGateEveryLane)
    Console.WriteLine("ONE-GATE-EVERY-LANE: a fact the line judge drops takes its source messages with it, and a host key's veto reaches every lane (--one-gate-every-lane).");
// CLASS-AWARE-CLOSE (B-FILE-3): a close that is not hard is held; the identity writer arms only.
if (args.Contains("--class-aware-close")) Arms.ClassAwareClose = true;
// CLOSE-ACROSS (1 Jan 2027): class-aware close that holds only a close between two identities.
if (args.Contains("--class-aware-close-across-only")) { Arms.ClassAwareClose = true; Arms.CloseAcrossIdentitiesOnly = true; }
if (args.Contains("--closure-premises-only")) Arms.ClosurePremisesOnly = true;
if (Arms.ClosurePremisesOnly)
    Console.WriteLine("PREMISES-ONLY: the identity writer arms record every close's premise with proof classes and hold nothing (--closure-premises-only).");
if (Arms.CloseAcrossIdentitiesOnly)
    Console.WriteLine("CLOSE-ACROSS: the class-aware close holds only a close between two different identities; one identity closes as before (--class-aware-close-across-only).");
// B4a KEEP-DIFFERENT: a gated reference the identity reader judged a different person is kept as its own pending mention.
if (args.Contains("--keep-mentions-judged-different")) Arms.KeepMentionsJudgedDifferent = true;
if (Arms.KeepMentionsJudgedDifferent)
    Console.WriteLine("KEEP-DIFFERENT: the identity writer arms keep a gated reference the identity reader judged a different person as its own pending mention (--keep-mentions-judged-different).");
if (Arms.ClassAwareClose)
    Console.WriteLine("CLASS-AWARE-CLOSE: the identity writer arms hold a close that rests on a presumed or open link, or on two people, and keep the old value live (--class-aware-close); closure premises and identity proof classes are turned on with it, which it rests on.");
if (Arms.ResolveContested)
    Console.WriteLine("R9-QUESTION-RESOLVE: recall resolves contested names by the question's own words (--recall-resolve-contested).");
if (Arms.RelationshipsById)
    Console.WriteLine("R9-REL-BY-ID: recall finds the connections of placed facts by identity (--recall-relationships-by-id).");
if (Arms.LineJudgeTurns)
    Console.WriteLine("R9-JUDGE-TURNS: the line judge also reads the recalled turns (--recall-line-judge-turns; nothing without --recall-line-judge).");
if (Arms.LineJudge)
    Console.WriteLine("RECALL-LINE-JUDGE: recall asks the identity reader to leave out a namesake's lines (--recall-line-judge).");
var pairedLineJudge = args.Contains("--paired-line-judge");
var askOther = args.Contains("--ask-other");
// R9-ASK-ONLY: after the asking, the identity arms' stores are asked again under every subset of the wave-59 recall
// switches (RecallVariants), the answer judge on, through the prompt path; counts only on the console.
var askVariants = args.Contains("--ask-variants");
// 12 Dec: a measurement run on a test set; the identity acceptance checks are counted, not a gate (see the run's end).
var measureRun = args.Contains("--measure");
// STORE-ONLY (25 Dec 2026): write the stores and the report, but ask no question (neither owner's, no variant): a linking
// change is scored from the stores alone, at the write phase's cost. Off, nothing changes.
var skipAsking = args.Contains("--skip-asking");
// READERS-TOGETHER live sample (26 Dec 2026): --variants-only asks the variants but not the arms' own questions, and
// --ask-first <n> asks the variants the first n questions of each owner only. Off, every question is asked as before.
var variantsOnly = args.Contains("--variants-only");
var askFirstAt = Array.IndexOf(args, "--ask-first");
var askFirst = askFirstAt >= 0 && askFirstAt + 1 < args.Length && int.TryParse(args[askFirstAt + 1], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var firstN) && firstN > 0 ? firstN : int.MaxValue;
// AREAS-SEALED-RUN: "--ask-variants areas" asks the six arms of the sealed run's register instead of the wave-59 subsets.
var askVariantsAt = Array.IndexOf(args, "--ask-variants");
var areasVariants = askVariantsAt >= 0 && askVariantsAt + 1 < args.Length && args[askVariantsAt + 1] == "areas";
// FACT-SELECT: with the areas plan, also ask under the selection reader (variant S).
var askSelect = args.Contains("--ask-select");
var askSelectPicks = args.Contains("--ask-select-picks");
var askPastMessages = args.Contains("--ask-past-messages");
var askPastPartly = args.Contains("--ask-past-partly");
var askPastKept = args.Contains("--ask-past-kept");
var askReferentLane = args.Contains("--ask-referent-lane");
var askRelationAnchor = args.Contains("--ask-relation-anchor");
var askLaneDepth = args.Contains("--ask-lane-depth");
var askHarvest = args.Contains("--ask-harvest");
var askEdges = args.Contains("--ask-edges");
var askPastJudged = args.Contains("--ask-past-judged");
var askSourceQuotes = args.Contains("--ask-source-quotes");
var askPastKeptThree = args.Contains("--ask-past-kept3");
var askOneGate = args.Contains("--ask-one-gate");
var askDetailsOn = args.Contains("--ask-details-on");
var askEvidenceEditor = args.Contains("--ask-evidence-editor");
// EDITOR-LIB4: the editor on every question (S60PEWKLAEGXA), and with the name hop as well (S60PEWKLAEGXAH).
var askEditorEvery = args.Contains("--ask-editor-every");
var askEditorHop = args.Contains("--ask-editor-hop");
var askEditorHopRank = args.Contains("--ask-editor-hop-rank");
// PROFILE-GATE (strategy review 10 step 2c): S60PEWKLAEGF, the profile block yields once the reader kept three picks.
var askProfileGate = args.Contains("--ask-profile-gate");
// LANE-OFF (review 11 step 3): with the shipped stack, also ask S60PEWKLAEG with the referent lane off (S60PEWKAEG).
var askLaneOff = args.Contains("--ask-lane-off");
// ENTITIES-AFTER-PICKS (strategy BLOCK-CEILING, 28 Dec): with --ask-lane-off, also ask S60PEWKAEG with the entities block left
// out once the reader's reply was read (S60PEWKAEGN).
var askEntitiesAfterPicks = args.Contains("--ask-entities-after-picks");
// READER-COMPLETE (strategy REGISTER 29 Dec): adds S60PEWKAEGNC beside S60PEWKAEGN.
var askReaderComplete = args.Contains("--ask-reader-complete");
// SELECT-FILL (strategy REGISTER 29 Dec): adds S60PEWKAEGNF (picks-only off) beside S60PEWKAEGN.
var askSelectFill = args.Contains("--ask-select-fill");
// JUDGE-ALL (strategy REGISTER 30 Dec): adds S60PEWKAEGNJ (the judge reads turns and preferences too) beside S60PEWKAEGN.
var askJudgeAll = args.Contains("--ask-judge-all");
// PICK-CAP (strategy REGISTER 30 Dec): adds S60PEWKAEGNM (up to 20 of the reader's picks kept) beside S60PEWKAEGN.
var askPickCap = args.Contains("--ask-pick-cap");
// HISTORY-NOTES (strategy REGISTER 31 Dec): adds S60PEWKAEGNH (the fact reader shown each line's history note) beside S60PEWKAEGN.
var askHistoryNotes = args.Contains("--ask-history-notes");
// DEFAULT-EVIDENCE (strategy review 10 step 3): --ask-recommended adds REC, today's Recommended recall, to the areas variants.
var askRecommended = args.Contains("--ask-recommended");
if (askPastMessages) Arms.StampOwner = true;
RecallOverride.Enabled = askVariants;
var variants = new List<object>();
if(identityFullScenario && (!identityValidation || !identityWriter))
{
    Console.Error.WriteLine("--identity-full-scenario requires --identity-validation --identity-writer.");
    return 2;
}
// ── ILC-23: the independent identity gold. Off unless asked; no model in its two offline commands ─────────
if (Argument("--identity-gold-select") is { } selectName)
{
    var selectFrom = PublicGoldSet.ResolveDataset(selectName, Argument("--dataset"), Environment.GetEnvironmentVariable, root);
    if (selectFrom is null || Argument("--out") is not { } selectOut)
    {
        Console.Error.WriteLine($"--identity-gold-select needs the corpus and --out. {PublicGoldSet.DownloadHint(selectName)}");
        return 2;
    }
    await File.WriteAllTextAsync(selectOut, PublicGoldSet.SelectJson(selectName, selectFrom) + "\n");
    Console.WriteLine($"slice written: {selectOut}");
    return 0;
}
if (args.Contains("--identity-gold-score"))
{
    if (Argument("--report") is not { } scoreReport || Argument("--gold") is not { } scoreGold || Argument("--scenario") is not { } scoreScenario || Argument("--view") is not { } scoreView)
    {
        Console.Error.WriteLine("--identity-gold-score needs --report, --gold, --scenario and --view decisions|entities.");
        return 2;
    }
    var scoredScenario = Scenario.Load(scoreScenario);
    var scoredGold = IdentityGold.Load(scoreGold);
    if (scoredGold.ScenarioSha256 != scoredScenario.Sha256)
    {
        Console.Error.WriteLine("The scenario does not match the gold.");
        return 2;
    }
    using var recorded = JsonDocument.Parse(await File.ReadAllBytesAsync(scoreReport));
    var recordedStore = recorded.RootElement.GetProperty("stores").EnumerateObject().Select(p => p.Value).First(v => v.ValueKind == JsonValueKind.Object);
    Console.WriteLine(JsonSerializer.Serialize(IdentityGoldScorer.Score(scoredGold, scoredScenario.Turns().Select(t => t.Text).ToList(), recordedStore, scoreView), IdentityGold.Json));
    return 0;
}
if (args.Contains("--identity-kinds-score"))
{
    if (Argument("--report") is not { } kindsReport || Argument("--scenario") is not { } kindsScenarioPath)
    {
        Console.Error.WriteLine("--identity-kinds-score needs --report and --scenario (and --gold unless the key is beside the scenario).");
        return 2;
    }
    var kindsScenario = Scenario.Load(kindsScenarioPath);
    var kindsKeyPath = Argument("--gold") ?? IdentityKindsGold.BesideScenario(kindsScenarioPath);
    if (kindsKeyPath is null)
    {
        Console.Error.WriteLine($"No answer key beside {kindsScenarioPath}; give --gold.");
        return 2;
    }
    var kindsKey = IdentityKindsGold.Load(kindsKeyPath);
    kindsKey.CheckAgainst(kindsScenario);
    using var kindsRecorded = JsonDocument.Parse(await File.ReadAllBytesAsync(kindsReport));
    var rescored = kindsRecorded.RootElement.GetProperty("stores").EnumerateObject()
        .Where(p => p.Value.ValueKind == JsonValueKind.Object && p.Value.TryGetProperty("entities", out _))
        .ToDictionary(p => p.Name, p => IdentityKindsScorer.Score(kindsKey, kindsScenario, p.Value,
            p.Value.GetProperty("identity").ValueKind == JsonValueKind.Null ? IdentityGoldScorer.EntitiesView : IdentityGoldScorer.DecisionsView));
    Console.WriteLine(JsonSerializer.Serialize(rescored, IdentityGold.Json));
    return 0;
}
var goldName = Argument("--identity-gold");
if (goldName is not null && (!identityValidation || !identityWriter || identityFullScenario || Argument("--scenario") is not null || !PublicGoldSet.Names.Contains(goldName)))
{
    Console.Error.WriteLine($"--identity-gold {string.Join("|", PublicGoldSet.Names)} requires --identity-validation --identity-writer, without --scenario or --identity-full-scenario.");
    return 2;
}
Scenario scenario;
string? kindsGoldPath = null;
IdentityGold? gold = null;
string? goldSlice = null;
int? goldSessions = Argument("--identity-gold-sessions") is { } limitText ? int.Parse(limitText, CultureInfo.InvariantCulture) : null;
if (goldName is not null)
{
    var dataset = PublicGoldSet.ResolveDataset(goldName, Argument("--dataset"), Environment.GetEnvironmentVariable, root);
    if (dataset is null)
    {
        Console.Error.WriteLine($"No {goldName} corpus. {PublicGoldSet.DownloadHint(goldName)}");
        return 2;
    }
    var slicePath = Argument("--identity-gold-slice") ?? PublicGoldSet.SlicePath(goldName, AppContext.BaseDirectory);
    if (!File.Exists(slicePath))
    {
        Console.Error.WriteLine($"No frozen slice at {slicePath}; freeze one with --identity-gold-select.");
        return 2;
    }
    (scenario, gold, goldSlice) = PublicGoldSet.Build(goldName, slicePath, dataset, goldSessions);
}
else
{
    var scenarioPath = Argument("--scenario") ?? (identityValidation ? Path.Combine(AppContext.BaseDirectory, "scenarios", "identity-validation", "dates.json") : Path.Combine(AppContext.BaseDirectory, "scenarios", "bruna-go-live.json"));
    scenario = Scenario.Load(scenarioPath);
    if(identityFullScenario) scenario=BarilocheValidation.Apply(scenario);
    kindsGoldPath = identityValidation ? Argument("--identity-kinds-gold") ?? IdentityKindsGold.BesideScenario(scenarioPath) : null;
}
// IKB-2: the Identity Kinds answer key, checked against the scenario before any model is called.
var kindsGold = kindsGoldPath is null ? null : IdentityKindsGold.Load(kindsGoldPath);
kindsGold?.CheckAgainst(scenario);
int? kindsSessions = Argument("--identity-kinds-sessions") is { } kindsLimit ? int.Parse(kindsLimit, CultureInfo.InvariantCulture) : null;
if (kindsSessions is { } keep)
{
    if (kindsGold is null || keep < 1 || keep >= scenario.Sessions.Count)
    {
        Console.Error.WriteLine($"--identity-kinds-sessions needs an Identity Kinds scenario and a number from 1 to {scenario.Sessions.Count - 1}.");
        return 2;
    }
    // A trial of the plumbing (IKB-3's one-session run): the history cut, and the key cut to what that history mentions.
    scenario = scenario with { Sessions = scenario.Sessions.Take(keep).ToArray() };
    var said = scenario.Turns().Count();
    var mentioned = kindsGold.Mentions.Where(m => m.Statement <= said).ToArray();
    var kept = mentioned.Select(m => m.Thing).ToHashSet(StringComparer.Ordinal);
    kindsGold = kindsGold with
    {
        Mentions = mentioned,
        Things = kindsGold.Things.Where(t => kept.Contains(t.Id)).ToArray(),
        Namesakes = kindsGold.Namesakes.Where(n => kept.Contains(n.A) && kept.Contains(n.B)).ToArray(),
    };
    kindsGold.CheckAgainst(scenario);
}
// ER-KIT isolation pair: a second owner's conversation, with its own key, written into the same store after the first.
Scenario? otherScenario = null;
IdentityKindsGold? otherGold = null;
if (Argument("--identity-kinds-other") is { } otherPath)
{
    otherScenario = Scenario.Load(otherPath);
    otherGold = IdentityKindsGold.BesideScenario(otherPath) is { } otherKey ? IdentityKindsGold.Load(otherKey) : null;
    if (kindsGold is null || otherGold is null || kindsSessions is not null || otherScenario.Owner == scenario.Owner)
    {
        Console.Error.WriteLine("--identity-kinds-other needs an Identity Kinds scenario (no --identity-kinds-sessions), and another owner's scenario with its key beside it.");
        return 2;
    }
    otherGold.CheckAgainst(otherScenario);
}
if (Arms.AssistAnswers && kindsGold is null)
{
    Console.Error.WriteLine("--assist-answers needs an Identity Kinds scenario with its key beside it (--identity-validation --identity-writer).");
    return 2;
}
if (kindsGold is not null && !identityWriter)
{
    Console.Error.WriteLine("An Identity Kinds scenario runs with the store-aware writer: add --identity-writer (and --legacy-comparison for the old resolver).");
    return 2;
}
var goldPolicy = goldName is not null ? $"identity-gold-{goldName}-v1" : kindsGold is not null ? $"identity-kinds-{kindsGold.Name}-v{kindsGold.Version}" : null;
var identityPlan=goldName is not null || kindsGold is not null?IdentityValidationClients.PlanFor(true,goldPolicy):identityFullScenario?IdentityValidationClients.FullScenarioPlan:IdentityValidationClients.Plan;
// The old model under the same metered campaign, models and answer key as the identity arm (head-to-head).
var legacyComparison = args.Contains("--legacy-comparison");
var validationArm = legacyComparison ? "graph-legacy-writer" : identityWriter ? "graph-identity-writer" : "graph-identity-unified";
var armNames = (Argument("--arms") ?? (identityValidation ? validationArm : string.Join(',', Arms.All.Where(name => !name.StartsWith("graph-identity-",StringComparison.Ordinal) && name != "graph-legacy-writer" && !name.EndsWith("-filled", StringComparison.Ordinal))))).Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
var unknown = armNames.Except(Arms.All).ToList();
if (unknown.Count > 0)
{
    Console.Error.WriteLine($"Unknown arm(s): {string.Join(", ", unknown)}. Known: {string.Join(", ", Arms.All)}.");
    return 2;
}

// IBP-1b: the validation arm may be joined by its recall-only "-filled" twin, which reads its store and writes nothing.
if (identityValidation && !(armNames.Length == 1 && armNames[0] == validationArm ||
        armNames.Length == 2 && armNames[0] == validationArm && armNames[1] == validationArm + "-filled") || legacyComparison && !(identityValidation && identityWriter) ||
    !identityValidation && (identityWriter || armNames.Any(name=>name.StartsWith("graph-identity-",StringComparison.Ordinal) || name == "graph-legacy-writer")))
{
    Console.Error.WriteLine("Identity arms require --identity-validation; --identity-writer selects the store-aware variant, alone under the same campaign budget.");
    return 2;
}

var maxCalls = int.Parse(Argument("--max-calls") ?? (gold is not null || kindsGold is not null ? ((scenario.Turns().Count() + (otherScenario?.Turns().Count() ?? 0)) * 5 / 2 + 20).ToString(CultureInfo.InvariantCulture) : identityFullScenario ? (scenario.Turns().Count() > 49 ? "320" : "120") : identityValidation ? "60" : "400"), CultureInfo.InvariantCulture);
var answers = !args.Contains("--no-answers");
// ILC-21 ablation: one identity component off, same arm otherwise; recorded in the report fingerprint.
var ablation = Argument("--identity-ablation");
if (ablation is not null && !(identityValidation && identityWriter && !legacyComparison))
{
    Console.Error.WriteLine("--identity-ablation applies to the identity writer arm under --identity-validation only.");
    return 2;
}
var graphArms = Arms.Graph.Where(arm => armNames.Contains(arm.Name)).Select(arm => Arms.Ablate(arm, ablation)).ToList();
// WRITER-QUOTES-REQUIRED's arm B: every graph arm's writer requires its quotes (LlmExtractionOptions.MemoryWriterRequireQuotes).
var requireQuotes = args.Contains("--writer-require-quotes");
if (requireQuotes)
    graphArms = [.. graphArms.Select(arm => arm with { Extraction = o => { arm.Extraction(o); o.MemoryWriterRequireQuotes = true; } })];
// PRESET-EQUALITY (--preset-evidence-selection): the identity writer arm built from the library's evidence-selection preset
// (MemoryOptions.CreateEvidenceSelection and the two ApplyEvidenceSelection halves) instead of the tool's flags, so a replay
// shows whether what ships equals what the sealed reads measured. Retries stay off, as in every scenario arm.
if (args.Contains("--preset-evidence-selection"))
{
    graphArms = [.. graphArms.Select(arm => arm.Writes != "identity-writer" ? arm : arm with
    {
        // The preset starts its readers together (26 Dec); here the run's --ask-readers-together switch decides, so a store's
        // own recalls and every recorded read replay as they ran (the adjudicator takes one call at a time without it).
        Memory = () =>
        {
            var memory = AgentMemory.Abstractions.Options.MemoryOptions.CreateEvidenceSelection();
            return PresetArm.Closing(memory with { Recall = PresetArm.Recall(memory.Recall with { ReadersTogether = RecallOverride.ReadersTogether }, Arms.OneGateEveryLane) },
                Arms.ClassAwareClose, Arms.CloseAcrossIdentitiesOnly, Arms.ClosurePremisesOnly);
        },
        // The writer half adds the opt-in writer switches the preset leaves off (WRITER-VIEW's wiring check, 31 Dec 2026).
        Extraction = o => PresetArm.Writer(o, Arms.NamesakeView, requireQuotes),
        // Opt-in additions the preset leaves off (--identity-place-names, --identity-bind-fact-ends,
        // --identity-name-word-review); without them, the preset as it ships (PresetArm).
        Identity = o => { PresetArm.Identity(o, Arms.PlaceSharedNames, Arms.BindFactEnds, Arms.NameWordReview); Arms.HeldPass.Apply(o); if (Arms.CopyJoin) { o.CopyJoinPass.Enabled = true; o.CopyJoinPass.JoinPendingIdentities = Arms.CopyJoinPending; } if (Arms.NewPersonReview) { o.NewPersonReview.Enabled = true; o.NewPersonReview.IncludePendingIdentities = Arms.NewPersonReviewPending; } if (Arms.WholeRecord) o.WholeRecord.Enabled = true; PresetArm.ClosingProof(o, Arms.ClassAwareClose, Arms.ClosurePremisesOnly); PresetArm.KeepDifferent(o, Arms.KeepMentionsJudgedDifferent); },
    })];
    Console.WriteLine("PRESET-EQUALITY: the identity writer arm uses the evidence-selection preset (--preset-evidence-selection).");
    if (heldPass.Enabled) Console.WriteLine("PRESET-EQUALITY: --identity-held-pass and its options are added on top of the preset, which leaves the pass off.");
    if (Arms.CopyJoin) Console.WriteLine("PRESET-EQUALITY: --identity-copy-join is added on top of the preset, which leaves the pass off.");
    if (Arms.NewPersonReview) Console.WriteLine("PRESET-EQUALITY: --identity-new-person-review is added on top of the preset, which leaves the pass off.");
    if (Arms.WholeRecord) Console.WriteLine("PRESET-EQUALITY: --identity-whole-record is added on top of the preset, which leaves it off.");
    if (Arms.OneGateEveryLane) Console.WriteLine("PRESET-EQUALITY: --one-gate-every-lane is added on top of the preset, which leaves it off.");
    if (Arms.KeepMentionsJudgedDifferent) Console.WriteLine("PRESET-EQUALITY: --keep-mentions-judged-different is added on top of the preset, which leaves it off.");
    if (Arms.ClassAwareClose) Console.WriteLine("PRESET-EQUALITY: --class-aware-close is added on top of the preset, which leaves it off, with closure premises and identity proof classes, which it rests on and the preset leaves off too.");
    if (Arms.NamesakeView) Console.WriteLine("PRESET-EQUALITY: --writer-namesake-view is added on top of the preset, which leaves it off.");
    if (requireQuotes) Console.WriteLine("PRESET-EQUALITY: --writer-require-quotes is added on top of the preset, which leaves it off.");
    var writerIgnored = PresetArm.WriterIgnoredUnderPreset(Arms.FullNameMentions, Arms.GatedCandidates, Arms.UnresolvedMentions);
    if (writerIgnored.Count > 0)
        Console.WriteLine($"PRESET-EQUALITY: the preset decides these writer switches itself, so the run does not apply them: {string.Join(", ", writerIgnored)}.");
    var ignored = PresetArm.IgnoredUnderPreset(Arms.ConfirmPlacesAndThings, Arms.DecideStoredFactEnds, Arms.FileFactsByNameWord,
        Arms.OfferRefusedWriterReferences, Arms.JoinExactNameThings, Arms.ReadUnresolvedMentions);
    if (Arms.NameWordReview) Console.WriteLine("PRESET-EQUALITY: --identity-name-word-review is added on top of the preset, which leaves it off.");
    if (ignored.Count > 0)
        Console.WriteLine($"PRESET-EQUALITY: the preset decides these itself, so the run does not apply them: {string.Join(", ", ignored)}.");
}
var budgetFrom = Argument("--budget-from") ?? graphArms.FirstOrDefault()?.Name;
var stamp = DateTimeOffset.UtcNow.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
var output = Path.GetFullPath(Argument("--output") ?? Path.Combine(root, "artifacts", "evaluation", "scenarios", $"{scenario.Name}-{stamp}"));
var turns = scenario.Turns().ToList();
var writers = graphArms.GroupBy(arm => arm.Writes).Select(group => group.First().Name).ToHashSet();

Console.WriteLine();
Console.WriteLine($"SCENARIO  {scenario.Name}: {turns.Count} statements in {scenario.Sessions.Count} sessions, {scenario.Questions.Count} questions, asked {scenario.AskedOn:yyyy-MM-dd}");
Console.WriteLine($"  arms      {string.Join(", ", armNames)}");
Console.WriteLine($"  writes    {string.Join(", ", writers)} (the others recall from the store their writer wrote)");
if (identityValidation) Console.WriteLine($"  budget    persistent campaign: at most ${IdentityValidationClients.CampaignMaximumUsd} reserved, {IdentityValidationClients.ChatAttemptLimit()} chat and {IdentityValidationClients.CampaignEmbeddingAttempts} embedding HTTP attempts; no external retrieval/update judge");
else Console.WriteLine($"  calls     at most {maxCalls}; about {writers.Count * turns.Count * 2} to write, {graphArms.Count * scenario.Questions.Count} judge calls, {(answers ? armNames.Length * scenario.Questions.Count : 0)} answers");
Console.WriteLine($"  output    {output}");
if (identityValidation) Console.WriteLine(JsonSerializer.Serialize(new { inference=identityPlan,assertionPolicy=goldPolicy??(identityFullScenario?BarilocheValidation.Version:"identity-four-cases"),effectiveIngestion=identityWriter?"Store-aware writer + DatesFromText + chat update fallback; no external retrieval judge":"Explicit unified extractor control",eventDetailsRequested=true,writerEventIdentitiesRequested=identityWriter },new JsonSerializerOptions { WriteIndented=true }));
if (kindsGold is not null) Console.WriteLine($"  key       {kindsGold.Name} v{kindsGold.Version}{(kindsSessions is { } cut ? $", first {cut} session(s) only (a trial, not comparable)" : "")}: {kindsGold.Things.Count} real things ({string.Join(", ", kindsGold.Things.GroupBy(t => t.Kind).OrderBy(g => g.Key, StringComparer.Ordinal).Select(g => $"{g.Key} {g.Count()}"))}), {kindsGold.Namesakes.Count} namesake pairs, {kindsGold.Mentions.Count} mentions; at most {maxCalls} model calls");
if (gold is not null) Console.WriteLine($"  gold      {gold.Version}: {gold.Groups.Count} groups ({string.Join(", ", gold.Groups.Values.GroupBy(g => g.Kind).OrderBy(g => g.Key, StringComparer.Ordinal).Select(g => $"{g.Key} {g.Count()}"))}), slice {goldSlice}{(goldSessions is { } n ? $", first {n} sessions only (not comparable)" : "")}");
if (args.Contains("--dry-run")) return 0;

Directory.CreateDirectory(output);
if (Arms.RerankModel is not null) RerankTrace.Path = Path.Combine(output, "rerank.jsonl");
if (Arms.LineJudge) JudgeTrace.Path = Path.Combine(output, "judge.jsonl");
var resolution = InferenceProviderEnvironment.Resolve();
if (resolution.Settings is not { } settings)
{
    Console.Error.WriteLine($"No model is configured. {resolution.Diagnostic} {resolution.EmbeddingDiagnostic}");
    return 2;
}

if (!InferenceClientFactory.TryCreateChatClient(settings, "scenario", out var chat, out var whyNoChat, generousTimeout: true))
{
    Console.Error.WriteLine($"Could not create the chat model. {whyNoChat}");
    return 2;
}

if (!InferenceClientFactory.TryCreateEmbeddingGenerator(settings, out var embeddings, out var whyNoEmbeddings))
{
    Console.Error.WriteLine($"Could not create the embedding model. {whyNoEmbeddings}");
    return 2;
}

if (graphArms.Any(arm => arm.Judge) && string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("TYPESAFE_API_KEY")))
{
    Console.Error.WriteLine("A Recommended arm needs its judge: set TYPESAFE_API_KEY.");
    return 2;
}

// R9-REPLAY (wave 59, M1 table n): --replay-from <run dir>[;<run dir>...] serves the model replies those runs recorded
// (their inference-http.jsonl) for byte-identical requests. --replay-misses fail (the default: a dry replay, nothing is sent)
// or live (only the misses go to the provider, metered and paced). Identity validation only.
var replay = Argument("--replay-from") is { } replayFrom
    ? new RecordedReplies(replayFrom.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(dir => Path.Combine(dir, "inference-http.jsonl")),
        Argument("--replay-misses") switch
        {
            null or "fail" => ReplayMisses.Fail,
            "live" => ReplayMisses.Live,
            var other => throw new ArgumentException($"--replay-misses takes fail or live, not {other}."),
        })
    : null;
if (replay is not null && !identityValidation)
{
    Console.Error.WriteLine("--replay-from requires --identity-validation (the metered clients).");
    return 2;
}
if (replay is not null)
    Console.WriteLine($"  replay    {replay.Recorded} recorded replies; misses {(replay.Misses == ReplayMisses.Fail ? "refused (dry: nothing is sent)" : "sent live, metered")}");
using var bounded = identityValidation ? new IdentityValidationClients(settings,
    Argument("--campaign-budget") ?? Path.Combine(root,"artifacts/evaluation/identity-validation/campaign.jsonl"),
    Path.Combine(output,"inference-http.jsonl"),writerMode:identityWriter,fullScenario:identityFullScenario || gold is not null || kindsGold is not null,
    pace:new ProviderPace("scenarios",ProviderPace.Limits.FromEnvironment()),replay:replay) : null;
if (bounded is not null)
{
    chat=bounded.Writer; embeddings=bounded.Embeddings;
    var pace=ProviderPace.Limits.FromEnvironment();
    Console.WriteLine($"  pace      at most {pace.PerMinute} calls a minute, {pace.InFlight} in flight, {pace.PerHour} an hour, {pace.PerDay} a UTC day, machine-wide ({ProviderPace.DefaultFolder()})");
}
Console.WriteLine($"  models    {settings.Summary}");
// HELD-RECORD-PASS (--held-pass-model): the pass's reader on its own planned model, metered, paced and recorded as the others are.
var heldPassChat = heldPass.Enabled && heldPass.Model is { } heldPassModel && bounded is not null ? bounded.HeldPass(heldPassModel) : null;
using var ledger = new CallLedger(Path.Combine(output, "calls.jsonl"), maxCalls);
using var spans = new SpanRecorder(Path.Combine(output, "spans.jsonl"));
using var log = new FileLog(Path.Combine(output, "agentmemory.log"));
var memoryChat = new RecordingChatClient(chat, "memory", ledger);
var answerChat = new RecordingChatClient(bounded?.Answer ?? chat, "answer", ledger);
var dimensions = settings.EmbeddingDimensions
    ?? (await embeddings.GenerateAsync(["ping"]))[0].Vector.Length;

// ── Neo4j: a container of the run's own, unless one is given ───────────────
Neo4jContainer? container = null;
Neo4jTarget neo4j;
if (identityValidation && Argument("--uri") is not null)
    throw new InvalidOperationException("Identity validation uses only its owned disposable fixture.");
if (Argument("--uri") is { } uri)
{
    neo4j = new Neo4jTarget(uri, Argument("--user") ?? "neo4j", Argument("--password") ?? "password", dimensions);
}
else
{
    var password = Convert.ToHexString(RandomNumberGenerator.GetBytes(12));
    var fixtureBuilder = new Neo4jBuilder("neo4j:5.26")
        .WithEnvironment("NEO4J_AUTH", $"neo4j/{password}")
        .WithEnvironment("NEO4J_server_memory_heap_initial__size", identityValidation ? "128m" : "256m")
        .WithEnvironment("NEO4J_server_memory_heap_max__size", identityValidation ? "256m" : "512m")
        .WithEnvironment("NEO4J_server_memory_pagecache_size", "64m")
        .WithLabel("com.agentmemory.repository","agent-memory-dotnet")
        .WithLabel("com.agentmemory.fixture","AgentMemory.Scenarios");
    if (identityValidation) fixtureBuilder = fixtureBuilder.WithEnvironment("JAVA_TOOL_OPTIONS","-XX:ActiveProcessorCount=2").WithCreateParameterModifier(parameters =>
    {
        parameters.HostConfig ??= new();
        parameters.HostConfig.Memory=1024L*1024*1024;
        parameters.HostConfig.MemorySwap=1024L*1024*1024;
    });
    container = fixtureBuilder.Build();
    await container.StartAsync();
    neo4j = new Neo4jTarget(container.GetConnectionString(), "neo4j", password, dimensions);
}

var failures = new List<string>();
var acceptanceFailures = new List<string>();
var memories = new List<IMemory>();
var took = new Dictionary<string, TimeSpan>();
var stores = new Dictionary<string, object>();
var eventDetailProbes = new Dictionary<string, object>();
var asked = new List<object>();
var askedOther = new List<object>();
var scoreboard = new Dictionary<string, List<string>>();
var goldScores = new Dictionary<string, IdentityGoldScore>();
var kindsScores = new Dictionary<string, IdentityKindsScore>();
var otherMemories = new List<GraphMemory>();
var otherKindsScores = new Dictionary<string, IdentityKindsScore>();
var otherStores = new Dictionary<string, object>();
var isolation = new Dictionary<string, object>();
try
{
    // ── The memories ───────────────────────────────────────────────────────
    var clock = new ScenarioClock { UtcNow = turns[0].At };
    // DETERMINISTIC-IDS: on the run's own disposable database, ordered ids and owner suffixes are the same on every rebuild.
    ScenarioIds.Run.Reproducible = Arms.OrderedIds && container is not null;
    var run = ScenarioIds.Run.RunSuffix();
    if (armNames.Contains("file")) memories.Add(new FileMemory());
    if (armNames.Contains("vector")) memories.Add(new VectorMemory(embeddings));
    foreach (var arm in graphArms)
    {
        var owner = $"{scenario.Owner}-{arm.Writes}-{run}";
        memories.Add(await GraphMemory.CreateAsync(arm, memoryChat, embeddings, clock, neo4j, owner, writers.Contains(arm.Name), log, ledger, identityChat: bounded?.Adjudicator, heldPassChat: heldPassChat));
        if (otherScenario is not null && writers.Contains(arm.Name))
            otherMemories.Add(await GraphMemory.CreateAsync(arm, memoryChat, embeddings, clock, neo4j, $"{otherScenario.Owner}-{arm.Writes}-{run}", true, log, ledger, identityChat: bounded?.Adjudicator, heldPassChat: heldPassChat));
    }

    // ── Writing: every memory hears the same statements, each at its moment ─
    Console.WriteLine();
    Console.WriteLine("WRITING");
    foreach (var memory in memories) took[memory.Name] = TimeSpan.Zero;
    for (var i = 0; i < turns.Count; i++)
    {
        clock.UtcNow = turns[i].At;
        foreach (var memory in memories)
        {
            spans.Scope = log.Scope = $"write {memory.Name} {i + 1}";
            var watch = Stopwatch.StartNew();
            try
            {
                await memory.RememberAsync(turns[i]);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                failures.Add($"write {memory.Name} turn {i + 1}: {exception.Message}");
            }

            took[memory.Name] += watch.Elapsed;

            // HELD-RECORD-PASS: a session of the script has ended after this turn (the last turn, or the next one is another
            // session): the pass decides what the session left held. Only with --identity-held-pass; failures go to the same list.
            if (memory is GraphMemory ending && (i == turns.Count - 1 || turns[i + 1].Session != turns[i].Session))
            {
                spans.Scope = log.Scope = $"held pass {memory.Name} {turns[i].Session}";
                try
                {
                    if (await ending.EndSessionAsync(turns[i].Session) is { } held)
                        Console.WriteLine($"\n  held pass {memory.Name} {turns[i].Session}: {HeldPassLine(held)}");
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    failures.Add($"held pass {memory.Name} session {turns[i].Session}: {exception.Message}");
                }
            }
        }

        Console.Write($"\r  {i + 1}/{turns.Count}  {turns[i].At:yyyy-MM-dd}  model calls so far: {ledger.Calls}   ");

        // The library catches a refused call and writes on (a writer failure falls back to the extractors), so the cap
        // is read from the ledger, not from an exception: past it, nothing more is written or asked.
        if (ledger.Exhausted || bounded?.Exhausted == true)
        {
            failures.Add(bounded?.ProviderStop is { } stop ? $"{stop} at statement {i + 1} of {turns.Count}, and stopped"
                : $"the run reached its cap of {maxCalls} model calls at statement {i + 1} of {turns.Count}, and stopped");
            break;
        }
    }

    if (otherScenario is not null && !ledger.Exhausted && bounded?.Exhausted != true)
    {
        var otherTurns = otherScenario.Turns().ToList();
        Console.WriteLine();
        for (var i = 0; i < otherTurns.Count; i++)
        {
            clock.UtcNow = otherTurns[i].At;
            foreach (var memory in otherMemories)
            {
                spans.Scope = log.Scope = $"write {memory.Name} other owner {i + 1}";
                try { await memory.RememberAsync(otherTurns[i]); }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    failures.Add($"write {memory.Name} (other owner) turn {i + 1}: {exception.Message}");
                }

                // HELD-RECORD-PASS: the other owner's session has ended as well.
                if (i == otherTurns.Count - 1 || otherTurns[i + 1].Session != otherTurns[i].Session)
                {
                    spans.Scope = log.Scope = $"held pass {memory.Name} other owner {otherTurns[i].Session}";
                    try
                    {
                        if (await memory.EndSessionAsync(otherTurns[i].Session) is { } held)
                            Console.WriteLine($"\n  held pass {memory.Name} (other owner) {otherTurns[i].Session}: {HeldPassLine(held)}");
                    }
                    catch (Exception exception) when (exception is not OperationCanceledException)
                    {
                        failures.Add($"held pass {memory.Name} (other owner) session {otherTurns[i].Session}: {exception.Message}");
                    }
                }
            }
            Console.Write($"\r  other owner {i + 1}/{otherTurns.Count}  {otherTurns[i].At:yyyy-MM-dd}  model calls so far: {ledger.Calls}   ");
            if (ledger.Exhausted || bounded?.Exhausted == true)
            {
                failures.Add(bounded?.ProviderStop is { } stop ? $"{stop} at the other owner's statement {i + 1} of {otherTurns.Count}, and stopped"
                    : $"the run reached its cap of {maxCalls} model calls at the other owner's statement {i + 1} of {otherTurns.Count}, and stopped");
                break;
            }
        }
    }

    // NPR-PENDING-END: the consolidation step, once both owners' sessions are written (owners never share a store).
    if (Arms.ConsolidateAtEnd)
        foreach (var graph in memories.OfType<GraphMemory>().Concat(otherMemories))
        {
            spans.Scope = log.Scope = $"consolidate {graph.Name} {graph.Owner}";
            try { Console.WriteLine($"\n  consolidate {graph.Name} {graph.Owner}: {await graph.ConsolidateAsync()} joins"); }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                failures.Add($"consolidate {graph.Name} {graph.Owner}: {exception.Message}");
            }
        }

    // F07 USER-ROUTE (--assist-answers): once every session and pass has run, the open identity questions answered from the key by
    // code, one at a time, before the store is read. Counts only: no key line, mention or message text is printed.
    if (Arms.AssistAnswers && kindsGold is not null)
        foreach (var (graph, key, said) in memories.OfType<GraphMemory>().Where(g => g.Writes).Select(g => (g, kindsGold, scenario))
                     .Concat(otherGold is null || otherScenario is null ? [] : otherMemories.Where(g => g.Writes).Select(g => (g, otherGold, otherScenario))))
        {
            spans.Scope = log.Scope = $"assist {graph.Name} {graph.Owner}";
            try
            {
                if (await graph.AssistAnswersAsync(key, said) is { } counts)
                    Console.WriteLine($"\n  assist {graph.Name} {graph.Owner}: questions {counts.Questions}, answered same {counts.Same}, answered else {counts.SomeoneElse}, not mapped {counts.NotMapped}, refused {counts.Refused}, left open {counts.LeftOpen}");
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                failures.Add($"assist {graph.Name} {graph.Owner}: {exception.GetType().Name}");
            }
        }

    // --contract-check: the five invariants per writing store's owner, after the assisted answers. Ids and counts only.
    if (Arms.ContractCheck)
        foreach (var graph in memories.OfType<GraphMemory>().Where(g => g.Writes).Concat(otherMemories.Where(g => g.Writes)))
        {
            spans.Scope = log.Scope = $"contract {graph.Name} {graph.Owner}";
            try
            {
                if (await graph.ContractCheckAsync() is { } report)
                    Console.WriteLine($"\n  contract {graph.Name} {graph.Owner}: " + string.Join("; ", report.Invariants.Select(i =>
                        $"{i.Id} {i.Countability} violations {(i.Violations?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "n/a")}" +
                        (i.Counts.Count == 0 ? "" : " (" + string.Join(", ", i.Counts.OrderBy(c => c.Key, StringComparer.Ordinal).Select(c => $"{c.Key} {c.Value}")) + ")"))));
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                failures.Add($"contract {graph.Name} {graph.Owner}: {exception.GetType().Name}");
            }
        }

    Console.WriteLine();
    foreach (var memory in memories)
        Console.WriteLine($"  {memory.Name,-22} {took[memory.Name].TotalSeconds,7:0.0} s   {memory.How}");

    // ── What each written store holds ──────────────────────────────────────

    foreach (var graph in memories.OfType<GraphMemory>().Where(g => g.Writes))
    {
        var snapshot = await graph.SnapshotAsync();
        var held = Checks.Store(scenario.Store ?? [], snapshot.Facts);
        if (identityValidation) acceptanceFailures.AddRange(Checks.ValidationFailures(held,[]));
        var firstPerson = snapshot.Facts.Count(f => f.Subject.Trim().ToLowerInvariant() is "user" or "i" or "me" or "the user");
        stores[graph.Arm.Writes] = new { owner = graph.Owner, held, firstPersonSubjects = firstPerson, snapshot };
        if (identityValidation)
        {
            var identitySnapshot = await graph.IdentitySnapshotAsync();
            var entitySnapshot = await graph.EntitySnapshotAsync();
            stores[graph.Arm.Writes] = new { owner=graph.Owner,held,firstPersonSubjects=firstPerson,snapshot,identity=identitySnapshot,entities=entitySnapshot };
            if (gold is not null)
            {
                // ILC-23: the store against the corpus's own labels; the old model by its entities, the new by its decisions.
                var view = graph.Arm.Identity is null ? IdentityGoldScorer.EntitiesView : IdentityGoldScorer.DecisionsView;
                var score = IdentityGoldScorer.Score(gold, turns.Select(t => t.Text).ToList(),
                    JsonSerializer.SerializeToElement(new { identity = identitySnapshot, entities = entitySnapshot }), view);
                goldScores[graph.Arm.Writes] = score;
                if (score.FalseMerges > 0) acceptanceFailures.Add($"identity-gold: {score.FalseMerges} wrong merge(s)");
                Console.WriteLine($"  gold ({view}): {score.FalseMerges} wrong merges, {score.ExtraIdentities} extra identities " +
                                  $"({score.EventExtraIdentities} event, {score.PersonOrgExtraIdentities} person/org; {score.ExtraIdentitiesIfPendingAccepted} if pending accepted), " +
                                  $"{score.CrossPartitionEventIdentities.Count} event identities across similar events, {score.LabelledMentions} labelled / {score.UnlabelledMentions} unlabelled mentions");
            }
            if (kindsGold is not null)
            {
                // IKB-2: each stored thing mapped to real things through the statements its mentions came from.
                var view = graph.Arm.Identity is null ? IdentityGoldScorer.EntitiesView : IdentityGoldScorer.DecisionsView;
                // ER-KIT: the snapshot too, so its facts' source statements score fact attribution.
                var kinds = IdentityKindsScorer.Score(kindsGold, scenario,
                    JsonSerializer.SerializeToElement(new { identity = identitySnapshot, entities = entitySnapshot, snapshot }), view);
                kindsScores[graph.Arm.Writes] = kinds;
                if (kinds.WrongMerges > 0) acceptanceFailures.Add($"identity-kinds: {kinds.WrongMerges} wrong merge(s)");
                Console.WriteLine($"  identity kinds ({view}): {kinds.Right}/{kinds.Things} real things right, {kinds.WrongMerges} wrong merges, " +
                                  $"{kinds.Splits} splits ({string.Join(", ", kinds.ByKind.Where(k => k.Value.Splits > 0).Select(k => $"{k.Key} {k.Value.Splits}"))}), " +
                                  $"{kinds.Missed} never stored, {kinds.PendingDecisions} open proposals; {kinds.LabelledMentions} labelled / {kinds.UnlabelledMentions} unlabelled mentions; " +
                                  $"covers {kinds.Coverage.Linked}/{kinds.Coverage.KeyMentions} of the key's mentions ({kinds.Coverage.OnlyFromBoundFacts} only through bound facts)");
                if (kinds.Yardstick is { } yard && kinds.NameYardstick is { } named)
                    Console.WriteLine("  " + YardLine(yard, named));
                // R9-RECORD: the unresolved-mention records, kept apart from the mentions above (the yardstick does not move).
                if (kinds.Records is { } records)
                    Console.WriteLine($"  unresolved mentions: records {records.Records}; labelled {records.Labelled}; usable {records.Usable} " +
                                      $"(rank 1 {records.UsableAtRankOne}); covered {records.Covered}; by origin " +
                                      (records.ByOrigin.Count == 0 ? "none" : string.Join(", ", records.ByOrigin.Select(o => $"{o.Key} {o.Value}"))));
                // ER-EXPLAIN: which rule made the joins, and which of them were wrong.
                if (kinds.JoinsByMatchKey.Count > 0)
                    Console.WriteLine("  joins by match key: " + string.Join("; ",
                        kinds.JoinsByMatchKey.Select(j => $"{j.Key} {j.Value.Right} right, {j.Value.Wrong} wrong")));
            }
        }
        Console.WriteLine($"  {graph.Arm.Writes} store: {snapshot.Facts.Count} live facts, {snapshot.Closed.Count} closed, {snapshot.Entities.Count} entities; " +
                          $"holds {held.Count(h => h.Held)}/{held.Count} checked facts; {firstPerson} facts with 'user' as subject");
        foreach (var miss in held.Where(h => !h.Held))
            Console.WriteLine($"      ✗ {miss.Fact}{(miss.SameWords.Count > 0 ? $"  (same words, other dates: {string.Join(" | ", miss.SameWords.Take(2))})" : "")}");
    }

    // ER-KIT isolation pair: the second owner's store against its own key, and any identity that holds labelled mentions of
    // both owners (two owners' namesakes merged across owners: Neo4j agent-memory's global MERGE failure).
    foreach (var other in otherMemories)
    {
        var otherSnapshot = await other.SnapshotAsync();
        var otherIdentity = await other.IdentitySnapshotAsync();
        var otherEntities = await other.EntitySnapshotAsync();
        var view = other.Arm.Identity is null ? IdentityGoldScorer.EntitiesView : IdentityGoldScorer.DecisionsView;
        var otherKinds = IdentityKindsScorer.Score(otherGold!, otherScenario!,
            JsonSerializer.SerializeToElement(new { identity = otherIdentity, entities = otherEntities, snapshot = otherSnapshot }), view);
        otherKindsScores[other.Arm.Writes] = otherKinds;
        otherStores[other.Arm.Writes] = new { owner = other.Owner, snapshot = otherSnapshot, identity = otherIdentity, entities = otherEntities };
        var first = kindsScores.TryGetValue(other.Arm.Writes, out var firstKinds)
            ? firstKinds.Mentions.Where(m => m.Thing is not null).Select(m => m.Identity).ToHashSet(StringComparer.Ordinal) : [];
        var shared = otherKinds.Mentions.Where(m => m.Thing is not null && first.Contains(m.Identity)).Select(m => m.Identity)
            .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        isolation[other.Arm.Writes] = new { otherOwner = other.Owner, sharedIdentities = shared.Count, identities = shared };
        if (otherKinds.WrongMerges > 0) acceptanceFailures.Add($"identity-kinds (other owner): {otherKinds.WrongMerges} wrong merge(s)");
        if (shared.Count > 0) acceptanceFailures.Add($"identity-kinds isolation: {shared.Count} identity(ies) hold both owners' things");
        Console.WriteLine($"  other owner ({view}): {otherKinds.Right}/{otherKinds.Things} real things right, {otherKinds.WrongMerges} wrong merges, " +
                          $"{otherKinds.Splits} splits, {otherKinds.Missed} never stored; {shared.Count} identities hold both owners' things");
        if (otherKinds.Yardstick is { } otherYard && otherKinds.NameYardstick is { } otherNamed)
            Console.WriteLine("  other owner " + YardLine(otherYard, otherNamed));
    }

    // ── Asking: a new conversation on the scenario's day ───────────────────
    clock.UtcNow = scenario.AskedAt;
    if (identityValidation && (identityFullScenario || scenario.Name is "identity-go-live" or "identity-remote"))
    {
        var required = scenario.Questions.SelectMany(question => question.Needs).DistinctBy(need => need.Fact)
            .Where(need => need.Fact is "Go-live location" or "Presence required" or "Remote go-live").ToArray();
        var start = new DateTimeOffset(scenario.AskedOn.Year, 12, 7, 0, 0, 0, TimeSpan.Zero);
        var end = start.AddDays(7).AddTicks(-1);
        foreach (var graph in memories.OfType<GraphMemory>().Where(graph => graph.Writes && graph.Arm.Identity is null))
        {
            // The old model has no decision-bound event read: recorded as unsupported, never as a pass.
            acceptanceFailures.Add("event-details: unsupported by the old model");
            eventDetailProbes[graph.Arm.Writes] = new { unsupported = "No evidence-based identity: no decision-bound event read" };
            Console.WriteLine("  native event-details probe: unsupported by the old model");
        }
        foreach (var graph in memories.OfType<GraphMemory>().Where(graph => graph.Writes && graph.Arm.Identity is not null))
        {
            var probe = await graph.ProbeEventDetailsAsync(start, end);
            var missing = Checks.EventDetailFailures(probe.DatedSeeds, probe.UndatedDetails, required);
            acceptanceFailures.AddRange(missing);
            eventDetailProbes[graph.Arm.Writes] = new { probe, failures = missing,
                method = "Time-window seed followed by native decision-bound event read; no vector or model retrieval" };
            Console.WriteLine($"  native event-details probe: {probe.DatedSeeds.Count} dated seeds, {probe.UndatedDetails.Count} undated details; {missing.Count} failures");
        }
    }

    Console.WriteLine();
    Console.WriteLine($"ASKING  on {scenario.AskedOn:dddd, MMMM d, yyyy}");

    foreach (var question in scenario.Questions.Take(skipAsking || variantsOnly ? 0 : scenario.Questions.Count))
    {
        if (ledger.Exhausted || bounded?.Exhausted == true)
        {
            if (!failures.Any(f => f.EndsWith(", and stopped", StringComparison.Ordinal)))
                failures.Add(bounded?.ProviderStop is { } stop ? $"{stop} before question {question.Id}, and stopped"
                    : $"the run reached its cap of {maxCalls} model calls before question {question.Id}, and stopped");
            break;
        }

        var prompts = new Dictionary<string, string>();
        var explained = new Dictionary<string, object>();
        foreach (var graph in memories.OfType<GraphMemory>())
        {
            spans.Scope = log.Scope = $"ask {question.Id} {graph.Name}";
            try
            {
                prompts[graph.Name] = await graph.RecallAsync(question.Text, null);
                explained[graph.Name] = await graph.ExplainAsync(question.Text);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                failures.Add($"ask {question.Id} {graph.Name}: {exception.Message}");
                prompts[graph.Name] = "";
            }
        }

        var paired = new Dictionary<string, object>();
        if (pairedNamesakeFilter)
            foreach (var graph in memories.OfType<GraphMemory>())
            {
                spans.Scope = log.Scope = $"ask {question.Id} {graph.Name} paired";
                try
                {
                    var off = await graph.RecallItemsAsync(question.Text, namesakeFilter: false);
                    var on = await graph.RecallItemsAsync(question.Text, namesakeFilter: true);
                    paired[graph.Name] = new
                    {
                        off = new { needs = Checks.Needs(question, off), forbidden = Checks.Forbidden(question, off), tokens = Checks.Tokens(off) },
                        on = new { needs = Checks.Needs(question, on), forbidden = Checks.Forbidden(question, on), tokens = Checks.Tokens(on) },
                    };
                    var lost = Checks.Needs(question, off).Count(n => n.Found) - Checks.Needs(question, on).Count(n => n.Found);
                    var kept = Checks.Forbidden(question, off).Count(f => f.Found) - Checks.Forbidden(question, on).Count(f => f.Found);
                    Console.WriteLine($"    paired {graph.Name}: the namesake filter drops {kept} namesake mention(s) and loses {lost} needed fact(s)");
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    failures.Add($"paired {question.Id} {graph.Name}: {exception.Message}");
                }
            }

        var pairedJudge = new Dictionary<string, object>();
        if (pairedLineJudge)
            foreach (var graph in memories.OfType<GraphMemory>().Where(graph => graph.Arm.Identity is not null))
            {
                spans.Scope = log.Scope = $"ask {question.Id} {graph.Name} paired-judge";
                try
                {
                    var off = await graph.RecallItemsAsync(question.Text, namesakeFilter: false, lineJudge: false, profile: true);
                    var on = await graph.RecallItemsAsync(question.Text, namesakeFilter: false, lineJudge: true, profile: true);
                    pairedJudge[graph.Name] = new
                    {
                        off = new { needs = Checks.Needs(question, off), forbidden = Checks.Forbidden(question, off), tokens = Checks.Tokens(off) },
                        on = new { needs = Checks.Needs(question, on), forbidden = Checks.Forbidden(question, on), tokens = Checks.Tokens(on) },
                    };
                    var lost = Checks.Needs(question, off).Count(n => n.Found) - Checks.Needs(question, on).Count(n => n.Found);
                    var kept = Checks.Forbidden(question, off).Count(f => f.Found) - Checks.Forbidden(question, on).Count(f => f.Found);
                    Console.WriteLine($"    paired-judge {graph.Name}: the line judge drops {kept} namesake mention(s) and loses {lost} needed fact(s)");
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    failures.Add($"paired-judge {question.Id} {graph.Name}: {exception.Message}");
                }
            }

        // The line memories get exactly the room the budget arm's prompt took, so nobody wins by a bigger prompt.
        var budget = budgetFrom is not null && prompts.TryGetValue(budgetFrom, out var budgetPrompt) && budgetPrompt.Length > 0
            ? Checks.Tokens(budgetPrompt)
            : 600;
        foreach (var line in memories.OfType<LineMemory>())
            prompts[line.Name] = await line.RecallAsync(question.Text, budget);

        var attempts = new List<object>();
        Console.WriteLine();
        Console.WriteLine($"  {question.Kind.ToUpperInvariant()}: \"{question.Text}\"  (line memories get {budget} tokens)");
        foreach (var memory in memories)
        {
            var prompt = prompts[memory.Name];
            var needs = Checks.Needs(question, prompt);
            var forbidden = Checks.Forbidden(question, prompt);
            if (identityValidation) acceptanceFailures.AddRange(Checks.ValidationFailures([],needs));
            if (identityValidation) acceptanceFailures.AddRange(forbidden.Where(f => f.Found).Select(f => $"prompt carries a namesake's fact for {question.Id}: {f.Mentions}"));
            string? answer = null;
            if (answers)
            {
                spans.Scope = log.Scope = $"answer {question.Id} {memory.Name}";
                try
                {
                    answer = await AnswerAsync(answerChat, scenario, prompt, question.Text, identityValidation);
                }
                // A timed-out answer call (TaskCanceledException over a TimeoutException) is recorded and the run goes on:
                // answers are not measured, and one slow reply must not end a read (v15s read D, 21 Dec 2026).
                catch (Exception exception) when (exception is not OperationCanceledException || exception.InnerException is TimeoutException)
                {
                    failures.Add($"answer {question.Id} {memory.Name}: {exception.Message}");
                }
            }

            var smallest = memory is LineMemory lines ? await lines.SmallestBudgetThatWorksAsync(question) : null;
            var verdict = needs.All(n => n.Found) && !forbidden.Any(f => f.Found) ? "✓" : "✗";
            (scoreboard.TryGetValue(memory.Name, out var row) ? row : scoreboard[memory.Name] = []).Add(verdict);
            Console.WriteLine($"    {verdict} {memory.Name,-22} {(needs.All(n => n.Found) ? "every needed fact reached the prompt" : "missing: " + string.Join("; ", needs.Where(n => !n.Found).Select(n => n.Fact)))}" +
                              (forbidden.Any(f => f.Found) ? $"; a namesake's fact reached it too: {string.Join("; ", forbidden.Where(f => f.Found).Select(f => f.Mentions))}" : ""));
            if (answer is not null) Console.WriteLine($"        → {Flatten(answer, 150)}");
            attempts.Add(new
            {
                memory = memory.Name,
                tokens = Checks.Tokens(prompt),
                needs,
                forbidden = forbidden.Count > 0 ? forbidden : null,
                smallestBudgetThatWorks = smallest,
                prompt,
                explained = explained.GetValueOrDefault(memory.Name),
                answer,
                pairedNamesakeFilter = paired.GetValueOrDefault(memory.Name),
                pairedLineJudge = pairedJudge.GetValueOrDefault(memory.Name),
            });
        }

        asked.Add(new { question = question.Id, question.Kind, question.Text, question.RightAnswer, budget, attempts });
    }

    // LINK-V9-EXAM: the second owner's questions, asked of the second owner's store, so answers are read on both owners.
    // Off unless --ask-other. The same recall as the main questions (the prompt, and the paired judge readings with
    // --paired-line-judge); no answers, no line memories; the console gets counts only.
    if (askOther && otherScenario is not null)
    {
        clock.UtcNow = otherScenario.AskedAt;
        Console.WriteLine();
        Console.WriteLine($"ASKING  the other owner: {otherScenario.Questions.Count} questions");
        foreach (var question in otherScenario.Questions.Take(skipAsking || variantsOnly ? 0 : otherScenario.Questions.Count))
        {
            if (ledger.Exhausted || bounded?.Exhausted == true)
            {
                if (!failures.Any(f => f.EndsWith(", and stopped", StringComparison.Ordinal)))
                    failures.Add(bounded?.ProviderStop is { } stop ? $"{stop} before the other owner's question {question.Id}, and stopped"
                        : $"the run reached its cap of {maxCalls} model calls before the other owner's question {question.Id}, and stopped");
                break;
            }

            var attempts = new List<object>();
            foreach (var graph in otherMemories)
            {
                spans.Scope = log.Scope = $"ask other {question.Id} {graph.Name}";
                var prompt = "";
                try { prompt = await graph.RecallAsync(question.Text, null); }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    failures.Add($"ask other {question.Id} {graph.Name}: {exception.Message}");
                }

                object? judged = null;
                if (pairedLineJudge && graph.Arm.Identity is not null)
                {
                    spans.Scope = log.Scope = $"ask other {question.Id} {graph.Name} paired-judge";
                    try
                    {
                        var off = await graph.RecallItemsAsync(question.Text, namesakeFilter: false, lineJudge: false, profile: true);
                        var on = await graph.RecallItemsAsync(question.Text, namesakeFilter: false, lineJudge: true, profile: true);
                        judged = new
                        {
                            off = new { needs = Checks.Needs(question, off), forbidden = Checks.Forbidden(question, off), tokens = Checks.Tokens(off) },
                            on = new { needs = Checks.Needs(question, on), forbidden = Checks.Forbidden(question, on), tokens = Checks.Tokens(on) },
                        };
                        var lost = Checks.Needs(question, off).Count(n => n.Found) - Checks.Needs(question, on).Count(n => n.Found);
                        var kept = Checks.Forbidden(question, off).Count(f => f.Found) - Checks.Forbidden(question, on).Count(f => f.Found);
                        Console.WriteLine($"    paired-judge (other owner) {graph.Name}: the line judge drops {kept} namesake mention(s) and loses {lost} needed fact(s)");
                    }
                    catch (Exception exception) when (exception is not OperationCanceledException)
                    {
                        failures.Add($"paired-judge other {question.Id} {graph.Name}: {exception.Message}");
                    }
                }

                var needs = Checks.Needs(question, prompt);
                var forbidden = Checks.Forbidden(question, prompt);
                attempts.Add(new
                {
                    memory = graph.Name,
                    tokens = Checks.Tokens(prompt),
                    needs,
                    forbidden = forbidden.Count > 0 ? forbidden : null,
                    prompt,
                    pairedLineJudge = judged,
                });
            }

            askedOther.Add(new { question = question.Id, question.Kind, question.Text, question.RightAnswer, attempts });
        }
        Console.WriteLine($"  other owner: {askedOther.Count} of {otherScenario.Questions.Count} questions asked");
    }

    // R9-ASK-ONLY: the finished stores asked again under each variant of the recall switches. A pass is scored as the
    // run's own are (every needed fact in the prompt, no namesake's); the console prints totals by variant only.
    if (askVariants && !skipAsking)
    {
        var plan = areasVariants ? RecallVariants.Areas(askSelect, askSelectPicks, askPastMessages, askPastPartly, askPastKept, askReferentLane, askRelationAnchor, askLaneDepth, askHarvest, askEdges, askPastJudged, askSourceQuotes, askPastKeptThree, askOneGate, askDetailsOn, askEvidenceEditor, askEditorEvery, askEditorHop, askEditorHopRank, askProfileGate, askRecommended, askLaneOff, askEntitiesAfterPicks, askReaderComplete, askSelectFill, askJudgeAll, askPickCap, askHistoryNotes) : RecallVariants.All();
        // R9-SAME-REPEATS: from here on a repeated request gets the reply its first asking got (see RecordedReplies).
        if (replay is not null && args.Contains("--replay-same-repeats")) replay.SameRepeats = true;
        // --ask-only S60,S60P: just those variants (measurement runs that re-ask a stored run under a few switches).
        if (Array.IndexOf(args, "--ask-only") is var onlyAt and >= 0 && onlyAt + 1 < args.Length)
        {
            var only = args[onlyAt + 1].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToHashSet(StringComparer.Ordinal);
            plan = [.. plan.Where(v => only.Contains(v.Name))];
        }
        Console.WriteLine();
        Console.WriteLine($"VARIANTS  {plan.Count} askings of every question: {string.Join(", ", plan.Select(v => v.Asking == 1 ? v.Name : v.Name + " again"))}");
        var sets = new List<(string Owner, IReadOnlyList<Question> Questions, IReadOnlyList<GraphMemory> Arms)>
        {
            ("main", [.. scenario.Questions.Take(askFirst)], memories.OfType<GraphMemory>().Where(g => g.Arm.Identity is not null).ToList()),
        };
        if (askOther && otherScenario is not null)
            sets.Add(("other", [.. otherScenario.Questions.Take(askFirst)], otherMemories.Where(g => g.Arm.Identity is not null).ToList()));
        var totals = new Dictionary<string, (int Passed, int Needed, int Namesake, int Changed, int Asked)>(StringComparer.Ordinal);
        foreach (var (owner, questions, arms) in sets)
        {
            clock.UtcNow = owner == "main" ? scenario.AskedAt : otherScenario!.AskedAt;
            foreach (var question in questions)
                foreach (var graph in arms)
                {
                    if (ledger.Exhausted || bounded?.Exhausted == true)
                    {
                        if (!failures.Any(f => f.StartsWith("variants stopped", StringComparison.Ordinal)))
                            failures.Add($"variants stopped at the call cap before {owner} {question.Id}");
                        break;
                    }
                    string? baseline = null;
                    foreach (var variant in plan)
                    {
                        spans.Scope = log.Scope = JudgeTrace.Scope = $"variants {owner} {question.Id} {graph.Name} {variant.Name} {variant.Asking}";
                        string prompt;
                        RecallOverride.Current.Value = RecallVariants.Options(variant);
                        try { prompt = await graph.RecallAsync(question.Text, null); }
                        catch (Exception exception) when (exception is not OperationCanceledException)
                        {
                            failures.Add($"variants {owner} {question.Id} {graph.Name} {variant.Name}: {exception.Message}");
                            continue;
                        }
                        finally { RecallOverride.Current.Value = null; }
                        if (variant.Asking == 1 && variant.On.Count == 0) baseline = prompt;
                        var needs = Checks.Needs(question, prompt);
                        var forbidden = Checks.Forbidden(question, prompt);
                        var passed = needs.All(n => n.Found) && !forbidden.Any(f => f.Found);
                        var key = $"{graph.Name} {variant.Name}{(variant.Asking == 2 ? " again" : "")}";
                        var t = totals.GetValueOrDefault(key);
                        totals[key] = (t.Passed + (passed ? 1 : 0), t.Needed + needs.Count(n => n.Found),
                            t.Namesake + forbidden.Count(f => f.Found), t.Changed + (prompt != baseline ? 1 : 0), t.Asked + 1);
                        variants.Add(new
                        {
                            owner, question = question.Id, memory = graph.Name, variant = variant.Name, asking = variant.Asking, on = variant.On,
                            same = prompt == baseline, passed, tokens = Checks.Tokens(prompt), needs,
                            forbidden = forbidden.Count > 0 ? forbidden : null, prompt,
                        });
                    }
                }
        }
        foreach (var (key, t) in totals)
            Console.WriteLine($"  {key,-48} asked {t.Asked}, passed {t.Passed}, needed facts found {t.Needed}, namesake facts shown {t.Namesake}, prompts unlike all-off {t.Changed}");
    }

    // ── The report ─────────────────────────────────────────────────────────
    Console.WriteLine();
    Console.WriteLine("RESULT  ✓ every needed fact reached the prompt, each in one item · ✗ one did not");
    Console.WriteLine($"  {"",-24}{string.Join("", scenario.Questions.Select(q => $"{q.Id,-11}"))}");
    foreach (var (name, verdicts) in scoreboard)
        Console.WriteLine($"  {name,-24}{string.Join("", verdicts.Select(v => $"{v,-11}"))}");

    await WriteReportAsync();
    Console.WriteLine();
    Console.WriteLine($"  model calls {ledger.Calls} ({string.Join(", ", ledger.ByPurpose.Select(p => $"{p.Key} {p.Value}"))}), judge calls {ledger.JudgeCalls}, library warnings {log.Warnings}");
    Console.WriteLine($"  report, prompts, explained recalls: {Path.Combine(output, "report.json")}");
    Console.WriteLine($"  every model call: calls.jsonl · every span: spans.jsonl · the library's log: agentmemory.log");
    if (identityValidation && acceptanceFailures.Count > 0)
    {
        // 12 Dec: on a measurement run (a test set, where wrong merges and namesake facts are what is measured) the
        // acceptance checks are reported as a count only: no question id or mention text reaches the console, and the run
        // fails only if it is incomplete. Without --measure, the gate stands as before, and an incomplete run says so too.
        if (measureRun)
            Console.WriteLine($"  VALIDATION (measured, not a gate): {acceptanceFailures.Count} acceptance check(s) did not hold");
        else
        {
            Console.WriteLine("  VALIDATION FAILED: "+string.Join("; ",acceptanceFailures));
            if (failures.Count > 0) Console.WriteLine($"  INCOMPLETE: {failures.Count} failure(s)");
            return 1;
        }
    }
    if (failures.Count > 0)
    {
        Console.WriteLine($"  INCOMPLETE: {failures.Count} failure(s); the first: {failures[0]}");
        return 1;
    }

    return 0;
}
catch (Exception exception) when (exception is not OperationCanceledException)
{
    // A failure outside the per-step handlers (an embedding call in a vector arm's recall, a store read) still leaves
    // what was measured: the report is written, marked incomplete, and the run exits 1.
    failures.Add($"run: {exception.GetType().Name}: {exception.Message}");
    Console.WriteLine();
    Console.WriteLine($"  FAILED: {exception.Message}");
    try { await WriteReportAsync(); } catch (Exception writing) { Console.WriteLine($"  the report could not be written: {writing.Message}"); }
    return 1;
}
finally
{
    foreach (var memory in memories)
    {
        try { await memory.DisposeAsync(); } catch (Exception disposing) { Console.WriteLine($"  {memory.Name} did not close: {disposing.Message}"); }
    }

    if (container is not null) await container.DisposeAsync();
}

async Task WriteReportAsync()
{
    var report = new
    {
        format = "agentmemory-scenario/1",
        complete = failures.Count == 0,
        failures,
        fingerprint = new
        {
            scenario = scenario.Name, scenarioSha256 = scenario.Sha256, source = scenario.Source, assertionPolicy=goldPolicy??(identityFullScenario?BarilocheValidation.Version:"original-or-four-case"), ablation,
            models = settings.Summary, judge = graphArms.Any(a => a.Judge) ? "jev (api.typesafe.ai/v1/systemone)" : null,
            neo4j = container is null ? neo4j.Uri : "neo4j:5.26 (Testcontainers)", commit = GitCommit(root), harness = "scenarios/1",
        },
        calls = new { total = ledger.Calls, byPurpose = ledger.ByPurpose, cap = maxCalls, judge = ledger.JudgeCalls },
        warnings = log.Warnings,
        arms = memories.Select(m => new { m.Name, m.How, seconds = Math.Round(took.GetValueOrDefault(m.Name).TotalSeconds, 1), writes = m is not GraphMemory g || g.Writes }),
        stores,
        otherOwnerStores = otherScenario is null ? null : otherStores,
        eventDetailProbes,
        asked,
        askedOther = askOther ? askedOther : null,
        variants = askVariants ? variants : null,
        scoreboard,
    };
    if (identityValidation) await File.WriteAllTextAsync(Path.Combine(output,"identity-validation.json"),
        JsonSerializer.Serialize(new { executionComplete=failures.Count==0,checksPassed=failures.Count==0 && acceptanceFailures.Count==0,
            effectiveIngestion=identityWriter?"store-aware-writer":"unified-extractor",eventDetailsRequested=true,writerEventIdentitiesRequested=identityWriter,acceptanceFailures,answerReview="Independent manual review required" },
            new JsonSerializerOptions { WriteIndented=true }));
    if (gold is not null)
    {
        // The scenario as scored (its hash is the gold's) and the derived answer key, for re-scoring without a model.
        await File.WriteAllBytesAsync(Path.Combine(output, "scenario.json"), JsonSerializer.SerializeToUtf8Bytes(scenario with { Sha256 = "" }, IdentityGold.Json));
        await File.WriteAllTextAsync(Path.Combine(output, "identity-gold-answer-key.json"), gold.ToJson());
        await File.WriteAllTextAsync(Path.Combine(output, "identity-gold.json"), JsonSerializer.Serialize(new
        {
            format = "identity-gold/1", gold = gold.Version, slice = goldSlice, sessions = goldSessions, comparable = goldSessions is null,
            scenario = scenario.Name, scenarioSha256 = scenario.Sha256, arms = armNames,
            rule = "Wrong merges must stay 0. Splits are reported; pending proposals counted apart; event identities across two similar events of one topic are listed for a person to read.",
            scores = goldScores,
        }, IdentityGold.Json));
    }
    if (kindsGold is not null) await File.WriteAllTextAsync(Path.Combine(output, "identity-kinds.json"), JsonSerializer.Serialize(new
    {
        format = "identity-kinds/1", key = kindsGold.Name, keyVersion = kindsGold.Version, keyFrozen = kindsGold.Frozen,
        scenario = scenario.Name, scenarioSha256 = scenario.Sha256, arms = armNames, sessions = kindsSessions, comparable = kindsSessions is null,
        rule = "Wrong merges must stay 0; splits are reported per kind and must not rise; right is a real thing held by exactly one identity that holds nothing else; no model judges.",
        scores = kindsScores,
        otherOwner = otherScenario is null ? null : new { scenario = otherScenario.Name, scenarioSha256 = otherScenario.Sha256, key = otherGold!.Name, scores = otherKindsScores, isolation },
    }, IdentityGold.Json));
    if (bounded is not null) await File.WriteAllTextAsync(Path.Combine(output,"identity-budget.json"),
        JsonSerializer.Serialize(new { plan=identityPlan,summary=bounded.Summary,replay=replay?.Summary },new JsonSerializerOptions { WriteIndented=true }));
    if (replay is not null) Console.WriteLine($"replay: {JsonSerializer.Serialize(replay.Summary)}");
    await File.WriteAllTextAsync(Path.Combine(output, "report.json"),
        JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
}

// The same model and instructions for every memory; only the MEMORY block changes (Pablo Piovano's prompt, unchanged).
static async Task<string> AnswerAsync(IChatClient chat, Scenario scenario, string memory, string question, bool bounded = false)
{
    var today = scenario.AskedOn.ToString("dddd, MMMM d, yyyy", CultureInfo.InvariantCulture);
    var instructions = $"""
        {scenario.AssistantBrief}
        Today is {today}.
        Answer only from the MEMORY below. If two commitments in it fall on the same dates in
        different places, say so first; otherwise do not mention conflicts.
        Keep the answer under 90 words.

        MEMORY
        {(string.IsNullOrWhiteSpace(memory) ? "(nothing)" : memory)}
        """;
    var response = await chat.GetResponseAsync(
        [new ChatMessage(ChatRole.System, instructions), new ChatMessage(ChatRole.User, question)],
        new ChatOptions { Temperature = 0, MaxOutputTokens = bounded ? 1024 : null });
    return response.Text.Trim();
}

string? Argument(string name)
{
    var index = Array.IndexOf(args, name);
    return index >= 0 && index + 1 < args.Length ? args[index + 1] : null;
}

static string Flatten(string text, int length)
{
    var line = string.Join(' ', text.Split(default(char[]), StringSplitOptions.RemoveEmptyEntries));
    return line.Length <= length ? line : line[..(length - 1)] + "…";
}

static string RepositoryRoot()
{
    for (var folder = new DirectoryInfo(Environment.CurrentDirectory); folder is not null; folder = folder.Parent)
        if (File.Exists(Path.Combine(folder.FullName, "AgentMemory.slnx"))) return folder.FullName;
    return Environment.CurrentDirectory;
}

static string? GitCommit(string root)
{
    try
    {
        using var git = Process.Start(new ProcessStartInfo("git", "rev-parse --short HEAD") { WorkingDirectory = root, RedirectStandardOutput = true });
        var head = git?.StandardOutput.ReadToEnd().Trim();
        git?.WaitForExit();
        using var status = Process.Start(new ProcessStartInfo("git", "status --porcelain") { WorkingDirectory = root, RedirectStandardOutput = true });
        var dirty = status?.StandardOutput.ReadToEnd().Trim().Length > 0;
        status?.WaitForExit();
        return dirty ? $"{head}+uncommitted" : head;
    }
    catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or InvalidOperationException)
    {
        return null;
    }
}

/// <summary>
/// ER-YARD-TRACE: the identity win analysis's yardstick as one line: right mentions by the scorer's rule (every label, then
/// the labels that rest on a name), linked, mentions in a wrong merge, stray turns and whole-key B-cubed.
/// </summary>
static string HeldPassLine(AgentMemory.Abstractions.Services.HeldRecordPassReport r) =>
    $"asked {r.Asked}, linked {r.Linked}, none {r.None}, cannot tell {r.CannotTell}, unsure {r.Unsure}, off list {r.OffList}, refused {r.Refused}, " +
    $"reader failed {r.ReaderFailed}, no candidate {r.NoCandidate}, already decided {r.SkippedExisting}, below min candidates {r.BelowMinCandidates}";

static string YardLine(IdentityKindsYardstick all, IdentityKindsYardstick named)
{
    static string Share(int part, int whole) => whole == 0 ? "0.0%" : (100.0 * part / whole).ToString("0.0", CultureInfo.InvariantCulture) + "%";
    return $"yardstick: {all.Right}/{all.KeyMentions} mentions right ({Share(all.Right, all.KeyMentions)}; on name-based labels " +
           $"{named.Right}, {Share(named.Right, named.KeyMentions)}), {all.Linked} linked ({Share(all.Linked, all.KeyMentions)}), " +
           $"{all.InMerge} in a wrong merge, {all.StrayTurns} stray turns, whole-key B-cubed F1 " +
           all.BCubedF1.ToString("0.000", CultureInfo.InvariantCulture);
}

/// <summary>The script's clock: three months are replayed in minutes, so "now" is wherever the script has reached.</summary>
internal sealed class ScenarioClock : TimeProvider
{
        public override DateTimeOffset GetUtcNow() => UtcNow;
    public DateTimeOffset UtcNow { get; set; }
}
