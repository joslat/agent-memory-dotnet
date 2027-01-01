using System.Reflection;
using System.Xml.Linq;
using FluentAssertions;
using AgentMemory.Abstractions.Services;

namespace AgentMemory.Tests.Unit.Infrastructure;

/// <summary>
/// CI guard (task 4.8) against documentation drift and dependency-rule violations in
/// <c>AgentMemory.Abstractions</c>. If these fail after an intentional change, update BOTH the
/// constant here AND the catalogs in <c>docs/evidence-based-identity-implementation.md and architecture.md §3.1</c> and the counts in
/// <c>docs/architecture.md §3.1</c> so code and docs stay in lockstep.
/// </summary>
public sealed class AbstractionsContractGuardTests
{
    private static readonly Assembly Abstractions = typeof(IMemoryService).Assembly;

    // Identity additions: IIdentityCandidateProvider, IIdentityAdjudicator; six identity domain records; IdentityDecisionKind.
    // Counts mirrored in docs/architecture.md §3.1 and docs/evidence-based-identity-implementation.md and architecture.md §3.1.
    private const int DocumentedServiceInterfaces = 70; // +IIdentityQuestions (F07 USER-ROUTE — the owner's open identity questions and the owner's answers as rank-5 reviews; registered only by AddIdentityQuestions()). +IIdentityTraceSink (TRACE-2a — the opt-in sink for write-time identity decisions; ids and codes only; nothing runs without one). +INewPersonReviewPass (NEW-PERSON-REVIEW — the session-end reader that joins a person stored as new to the earlier one it recognises; registered only when NewPersonReview.Enabled). +IIdentitySessionEnd (the one session-end call: held-record pass then copy join, each only when on; always registered). +ICopyJoinPass (MERGE-CEILING — the session-end join of one-word copies to their single full name; registered only when CopyJoinPass.Enabled). +IHeldRecordPass (design 41 — the session-end pass that links held records; registered only when HeldRecordPass.Enabled). +IPassageRelevanceScorer (AREAS-P3-RERANK — a cross-encoder recall asks to choose its facts from a deeper pool; RecallOptions.FactRerankPool, used only when registered). +IMemoryDoctor (TOOL-doctor — one read-only check a host runs: the round trip, what each leg runs at, traps in its own options, store health). +IIdentitySourceProvider (ILC-09 — a candidate's own source text for a contextual identity decision, read in the decision's owner scope; never called when identity, the adjudicator or the call budget is off). +IMemoryClosingApprover (EXT-write, Extensibility 0.12 W3 — the write path's one approval of closings, Core's closing policy behind it, so a module's replacements are decided as the core writer's are). +IPreferenceSourceCheck (AMDREAM001 — dreaming: whether the message a preference was stored from says it; the LLM package asks the host's chat model, consolidation closes only what it calls a guess). +IMemoryUpdateJudgeFallback (AMWRITE001, 41.26 c — the update judge's second tier: the host's chat model for the writer's closings when no outside judge answers). +IMemoryTiers, +IMemoryTierSource (AMREC001, 41.26 d — each leg of memory says the tier it runs at, logged once on the first write). +IMemoryWriter (AMWRITE001 — the store-aware writer: one call that sees the owner's stored memories and decides add, replace, correct or nothing; asked instead of the extractors only when enabled). +IMemoryGate, +IMemoryUpdateJudge (41.06 — the judge at the fan-in decides per memory what a recall puts in the prompt; the judge on the write path decides what a new memory replaces; both used only when registered). +IMemoryRecallExplainer (40.49 G5 — why a memory was not recalled, by the gate that kept it out). +IMemoryOwnerDataService (40.47 G3 — erase, export and import an owner's data). +IMemoryIntegrityService (40.50 G6 — the store checked against the rules every write keeps; read-only). +IMemoryRouter (40.56 — which memory kinds a recall reads, per question; deterministic, restrict-only, dark by default). +IMemoryAccessTracker (30.12 — Track returns VOID by contract, not oversight: a Task-returning version invites an await, which reinstates exactly the latency the queue exists to remove) // +IEntitySummarySynthesizer, +IEntitySummaryService (PLAN 12.7 / S1)
    private const int DocumentedRepositoryInterfaces = 17; // Includes IOwnedMessageReader for strict chat recall. +IOwnerPastMessageSearch (EPISODES-STATUS: the owner's other conversations for RecallOptions.PastConversationMessages).
    private const int DocumentedDomainRecords = 124; // +RecallIdentityHint (KEYED-RECALL — whom a recall is about, by the host's verified keys); +IdentityTraceRecord, +IdentityTraceCandidate (TRACE-2a). +OwnerMessageText (design 41 — one stored message with its session and time, read for the held-record pass). +IdentityNameFiling (AREAS-P1-FILE — a fact filed under its turn's decision by the name it says, apart from the bindings; IdentityResolutionOptions.FileFactsByNameWord). +ListedMention, +UnresolvedMention (R9-RECORD: the names a writer listed in a turn, and the records identity keeps of the mentions it did not place; opt-in, LlmExtractionOptions.MemoryWriterUnresolvedMentions). +PersonHolder (R9-QUESTION-RESOLVE: one holder of a contested name a question says, with what it is known as and whom an open decision pairs it with). +PersonNamesPage, +NamedPersonDetails (PEOPLE-READ-FEWER: recall for people in two reads; the people with their names, or the bound reached, then the first three confirmed candidates and their facts). +IdentityResolution, +IdentityResolutionStep, +IdentitySeparation (ER-EXPLAIN: how an identity came together and why two are apart, read from stored decisions; nothing is decided by them). +RecalledItemEntity (RECALL-NAMESAKE-LEAK: an entity a recalled fact or message is about, with what it is known as, read only for RecallOptions.NamesakeFilter). +MemoryOperationReceipt (R2: the evidence an applied-once write committed, ids only). +PersonIdentity (recall for people: an identity and the names it is known by; an open proposal is listed unconfirmed so its name makes a namesake ambiguous). +OwnerIdentityState, +OwnerGraphNode, +OwnerGraphEdge, +OwnerGraphValue (export format 2: the owner's identity records and links, each value with its type, so import can rewrite references without knowing every record's schema). +ExtractedEntityReference (ILC-08 — a store-aware writer's untrusted claim that a mention names a stored entity it was shown; read only by evidence-based identity). +TimeWindow (look-ahead recall: the period a question named, the witness for the window section, as ResolvedTemporalAsOf is for as-of recall). +MemoryWhyNot (40.49 G5). +OwnerErasure, +OwnerMemoryExport, +MemoryLink, +OwnerImportResult (40.47 G3). +MemoryIntegrityReport, +MemoryIntegrityRule (40.50 G6). +MemoryRoute (40.56 — what the router chose for one question, recorded on the route plan). +MemoryRoutePlan (40.20 — the four routing decisions one recall made, side by side; it reports, it decides nothing); +RecalledRelationship (36.7 — a relationship with both entity names, so recall renders it without a read per endpoint); // +ForgottenTopicSummary (30.8 — a summary, never the forgotten facts: rendering the content would undo the forgetting, putting the decayed values back in the prompt to be answered from); +ProspectiveDueResult (30.7 — two lists rather than one, because "just became true" and "about to stop being true" are different claims and a reader who has to infer which from the dates ignores the block); +MemoryDelta, +SupersededFactPair, +SupersededPreferencePair, +MemoryDeltaRequest, +FactDeltaRows, +PreferenceDeltaRows (30.5 delta recall — the two *DeltaRows records are the repository-boundary shape, kept distinct from MemoryDelta so a repository cannot silently return a partially-assembled delta); +EntitySummary (PLAN 12.7 / S1; EntitySummarySource is a record STRUCT and the guard counts reference records only); +MemoryBlock, +MemoryBlockLine (PLAN 12.9 / S4); +BulkIngestionOptions, +BulkIngestionOutcome, +BulkIngestionResult (PLAN 2.9 / rank 27); +ProjectedContext, +ProjectedItemAnnotation, +ProjectedBlock (30.2 projection layer — MemoryProjectionOptions lives in .Options and is not counted here); +RecallSubQuery, +SubQueryYield, +RecallFanOutReport (30.10 adaptive router — the request half and the witness half; the gate, deriver, planner and merge are all internal, so this is the minimum public surface that can express a per-memory-type fan-out and report what it bought); +SupersededFact (30.2 step 6: what a fact USED to say, deliberately not a whole Fact — a predecessor is read only to render "since D; previously Y", and returning full facts would carry embeddings across a boundary with no use for them)
    private const int DocumentedEnums = 48; // +IdentityAnswerKind (F07 USER-ROUTE — the owner's answer: same person or someone else). +IdentityTraceStage (TRACE-2a — Store, Identify, Link, File, Ask, Connect, Select, Judge). +MemoryDoctorSeverity (TOOL-doctor — info, warning or error for each finding). +MemoryPreset (which tested configuration a host runs; Recommended by default, Conversational when no retrieval judge is configured). +ExtractionPath (actual attempt, independent of ingestion success). +ExtractionInputMode (explicit caller intent, legacy selection by default). +MemoryWriteEffect (40.48 G4 — what a successful write did: created, already stored, merged within the extraction). +FactClosureReason (40.65 — why a fact was closed decides the clock: a change ends valid time and stays believed, a correction withdraws belief); +DatePrecision (36.1 — how precisely a stored date was stated, so "March 2024" is never rendered as 1 March); +DerivedFactMode (W2 — the READ side of derived memory: Include is the pre-existing behaviour and the measured-harmful one at −16 points, Exclude removes the dilution, Only gives derived facts their own budget so a count reaches the prompt without costing a source fact its slot); +TraceKind (7.1), +ExtractionProvenanceMode (9.3), +TemporalQueryClocks (13.2), +ProjectedBlockKind (30.2), +MemoryTypeAffinity (30.10 — deliberately NOT [Flags]: a sub-query targets exactly one memory type, and a bitwise union would re-express the blended monolithic query this mechanism exists to split); +DerivationOperators (30.6 — a [Flags] enum rather than a bool per operator, so a host selects arithmetic as a set and the reachability guard can assert every flag has exactly one evaluator)

    private static IEnumerable<Type> PublicTypes() =>
        Abstractions.GetTypes().Where(t => t.IsPublic);

    [Fact]
    public void ServiceInterfaceCount_MatchesDocumentedCatalog()
    {
        var count = PublicTypes().Count(t =>
            t.IsInterface && t.Namespace == "AgentMemory.Abstractions.Services");

        count.Should().Be(DocumentedServiceInterfaces,
            "docs/architecture.md §3.1 claim {0} service interfaces", DocumentedServiceInterfaces);
    }

    [Fact]
    public void RepositoryInterfaceCount_MatchesDocumentedCatalog()
    {
        var count = PublicTypes().Count(t =>
            t.IsInterface && t.Namespace == "AgentMemory.Abstractions.Repositories");

        count.Should().Be(DocumentedRepositoryInterfaces,
            "docs/architecture.md §3.1 claims {0} repository interfaces", DocumentedRepositoryInterfaces);
    }

    [Fact]
    public void EnumCount_MatchesDocumentedCount()
    {
        var count = PublicTypes().Count(t =>
            t.IsEnum && (t.Namespace?.StartsWith("AgentMemory.Abstractions", StringComparison.Ordinal) ?? false));

        count.Should().Be(DocumentedEnums,
            "docs/architecture.md §3.1 claims {0} enums", DocumentedEnums);
    }

    [Fact]
    public void DomainRecordCount_MatchesDocumentedCount()
    {
        var count = PublicTypes().Count(t =>
            (t.Namespace?.StartsWith("AgentMemory.Abstractions.Domain", StringComparison.Ordinal) ?? false)
            && IsRecord(t));

        count.Should().Be(DocumentedDomainRecords,
            "docs/architecture.md §3.1 claims {0} domain records", DocumentedDomainRecords);
    }

    [Fact]
    public void Abstractions_CompiledReferences_ExcludeForbiddenDependencies()
    {
        // Defense-in-depth: whatever the assembly actually links must not include forbidden deps.
        var referenced = Abstractions.GetReferencedAssemblies()
            .Select(a => a.Name ?? string.Empty)
            .ToList();

        referenced.Should().NotContain(n => n.StartsWith("AgentMemory.", StringComparison.Ordinal),
            "AgentMemory.Abstractions must not depend on any sibling AgentMemory.* package");
        referenced.Should().NotContain("Neo4j.Driver");
        referenced.Should().NotContain(n => n.StartsWith("Microsoft.SemanticKernel", StringComparison.Ordinal));
        referenced.Should().NotContain(n => n.StartsWith("Microsoft.Agents", StringComparison.Ordinal));
        // Never the full Microsoft.Extensions.AI implementation package.
        referenced.Should().NotContain("Microsoft.Extensions.AI");
    }

    [Fact]
    public void Abstractions_Csproj_DeclaresOnlyMicrosoftExtensionsAiAbstractions_AndNoProjectReferences()
    {
        var csprojPath = Path.Combine(RepoRoot(), "src", "AgentMemory.Abstractions", "AgentMemory.Abstractions.csproj");
        File.Exists(csprojPath).Should().BeTrue("the Abstractions project file must exist at {0}", csprojPath);

        var doc = XDocument.Load(csprojPath);

        var packageRefs = doc.Descendants("PackageReference")
            .Select(e => e.Attribute("Include")?.Value)
            .Where(v => !string.IsNullOrWhiteSpace(v))
            .ToList();
        packageRefs.Should().ContainSingle()
            .Which.Should().Be("Microsoft.Extensions.AI.Abstractions",
                "Abstractions may reference only Microsoft.Extensions.AI.Abstractions");

        var projectRefs = doc.Descendants("ProjectReference")
            .Select(e => e.Attribute("Include")?.Value)
            .ToList();
        projectRefs.Should().BeEmpty("Abstractions is the contract root and must not reference other projects");
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "AgentMemory.slnx")))
            dir = dir.Parent;
        dir.Should().NotBeNull("the test must run within the repository (AgentMemory.slnx not found above {0})", AppContext.BaseDirectory);
        return dir!.FullName;
    }

    /// <summary>Records (class) carry a compiler-generated <c>&lt;Clone&gt;$</c> method.</summary>
    private static bool IsRecord(Type type) =>
        type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)
            .Any(m => m.Name == "<Clone>$");
}
