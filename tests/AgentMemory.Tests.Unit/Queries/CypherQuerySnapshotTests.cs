using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;
using FluentAssertions;
using AgentMemory.Neo4j.Queries;

namespace AgentMemory.Tests.Unit.Queries;

/// <summary>
/// Snapshot and structural regression tests for all centralized Cypher query constants.
///
/// Snapshot strategy (no external Verify library):
///   - <see cref="CypherCatalog_MatchesSnapshot"/> writes a human-readable .snap file to the
///     source directory on first run (or when UPDATE_CYPHER_SNAPSHOTS=1).  Commit that file.
///   - Subsequent runs compare the live catalog against the committed snapshot; any mutation
///     (content change, addition, deletion) fails the test.
///   - To intentionally update: set env var UPDATE_CYPHER_SNAPSHOTS=1 and re-run once.
/// </summary>
public sealed class CypherQuerySnapshotTests
{
    // ── Snapshot file path lives alongside this source file ──────────────────

    private static readonly string SnapshotFilePath = ResolveSnapshotPath();

    private static string ResolveSnapshotPath([CallerFilePath] string? sourceFile = null)
        => Path.Combine(Path.GetDirectoryName(sourceFile)!, "CypherQuerySnapshot.snap");

    // ── Known Cypher node labels used across all *Queries classes ─────────────

    private static readonly HashSet<string> KnownNodeLabels = new(StringComparer.Ordinal)
    {
        "ConsolidationRun", "Conversation", "Entity", "EntitySummary", "Extractor", "Fact",
        // Owned by the explicitly enabled identity-evidence schema extension.
        "IdentityDecision", "IdentityDecisionRevision", "IdentityFactBinding", "IdentityRelationshipObservation",
        // R9-RECORD: unresolved-mention records, owned by identity-evidence (version 6).
        "UnresolvedMention",
        // B-SCHEMA-1: the said form of a mention, owned by identity-evidence (version 9).
        "IdentityMention",
        "MemoryReadAudit", "Message",
        "Migration", "Preference", "ReasoningStep", "ReasoningTrace",
        "Schema", "Tool", "ToolCall",
        // 30.4: upstream's own identity label, adopted by the working-memory extension.
        "User"
    };

    // ── Expected query inventory count ────────────────────────────────────────
    // Update this constant whenever queries are deliberately added or removed.
    // +EventDetailQueries.Read: opt-in decision-bound event details.

    private const int ExpectedQueryCount = 252; // +OwnerDataQueries.RelinkMentionMessages (B-SCHEMA-1: an imported identity mention is linked to its message again; MessageQueries.DeleteCascade also removes the mentions said in the message). +EntityQueries.CountOwnerEntitiesCapped/CountSharedEntitiesCapped and PreferenceQueries.CountOwnerPreferencesCapped/CountSharedPreferencesCapped (OwnerFirstEntityAndPreferenceSearch: G-14 owner-first plan counts for the two other labels, +4). // +MessageQueries.OwnerSessionsSayingRanked (HOP-RANK, 2026-12-24, +1). +MessageQueries.OwnerSessionsSaying (EVIDENCE-EDITOR, 2026-12-24, +1). Includes strict chat reads OwnedRecent and OwnedSearch. +MessageQueries.OwnerPastSearch (EPISODES-STATUS). +MessageQueries.OwnerPastSearchClosures (STALE-SOURCE). // +EntityQueries.FindFitting (R9-RECORD: the owner's live entities a mention fits, best first, for an unresolved-mention record; the record's own write is internal to UnresolvedMentionQueries, like the other identity writes, and MessageQueries.DeleteCascade now also removes the records said in the message). +PersonDetailQueries.Holders (R9-QUESTION-RESOLVE: a contested name's holders with whether each is confirmed, what its own facts and source messages say it is, and whom an open decision pairs it with). +PersonDetailQueries.NamesPage/Named (PEOPLE-READ-FEWER: the people with their names, counted to the bound before any per-person work, then the candidates' confirmation and the named people's facts in one read; Identities and Read share their fragments, unchanged in text). +OwnerDataQueries.OwnerlessConversationEvidence, +StampConversationOwners (RVW-CONVERSATION-OWNER-BACKFILL: conversations written before the owner stamp get the one owner their memories came from). +MessageQueries.ClaimConversations (RVW-ERASE-CONVERSATIONS: a message saved for an owner stamps its conversation, so the owner erase finds it). +EntityQueries.FindLiveBySeenName (IDENTITY-CONFIRMED-ALIAS: the writer finds a person by a short form a confirmed reference gave them, kept among the names identity saw them under by IdentityDecisionQueries.KeepSeenNames, internal like the rest of that class; no alias identity matches on). +SchemaQueries.AppliedMigrationVersions (DRT-2: start-up reads every applied migration once instead of asking once per script). +OwnerDataQueries.RefreshPersonSurfaces (REV2-2b: an imported owner's people get the names their bindings saw, as binding gives them). +OwnerDataQueries.ExistingMessages/HeldFact (independent review round 2: a planted message at an import marker refuses the import; a fact the owner already holds is left as it is). +PersonDetailQueries.Names (REV2-2: recall for people first reads only the people's own names, and the full read with every binding's name only when one of them is in the question). +OwnerDataQueries.OwnMessages (REV1-H2: a source message id stays on import only when it is the importing owner's own message here). +OwnerDataQueries.ExportRetiredEntitiesById (an entity-only confirmation names its retired target without a link, so the export carries it and import can refuse every unknown owned id). +OwnerDataQueries.ExportRetiredIdentityEntities/RestoreEntityRetirement/ForeignEndpoints/ReadImportedDecision/RefreshImportedDecision (PR #260 review: identity links to retired entities come back to retired copies; an endpoint a file names but the import does not create must be a shared entity, checked before any write; a confirmation current at export gets its imported target's fingerprint). +PersonDetailQueries.Identities/Read (ILC-33: identity-aware recall for people; the confirmed people and their names in one bounded read, the named people's bound facts in another, open proposals never followed). +OwnerDataQueries.ExportEntityIdentity/ImportEntityIdentity (ILC-30: the full identity round trip carries the identity properties of exported entities; the identity records and links themselves are per-label constants in OwnerDataQueries.IdentityRecords/IdentityLinks). +OwnerDataQueries.ExportIdentityResolutions (ILC-18 interim: with identity storage the owner export stays readable and lists which observation a confirmed decision resolved to which identity). +ConsolidationQueries.LiveEntities/LiveStatementTexts/LiveConnectionsOf/LivePreferenceSources/LivePreferencesById/CloseEntities/CloseConnections/ClosePreferences (AMDREAM001: the dreaming operations read what they need, decide in code, and close exactly the ids decided on, so a dry run and an apply run decide alike). +IntegrityQueries.MemoryWithoutEmbedding (41.10: a live memory stored without an embedding, which a failed embedding call leaves behind with only a log line; the repair is GenerateEmbeddingsBatchAsync). +OwnerDataQueries x12 (40.47 G3: erase in batches, export, restore closings and links). +IntegrityQueries x6 (40.50 G6: one read query per integrity rule). +FactQueries.FindLatestObjectOrShared (38.6 review: without an owner, "user" resolves to the person who named themselves, so a closed fact about "user" finds the edges hanging off that person). +EntityQueries.FindLiveByNameOrShared (38.6 review: a write without an owner reads shared-only, and the owner-only read found no subject, so a closed fact's edge never ended in a single-tenant store; the owner's entity first, then a shared one by owner_key = '*', a seek). +SchemaQueries.ServerVersion (G-16: FilteredVectorIndexes needs a 2026.x server, checked at bootstrap before creating the owner-filtered vector indexes, so an older server is refused by name rather than with a syntax error). +FactQueries.BackfillPeriodKeys (J-6: a value said again after it was replaced starts a second period; the fact MERGE now matches the open period only, so an existing store gets its period keys at bootstrap, before any write, or its live facts would be written twice). +FactQueries.SelectEchoedPredicates/FindTrimmedTwin/RewriteTrimmed (J-8a: the on-demand `retrim` repair of facts stored before predicate-echo trimming; never run at bootstrap). +MessageQueries.SetExtractionDeferred/GetExtractionDeferred and SchemaQueries.MessageExtractionDeferredIndex (37.4: a question-only turn waits, marked on its stored message for its owner, for the owner's next turn that tells something; the index makes that read a seek). +WorkingMemoryQueries.SelectRecentTopics (37.5: the "Lately" line, read only when WorkingMemoryOptions.RecentTopicsDays > 0). +EntityQueries.BackfillOwnerKeys and SchemaQueries.EntityOwnerKeyIndex (36.9: an existing store gets entity owner keys at bootstrap, and the shared half of entity resolution seeks owner_key = '*'). +MessageQueries.Invalidate (G-30: forget a message without deleting it; recent, search and whole-session reads skip it, as-of reads of earlier times keep it). +FactQueries.CountOwnerFactsCapped/CountSharedFactsCapped (G-14 owner-first recall: whether an owner, and apart from it the shared corpus, is small enough to be scored exactly, counted only up to threshold + 1 with one index seek each, so deciding never costs a scan of a large owner and one large shared corpus never turns owner-first off for everyone). +EntityQueries.FindLiveByName (I-7 review round 4: the user's person entity is found live only, never a merged tombstone or an invalidated node). +FactQueries.FindLatestObject (I-5 review round 3: the user's name is read by subject_key/predicate_key in one keyed query instead of every "user" fact with its vector). +WorkingMemoryQueries.NextValidityBoundary/ClearAllBlocks (2026-09-26 review: the profile block records the next moment a fact in it can expire or start, and a prune across all owners clears every block, so neither time nor a prune leaves it serving facts that are gone). +DerivedFactQueries.UpsertDerived (30.6: the session accountant's write. GetGroupFacts and CascadeInvalidateDerived are owner-conditional/alias-parameterised METHODS and so excluded, like GetBySubject -- note the cascade is a FRAGMENT spliced into Supersede/Invalidate rather than a statement of its own, because staleness protection has to happen inside the same transaction that retracts the input; an eventually-consistent sweep leaves a window in which a derived 750 whose input 800 was just superseded is still retrievable). // +WorkingMemoryQueries.SelectStableFacts/SelectActivePreferences/SelectTopEntities/UpsertBlock/GetBlock/GetBlockHash/ClearBlock (30.4: the working-memory tier compiles a per-owner block in three reads and stores it in at most one write; GetBlockHash is the short-circuit that makes an unchanged rebuild free).  // +FactQueries.GetSupersessionPredecessors (30.2: live recall filters invalidated_at IS NULL, so a superseded fact is ABSENT rather than shown as old -- this walks the SUPERSEDED_BY edges nothing on a read path had ever read, batched per recall and anchored on ids the caller already holds). // +SchemaQueries.ListAppliedMigrations (30.14: the schema-extension owners report reads (:Migration) rows to attribute every applied ext/<id>/000N script to its extension -- and to FAIL when the database carries schema from a module this binary does not have registered. SchemaQueries.RecordMigration also changed in the same task: it now writes m.extension_id, the discriminator that makes the attribution possible at all -- a property on the existing bookkeeping node rather than a new (:ExtensionMigration) label, because :Migration is not a domain label and so costs nothing in parity). // +ReasoningQueries.PromoteTrace (PLAN 0.3: UpdateTrace supplied $traceKind and never SET it, and Neo4j ignores unused parameters -- so read-modify-update promotion succeeded, returned the re-read node, and reported Kind=Episode. A dedicated statement rather than a widened UpdateTrace, because whole-object writes would let a stale completion call demote a promoted procedure). // +EntitySummaryQueries.Upsert (PLAN 12.7 / S1: GetByEntity and DeleteByEntity are owner-conditional METHODS and so excluded, like GetBySubject). // +FactQueries.MentionCounts (PLAN 10.3: reads the INGESTION-side salience counter for a whole candidate set in one query -- deliberately not the :MemoryReadAudit trail, which counts our own retrievals and would make ranking self-reinforcing). // +SchemaQueries.TraceKindIndex (PLAN 7.2: the promotion marker separating an episode from a reusable procedure -- seekable so a procedures-only search is a seek rather than a post-filter over the whole label, and mirroring trace_success_idx). // +SchemaQueries.FactOwnerKeyIndex (measured: FindDuplicate runs on every fact write and had NO index entry point, planning a full 20,000-row scan; this seeks 100). // +SchemaQueries.MessageSessionIndex (measured: Neo4j will not seek a composite from a leading-column predicate alone, so 0007's (session_id, timestamp) gave GetRecentBySession nothing). // +SchemaQueries.MessageSessionTimestampIndex (Message.session_id is the predicate of the PRIMARY short-term recall path -- MessageQueries.cs:201, run on essentially every turn -- and nothing indexed it, so the plan was proportional to every message in the store rather than to the session; composite because TemporalQueries.cs:99-103 adds a trailing timestamp range to the same equality). // +SchemaQueries.FactPredicateKeyIndex (the same shape one column over: predicate_key sits at column 3 of fact_merge_key_idx and Neo4j serves a composite only on a matching PREFIX, so FactQueries.cs:88 had no index entry point at all -- a full :Fact scan across all owners whenever relation-completeness retrieval fires). // +SchemaQueries.MemoryReadAuditMemoryIdIndex (BUG-A2: HistoryQueries OPTIONAL MATCHes MemoryReadAudit on memory_id, which nothing indexed, so every history row scanned the whole label -- and the label grows ~25 rows per recall, so it degrades with TIME rather than data size). // +SchemaQueries.FactMergeKeyIndex (L11: every fact MERGE was an all-:Fact label scan; the composite {subject_key, object_key, predicate_key, owner_key} index is what makes the range-index key cap real for facts, which is why IndexKeyBudget.EnsureCompositeIndexable lands with it). // -1: SearchByCanonicalPredicates became an owner-conditional *method* (excluded, like GetBySubject) when the audit found it ignored IncludeShared and coerced a null-owner scope to the shared bucket. // +FactQueries.SelectFactsMissingCanonicalKeys/ApplyCanonicalKeys (Phase 1.1: canonical identity needs a C#-driven backfill, since Cypher's toLower diverges from ToLowerInvariant on U+0130). // +FactQueries.SearchByCanonicalPredicates (G3B.13: top-K is a relevance cutoff and cannot answer "how many", so a relation is retrieved whole via predicate_key). // +SchemaQueries.ShowIndexStates (BUG-S1: only vector-index dimensions were validated at bootstrap, so a FAILED range index degraded silently into full scans). base + ConsolidationQueries/SchemaQueries/TOUCHED/ConflictQueries consts. +MessageQueries.GetAllBySession (cycle-3); +SchemaQueries.ShowConstraintNames/ShowIndexNames (schema-check CLI); +SchemaPersistenceQueries.Save/DeactivateByName/LoadActiveByName/LoadByNameVersion/List/Exists/DeleteById (G4 schema-node CRUD, 7); +MemoryReadAudit constraint/index. Owner-conditional queries are *methods* (excluded): EntityQueries.ApplyConfidenceDelta/Delete/MergeEntities/SearchByLocation/SearchInBoundingBox/GetByType/FindSimilarByEmbedding, FactQueries.Delete/FindByTriple, PreferenceQueries.Delete, DecayQueries.PruneEntities/PruneFacts/PrunePreferences, ExtractorQueries.GetEntityProvenance, ReasoningQueries.ListTracesBySession (R2 owner-scoped 2026-06-13), ReasoningQueries.DeleteBySession (R6-C owner-scoped 2026-06-20: const→method, −1); +PreferenceQueries.UpsertBatch/RelationshipQueries.UpsertBatch (feat-04, +2).

    // ── MemberData source ─────────────────────────────────────────────────────

    // W1.1 adds one fused statement for each node memory kind.
    private const int FusedPersistenceQueryCount = 3;

    public static IEnumerable<object[]> GetAllCypherQueries()
        => CypherQueryRegistry.GetAll().Select(q => new object[] { q.Name, q.Cypher });

    // =========================================================================
    // Snapshot regression test
    // =========================================================================

    /// <summary>
    /// Detects any unintentional modification, addition, or deletion of Cypher queries.
    /// The companion file <c>CypherQuerySnapshot.snap</c> must be committed to git.
    /// Set env var <c>UPDATE_CYPHER_SNAPSHOTS=1</c> to regenerate the snapshot.
    /// </summary>
    [Fact]
    public void CypherCatalog_MatchesSnapshot()
    {
        var current = BuildCatalogText();
        bool forceUpdate = string.Equals(
            Environment.GetEnvironmentVariable("UPDATE_CYPHER_SNAPSHOTS"), "1",
            StringComparison.OrdinalIgnoreCase);

        if (!File.Exists(SnapshotFilePath) || forceUpdate)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(SnapshotFilePath)!);
            File.WriteAllText(SnapshotFilePath, current, Encoding.UTF8);

            if (forceUpdate) return;

            Assert.Fail(
                $"Snapshot file was missing and has been created at:\n  {SnapshotFilePath}\n\n" +
                "Commit this file to establish the Cypher query baseline, then re-run the test.");
        }

        var expected = NormalizeLineEndings(File.ReadAllText(SnapshotFilePath, Encoding.UTF8));
        var actual = NormalizeLineEndings(current);

        actual.Should().Be(expected,
            because:
                "Cypher query content must not change without a deliberate snapshot update.\n" +
                $"If the change is intentional, set UPDATE_CYPHER_SNAPSHOTS=1 and re-run, " +
                $"then commit the updated snapshot at:\n  {SnapshotFilePath}");
    }

    // =========================================================================
    // Query inventory test
    // =========================================================================

    /// <summary>
    /// Guards against accidentally deleted query constants by asserting a fixed total count.
    /// Update <see cref="ExpectedQueryCount"/> when queries are deliberately added or removed.
    /// </summary>
    [Fact]
    public void CypherQueryInventory_CountMatchesExpected()
    {
        var queries = CypherQueryRegistry.GetAll();

        queries.Should().HaveCount(ExpectedQueryCount + FusedPersistenceQueryCount,
            because:
                $"the catalog must contain exactly {ExpectedQueryCount + FusedPersistenceQueryCount} Cypher query constants. " +
                "Update CypherQuerySnapshotTests.ExpectedQueryCount if the change was intentional.");
    }

    // =========================================================================
    // Structural validation — Theory tests (one assertion per query)
    // =========================================================================

    /// <summary>
    /// Every query must start with a recognised Cypher keyword.
    /// </summary>
    [Theory]
    [MemberData(nameof(GetAllCypherQueries))]
    public void CypherQuery_StartsWithValidKeyword(string name, string cypher)
    {
        var trimmed = cypher.TrimStart();

        trimmed.Should().MatchRegex(
            @"^(MATCH|MERGE|CREATE|CALL|WITH|UNWIND|OPTIONAL|RETURN|DELETE|SET|REMOVE|DROP|SHOW|DETACH)",
            because: $"{name} must start with a valid Cypher keyword");
    }

    /// <summary>
    /// Any query that contains a WHERE or SET clause must use $parameter placeholders,
    /// not hardcoded literal values (exempting DDL schema statements).
    /// </summary>
    [Theory]
    [MemberData(nameof(GetAllCypherQueries))]
    public void CypherQuery_UsesParameterizedValues_WhenWhereOrSetPresent(string name, string cypher)
    {
        var upper = cypher.ToUpperInvariant();

        bool isDdl = upper.Contains("CREATE INDEX")
            || upper.Contains("CREATE FULLTEXT INDEX")
            || upper.Contains("CREATE VECTOR INDEX")
            || upper.Contains("CREATE POINT INDEX")
            || upper.Contains("CREATE CONSTRAINT")
            || upper.Contains("DROP INDEX")
            || upper.Contains("DROP CONSTRAINT")
            || upper.Contains("REQUIRE ");

        if (isDdl) return;

        bool hasFilterOrMutation =
            Regex.IsMatch(upper, @"\bWHERE\b") ||
            Regex.IsMatch(upper, @"\bSET\b");

        if (hasFilterOrMutation)
        {
            cypher.Should().Contain("$",
                because:
                    $"{name} contains WHERE or SET — all variable values must use $parameter syntax");
        }
    }

    /// <summary>
    /// Node labels referenced in pattern positions must belong to the known domain schema.
    /// This catches typos and orphaned references to labels that no longer exist.
    /// </summary>
    [Theory]
    [MemberData(nameof(GetAllCypherQueries))]
    public void CypherQuery_OnlyReferencesKnownNodeLabels(string name, string cypher)
    {
        // Match "(varname:Label" or "(:Label" — node pattern label references only
        var labelPattern = new Regex(@"\(\w*:([\w]+)");
        var matches = labelPattern.Matches(cypher);

        foreach (Match match in matches)
        {
            var label = match.Groups[1].Value;
            KnownNodeLabels.Should().Contain(label,
                because:
                    $"{name} references node label '{label}' which is not in the known domain schema. " +
                    "Add it to KnownNodeLabels if it is intentional.");
        }
    }

    /// <summary>
    /// Every query must have balanced parentheses — a structural indicator of well-formed Cypher.
    /// </summary>
    [Theory]
    [MemberData(nameof(GetAllCypherQueries))]
    public void CypherQuery_HasBalancedParentheses(string name, string cypher)
    {
        int depth = 0;
        int lineNumber = 1;

        foreach (char c in cypher)
        {
            if (c == '\n') lineNumber++;
            else if (c == '(') depth++;
            else if (c == ')')
            {
                depth--;
                depth.Should().BeGreaterThanOrEqualTo(0,
                    because: $"{name} has an unmatched closing parenthesis near line {lineNumber}");
            }
        }

        depth.Should().Be(0,
            because: $"{name} has {depth} unmatched opening parenthesis/parentheses");
    }

    // =========================================================================
    // Helpers
    // =========================================================================

    private static string BuildCatalogText()
    {
        var queries = CypherQueryRegistry.GetAll()
            .OrderBy(q => q.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var sb = new StringBuilder();
        sb.AppendLine($"# Cypher Query Snapshot — {queries.Count} queries");
        sb.AppendLine("# Auto-generated by CypherQuerySnapshotTests.");
        sb.AppendLine("# To regenerate: set UPDATE_CYPHER_SNAPSHOTS=1 and re-run the test.");
        sb.AppendLine();

        foreach (var (queryName, cypher) in queries)
        {
            sb.AppendLine($"## {queryName}");
            sb.AppendLine(cypher.Trim());
            sb.AppendLine();
        }

        return sb.ToString();
    }

    private static string NormalizeLineEndings(string text)
        => text.Replace("\r\n", "\n").Replace("\r", "\n");
}
