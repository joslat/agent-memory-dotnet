using AgentMemory.Abstractions.Options;

namespace AgentMemory.Extraction.Llm;

/// <summary>
/// Configuration options for LLM-backed extractors.
/// </summary>
public sealed class LlmExtractionOptions
{
    /// <summary>
    /// Sampling temperature for the LLM call (0.0 = deterministic).
    /// </summary>
    public float Temperature { get; set; } = 0.0f;

    /// <summary>
    /// Number of retry attempts on transient failures.
    /// </summary>
    public int MaxRetries { get; set; } = 2;

    /// <summary>
    /// Log the first 2,000 characters of a reply that could not be used (Warning level). Off by default:
    /// the reply is model output about the user's conversation, so it is content, not telemetry.
    /// </summary>
    public bool LogRawResponseOnFailure { get; set; }

    /// <summary>
    /// Whether extraction requests should ask the chat provider for a JSON response.
    /// Disable only for providers that do not support the portable response-format hint.
    /// </summary>
    public bool UseJsonResponseFormat { get; set; } = true;

    /// <summary>
    /// What extraction does with what the <b>assistant</b> said.
    /// </summary>
    /// <remarks>
    /// Defaults to <see cref="AssistantContentMode.Ignore"/>, which is the behaviour every existing
    /// measurement was taken under and reproduces today's prompts byte-for-byte. The other modes
    /// store different things and therefore retrieve differently; which is better is an empirical
    /// question this setting exists to let us ask.
    /// </remarks>
    public AssistantContentMode AssistantContent { get; set; } = AssistantContentMode.Ignore;

    /// <summary>
    /// Uses one typed model response for entities, facts, preferences, and relationships.
    /// Disabled by default until the unified path passes live extraction-quality acceptance;
    /// the existing four-category extraction path remains the compatibility control.
    /// </summary>
    /// <summary>
    /// Whether extraction records how long a fact is expected to hold (prospective memory).
    /// </summary>
    /// <remarks>
    /// Defaults to <see cref="TemporalValidityMode.Ignore"/>, which appends nothing to any prompt and
    /// so reproduces the prompts every existing measurement was taken with, byte for byte.
    /// </remarks>
    /// <summary>
    /// Optional sampling seed sent with every extraction call, for reproducible output.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Why this exists.</b> Extraction asks for <c>Temperature = 0</c>, but some deployments reject
    /// an explicit zero outright and the request is dropped, leaving the provider default of 1.0.
    /// Measured consequence: three cold builds of one configuration stored 6,078 / 6,199 / 6,272
    /// canonical triples with only <b>7.5% common to all three</b>, and scored 25 accuracy points
    /// apart. "Same configuration" did not mean "same memory".
    /// </para>
    /// <para>
    /// A seed is the other lever the API offers. <b>It is best-effort</b> — the provider only promises
    /// reproducibility when its <c>system_fingerprint</c> is unchanged too — so whether it helps must
    /// be MEASURED on the deployment in use rather than assumed. Null by default, which sends nothing
    /// and reproduces today's behaviour exactly.
    /// </para>
    /// </remarks>
    public int? Seed { get; set; }

    public TemporalValidityMode TemporalValidity { get; set; } = TemporalValidityMode.Ignore;

    /// <summary>
    /// Records identities the conversation <b>states</b> — "the new flat is the place on Ferrow Row"
    /// — as aliases on the entity, so two surface names for one referent become one entity (E-1).
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>This is capture, not inference.</b> <c>ExtractionOptions.LinkFactsToEntities</c>'s remarks say alias
    /// resolution is a separate thing this codebase had not built; measuring the corpus showed that
    /// the hard version of it is not what the questions need. Every alias case in the conjunction
    /// vertical declares itself in a gold session, in as many words: <i>"Head office is the
    /// Calderwick office."</i> Nothing has to be guessed from name similarity — which could never
    /// work anyway, since those two strings are no more alike than any other pair.
    /// </para>
    /// <para>
    /// <b>The field was plumbed end to end and never fed.</b> <c>ExtractedEntity.Aliases</c> flows
    /// into <c>Entity.Aliases</c>, resolution merges them, and <c>GetByNameAsync</c> matches them —
    /// but the multi-session prompt's only example is <c>"aliases":[]</c>, immediately under "use
    /// empty arrays when a category has no supported memory", and nothing anywhere tells the model
    /// what an alias is. The per-kind extractor says "Include aliases when mentioned"; the batch
    /// extractor the benchmark actually runs says nothing. One instruction, two rungs, and the
    /// measured one was the silent rung.
    /// </para>
    /// <para>
    /// Off by default: it changes what ingestion records, and every measurement on record was taken
    /// without it. Evidence-based identity turns it on wherever it runs (it was measured with it on).
    /// </para>
    /// </remarks>
    public bool CaptureIdentityAliases { get; set; }

    /// <summary>
    /// I-5 (default true since 2026-09-27): ask every extractor for the user's own name as a
    /// <c>user | is named | &lt;name&gt;</c> fact when the user states it. It is what
    /// <c>ExtractionOptions.ResolveUserToName</c> reads, one layer down; off, every prompt is byte-for-byte
    /// what it was before the option existed.
    /// </summary>
    public bool CaptureUserName { get; set; } = true;

    /// <summary>
    /// A question states nothing (default true since 2026-09-27): no fact, entity or relationship is made
    /// from what the user asks, only from what a question states outright ("my trip to Seville next week").
    /// Measured live: "What do you remember about my brother?" produced an entity "user's brother" and the
    /// fact "Marta has a brother brother". Off, every prompt is byte-for-byte what it was.
    /// </summary>
    public bool IgnoreQuestions { get; set; } = true;

    /// <summary>
    /// 36.3. A preference is the user's own stated taste: someone else's taste is recorded as a fact about
    /// them, and a request is not a preference. Measured live: a taught book produced "user preferences"
    /// that were its characters' ("Alice does not like raw eggs", "The Mouse hates cats"), and "Recommend
    /// some music…" was stored as the user's preference. A preference always renders as the user's, so
    /// both read to the agent as things the person said about themselves. Off, every prompt is
    /// byte-for-byte what it was.
    /// </summary>
    public bool OwnPreferencesOnly { get; set; }

    /// <summary>
    /// 36.4. Ask every extractor to mark what a correction replaces ("actually Arcade Fire, not Radiohead" adds
    /// <c>"replaces": "Radiohead"</c>), so the write can close the old fact or preference even when nothing else
    /// ties the two together (a preference has no single-valued relation; "the full marathon instead of the half"
    /// is a new plan, not a new value of one). Read by <c>ExtractionOptions.SupersedeReplacedFacts</c>. Found in
    /// simulated conversations: both bands, both marathons and both ages stayed live. Off, every prompt is
    /// byte-for-byte what it was.
    /// </summary>
    public bool MarkCorrections { get; set; }

    /// <summary>
    /// J-14. Keep who an event was shared with as facts of their own (default false). "Yesterday I went hiking in Sintra
    /// with my friend Pedro and we got lost" was sometimes kept whole ("went hiking in Sintra with Pedro"), sometimes
    /// split into "went hiking in | Sintra" and "got lost … | Sintra" with Pedro gone, so "who was with me?" had no
    /// answer. With this on, the extractor also writes, for each companion, "user | went hiking with | Pedro" (the
    /// activity with "with", the event's day kept), however it splits the event itself. Off, every prompt is
    /// byte-for-byte what it was.
    /// </summary>
    public bool CaptureEventCompanions { get; set; }

    /// <summary>
    /// How precisely a stored fact or preference is bound to the turn that stated it.
    /// </summary>
    /// <remarks>
    /// Defaults to <see cref="ExtractionProvenanceMode.Batch"/>, which appends nothing to any prompt
    /// and leaves the transcript unnumbered, so every prompt is byte-for-byte what existing
    /// measurements were taken with. <see cref="ExtractionProvenanceMode.PerItem"/> changes the
    /// rendered conversation as well as the instruction, so it is a stated per-run decision rather
    /// than something a package upgrade can turn on.
    /// </remarks>
    public ExtractionProvenanceMode Provenance { get; set; } = ExtractionProvenanceMode.Batch;

    public bool UseUnifiedExtraction { get; set; }

    /// <summary>
    /// Writes each turn with the store-aware writer instead of the extractors: one call that sees the owner's
    /// most relevant stored memories and proposes only what is new, what replaces or corrects a stored memory (naming it),
    /// or nothing. Its closings apply only when the update judge is registered and confirms them. Off by
    /// default: measured in the research harness on two fresh 12-session worlds (storage accuracy 90.8% against the library
    /// extractors' 42.3% on the same setup; on the second, with the judge's named question, 87.8% against 39.1%), and
    /// through the library on the first world's first three sessions (92.9%, the harness's three runs 91.6-97.2%) and the
    /// whole second world (88.0%, one run); not yet on the library's other benchmarks. A window with exactly one user message
    /// goes to the writer; any other window to the extractors as configured (unified or per kind). The writer reads the
    /// user's message only (assistant content is not written), and the multi-session batch path does not use it.
    /// </summary>
    public bool UseMemoryWriter { get; set; }

    /// <summary>
    /// The identity-aware writer: explicit EVENT observations and atomic event-subject facts; a checked stored-entity
    /// reference ("ref": the label of a stored entity it was shown) on entity operations; and an operation contract (a
    /// JSON-schema reply, deterministic checks of actions, quotes, references and event observations, at most one
    /// targeted correction call when a check fails, and a reported <see cref="AgentMemory.Abstractions.Domain.UnifiedExtractionResult.Outcomes"/>
    /// entry for whatever still fails). <c>null</c> (the default) follows identity: on where evidence-based identity runs
    /// (<c>IdentityResolutionOptions.Enabled</c>), off where the previous resolver runs. Off is byte-identical: the prompt,
    /// the request (no response format) and the single call are unchanged and a reference in a reply is ignored. Requires
    /// UseMemoryWriter to run. It confirms nothing by itself: evidence-based identity re-checks each reference and its type
    /// policy decides. On, a turn costs one extra writer call only when a check fails.
    /// </summary>
    public bool? MemoryWriterEventIdentities { get; set; }

    /// <summary>
    /// ER-FULL-NAME (default false; opt-in): a stored person the writer was shown whose exact name has two or more name words
    /// and is said whole in the last message, where no other shown entity has that name and the reply does not mention them,
    /// is an implied reference to that person (<c>ExtractedEntityReference.FullName</c>), which evidence-based identity
    /// keeps only when its checks confirm it. The writer is told a stored person needs no new entity, so such a turn left no
    /// mention. No model call. Needs MemoryWriterEventIdentities. Replayed as built on every stored benchmark run before
    /// code: 530 right and 0 wrong over 222 owner-runs; 8.3 right links a run on the sealed v6's main conversation.
    /// </summary>
    public bool MemoryWriterFullNameMentions { get; set; }

    /// <summary>
    /// WRITER-VIEW (default false; opt-in): a one-word name in the last message that no stored person has exactly, but that
    /// two or more live stored people have as their first name ("Keith" for Keith Teahan and Keith Tierney), shows the writer
    /// every one of them (at most four), so the contract's rule that a first name STORED also gives someone else could be
    /// either applies; without it the writer saw whichever one similarity brought and wrote that one's full name (v21s storage
    /// cases, 31 Dec 2026). A first name only one stored person has shows nobody by this step: it may be someone new. One
    /// entity read per such name; no model call.
    /// </summary>
    public bool MemoryWriterNamesakeView { get; set; }

    /// <summary>
    /// LINK-SLICE (event-identity mode; default false): the links today's guards refuse become gated candidates
    /// (<c>ExtractedEntityReference.Gated</c>) that evidence-based identity confirms only on a reader's "same": a fact end
    /// naming exactly one shown stored person, organisation or place that is refused for a one-word name not said in the
    /// shown turns, a name word another shown entity holds, a naming act, an introduction as someone new, a relation the
    /// message describes it by, or a quote that lacks the name while the message holds it; a place at a fact end; and a
    /// shown stored person, organisation or place whose exact name the message says while the reply is silent about it.
    /// Measured before code on 166 stored runs and four unseen conversations (strategy 10-decision-model/04-checkpoint-1.md
    /// sections 13 to 16): the reader's "same", shown what the store bound to the entity, was right 95 to 99% of the time.
    /// </summary>
    public bool MemoryWriterGatedCandidates { get; set; }

    /// <summary>
    /// R9-RECORD option 1 (event-identity mode, with evidence-based identity on and an owned write; default false): records the
    /// mentions no kept identity path confirms, as <c>:UnresolvedMention</c> nodes beside the turn's facts. Two inputs: each
    /// implied reference identity refuses (with the entity it pointed at and the refusing check's code), and a free scan of the
    /// last message (its capitalised runs and the shown stored names it says whole, the owner's name left out). A mention is
    /// recorded only when it fits live stored entities of the owner (their ids kept, best first, at most five) and no decision
    /// of the turn covers it; at most eight a turn. No model call: requests, decisions, entities, bindings and aliases are
    /// exactly as with the option off, and only the records and their links from the turn's facts are added. Off, nothing is
    /// read or written and <c>UnifiedExtractionResult.ListedMentions</c> stays null. Design: strategy
    /// designs/entity/12-round9/04-record-design.md.
    /// </summary>
    public bool MemoryWriterUnresolvedMentions { get; set; }


    /// <summary>
    /// The writer's closings confirmed by this chat model when no outside update judge answers (none registered or enabled,
    /// or the registered one fails): the gate's question, answered yes or no per closing (default false; on in the
    /// Recommended preset). Measured on world 6 (strategy PLAN 41.26 (c)): as good as JEV (stale values 0.33 a store against
    /// 0.33, precision 97.7% against 97.9%) for about 0.2 chat calls a turn more; with no judge, 16 replaced values a store
    /// stay live. Asked only for the closings the writer names, as measured; the extractors' path keeps its own judge.
    /// </summary>
    public bool ChatModelUpdateJudge { get; set; }

    /// <summary>
    /// Gives the writer's facts the dates their own words state ("on Friday, December 11", "from December 9 to 13",
    /// "starting December 4") as date fields too, keeping the words as written. Default off, and off is byte-identical:
    /// nothing is read and every fact is stored as the writer produced it. On in the Recommended preset.
    /// </summary>
    /// <remarks>
    /// The writer keeps a date in the text, as it was said, which a prompt reads and a similarity search finds; nothing
    /// that selects by date can see it (<c>RecallOptions.Upcoming</c>, <c>TimeWindows</c>, <c>OverlapExpansion</c>). In the
    /// Bruna scenario the writer dated 1 of 46 facts. The reading is deterministic: an explicit month and day or an ISO
    /// date, or a range of them, resolved against when the turn was said; never a relative date; a fact that names two
    /// dates without a range keeps none; a field the writer set is never overwritten. No model call.
    /// </remarks>
    public bool DatesFromText { get; set; }

    /// <summary>How many stored memories the writer is shown by meaning (the people the turn names and what mentions them
    /// come first, up to six more). 14, as measured.</summary>

    public int MemoryWriterCandidates { get; set; } = 14;

    /// <summary>
    /// Requires the store-aware writer's quotes (WRITER-QUOTES-REQUIRED, from the review of main's writer-3): an add, replace
    /// or correct without a quote of the last message is dropped as unsupported (under the identity contract it is sent back
    /// once, and a located quote fixes it), and a confirm's quote, when it gives one, must be in the message. Default off,
    /// and off is byte-identical: an operation without a quote is kept, and a confirm's quote is not read.
    /// </summary>
    public bool MemoryWriterRequireQuotes { get; set; }

    /// <summary>The most operations the writer may propose for one turn. 6, as measured.</summary>

    public int MemoryWriterMaxOperations { get; set; } = 6;

    /// <summary>The writer's room to answer, doubled when a reply holds no JSON and kept for a third try. 4,000, as measured.</summary>

    public int MemoryWriterMaxOutputTokens { get; set; } = 4000;

    /// <summary>
    /// Enables token-bounded multi-session unified extraction through
    /// <c>IMemoryExtractionPipeline.ExtractBatchAsync</c>. Disabled by default; single-session
    /// extraction behavior is unchanged.
    /// </summary>
    public bool UseMultiSessionBatchExtraction { get; set; }

    /// <summary>
    /// Maximum number of planned multi-session batches that one extraction operation may send
    /// concurrently. The default of one preserves the historical sequential provider-call order.
    /// </summary>
    public int MaxConcurrentBatchesPerExtraction { get; set; } = 1;

    /// <summary>
    /// Optional process-local cap shared by all multi-session extraction operations registered in
    /// the same service provider. Zero disables the shared cap.
    /// </summary>
    public int MaxConcurrentExtractionBatches { get; set; }

    /// <summary>
    /// Model identifier to use. <c>null</c> (the default) means use the <c>IChatClient</c> default.
    /// </summary>
    public string? ModelId { get; set; }

    /// <summary>
    /// POLE+O entity types recognised by the entity extractor.
    /// </summary>
    public IReadOnlyList<string> EntityTypes { get; set; } =
        new[] { "PERSON", "ORGANIZATION", "LOCATION", "EVENT", "OBJECT" };

    /// <summary>
    /// Optional override for the entity extractor system prompt.
    /// When null the extractor's built-in default prompt is used.
    /// </summary>
    public string? EntityExtractionPrompt { get; set; }

    /// <summary>
    /// Optional override for the fact extractor system prompt.
    /// When null the extractor's built-in default prompt is used.
    /// </summary>
    public string? FactExtractionPrompt { get; set; }

    /// <summary>
    /// Optional override for the relationship extractor system prompt.
    /// When null the extractor's built-in default prompt is used.
    /// </summary>
    public string? RelationshipExtractionPrompt { get; set; }

    /// <summary>
    /// Optional override for the preference extractor system prompt.
    /// When null the extractor's built-in default prompt is used.
    /// </summary>
    public string? PreferenceExtractionPrompt { get; set; }

    /// <summary>
    /// Offers the established relation vocabulary to the extractor so it reuses relation names
    /// instead of inventing a phrasing per sentence. Default off.
    /// </summary>
    /// <remarks>
    /// QUALITY-RISK: it changes what the model emits, and it lengthens the prompt, which moves the
    /// frozen batch plan's estimated input totals. Opt-in so the effect can be measured against an
    /// unchanged control before it becomes the default.
    /// </remarks>
    public bool UsePredicateVocabulary { get; set; }

    /// <summary>
    /// The extraction half of the Conversational preset (see <c>MemoryOptions.CreateConversational()</c>): dates and
    /// periods from the conversation's own time, corrections marked, only the speaker's own preferences, and who an
    /// event was shared with, through the unified extractor. Returns this instance, so it composes in a configure lambda.
    /// </summary>
    /// <remarks>
    /// These change what the model is asked, so they ship in the preset rather than as defaults; the preset was checked
    /// against the defaults on scripted conversations with answer and graph checks (PLAN 40.9).
    /// </remarks>
    public LlmExtractionOptions ApplyConversational()
    {
        TemporalValidity = TemporalValidityMode.Extract;
        MarkCorrections = true;
        OwnPreferencesOnly = true;
        CaptureEventCompanions = true;
        UseUnifiedExtraction = true;
        return this;
    }

    /// <summary>
    /// The extraction half of the Recommended preset (<c>MemoryOptions.CreateRecommended()</c>): the Conversational
    /// half (<see cref="ApplyConversational"/>, for the windows the writer does not take) and the store-aware writer
    /// (<see cref="UseMemoryWriter"/>) for each turn of one user message. Returns this instance.
    /// </summary>
    /// <remarks>
    /// The writer's closings are confirmed by the update judge when one is registered (<c>MemoryGateOptions.ApplyRecommended()</c>),
    /// and by this chat model when none answers (<see cref="ChatModelUpdateJudge"/>, on here). Apply explicit host overrides after this method.
    /// </remarks>
    public LlmExtractionOptions ApplyRecommended()
    {
        ApplyConversational();
        UseMemoryWriter = true;
        ChatModelUpdateJudge = true;
        DatesFromText = true;
        return this;
    }

    /// <summary>
    /// The writer half of the measured identity Coverage profile (the scenario tool's <c>--identity-profile coverage</c>):
    /// <see cref="CaptureIdentityAliases"/>, <see cref="MemoryWriterEventIdentities"/>, <see cref="MemoryWriterFullNameMentions"/>
    /// and <see cref="MemoryWriterGatedCandidates"/> on. Opt-in; use it with <see cref="ApplyRecommended"/> (the store-aware
    /// writer) and <c>IdentityResolutionOptions.ApplyCoverageProfile()</c>. The Strict profile is this with
    /// <see cref="MemoryWriterGatedCandidates"/> set back to false afterwards. Idempotent. Returns this instance.
    /// </summary>
    public LlmExtractionOptions ApplyIdentityCoverage()
    {
        CaptureIdentityAliases = true;
        MemoryWriterEventIdentities = true;
        MemoryWriterFullNameMentions = true;
        MemoryWriterGatedCandidates = true;
        return this;
    }

    /// <summary>
    /// The writer half of the evidence-selection preset (<c>MemoryOptions.CreateEvidenceSelection()</c>; the sealed who's-who
    /// reads measured it): <see cref="ApplyRecommended"/> and <see cref="ApplyIdentityCoverage"/>, with mentions no kept
    /// identity path confirms kept as unresolved-mention records (<see cref="MemoryWriterUnresolvedMentions"/>, no model
    /// call). Opt-in; Recommended does not change. Idempotent. Returns this instance.
    /// The measured reads ran the writer with <see cref="MaxRetries"/> 0 (the scenario tool's arms); this method leaves it
    /// as set (2 by default), so a writer call that fails transiently is retried where the measured runs dropped it.
    /// </summary>
    public LlmExtractionOptions ApplyEvidenceSelection()
    {
        ApplyRecommended();
        ApplyIdentityCoverage();
        MemoryWriterUnresolvedMentions = true;
        return this;
    }

    /// <summary>
    /// The extraction half of <paramref name="preset"/>: <see cref="ApplyRecommended"/>, <see cref="ApplyConversational"/>,
    /// or nothing for the low-level defaults. Returns this instance.
    /// </summary>
    public LlmExtractionOptions ApplyPreset(MemoryPreset preset) => preset switch
    {
        MemoryPreset.Recommended => ApplyRecommended(),
        MemoryPreset.Conversational => ApplyConversational(),
        _ => this,
    };
}
