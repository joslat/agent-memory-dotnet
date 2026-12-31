namespace AgentMemory.Neo4j.Infrastructure;

/// <summary>
/// Lightweight fluent builder for composing Cypher queries with optional clauses.
/// Not a full AST — designed for the 3-5 queries that need dynamic WHERE/ORDER/LIMIT.
/// </summary>
/// <remarks>
/// Each method returns a new immutable instance, making instances safe to share across threads.
/// Parameters always use <c>$paramName</c> syntax — never interpolated values.
/// </remarks>
internal sealed class CypherBuilder
{
    private readonly IReadOnlyList<string> _lines;
    private readonly bool _whereStarted;

    /// <summary>Creates an empty builder.</summary>
    public CypherBuilder()
    {
        _lines = Array.Empty<string>();
        _whereStarted = false;
    }

    private CypherBuilder(IReadOnlyList<string> lines, bool whereStarted)
    {
        _lines = lines;
        _whereStarted = whereStarted;
    }

    // ── Static factory methods ─────────────────────────────────────────────────

    /// <summary>Start a query with a MATCH clause.</summary>
    public static CypherBuilder Match(string pattern)
        => new(new[] { "MATCH " + pattern }, whereStarted: false);

    /// <summary>Start a query with a CALL clause.</summary>
    public static CypherBuilder Call(string procedure)
        => new(new[] { "CALL " + procedure }, whereStarted: false);

    // ── Structural clauses ─────────────────────────────────────────────────────

    /// <summary>Append an OPTIONAL MATCH clause.</summary>
    public CypherBuilder OptionalMatch(string pattern)
        => Append("OPTIONAL MATCH " + pattern);

    /// <summary>Append a WITH clause.</summary>
    public CypherBuilder With(string clause)
        => Append("WITH " + clause);

    /// <summary>Append an UNWIND clause.</summary>
    public CypherBuilder Unwind(string clause)
        => Append("UNWIND " + clause);

    /// <summary>Append a SET clause.</summary>
    public CypherBuilder Set(string clause)
        => Append("SET " + clause);

    /// <summary>Append a RETURN clause.</summary>
    public CypherBuilder Return(string clause)
        => Append("RETURN " + clause);

    // ── WHERE / AND / OR ──────────────────────────────────────────────────────

    /// <summary>
    /// Append a WHERE condition. The first condition emits <c>WHERE</c>;
    /// subsequent conditions emit <c>AND</c>. Skipped when <paramref name="when"/> is false.
    /// </summary>
    public CypherBuilder Where(string condition, bool when = true)
        => AddCondition(condition, "AND", when);

    /// <summary>
    /// Append an AND condition (or WHERE if no condition exists yet).
    /// Skipped when <paramref name="when"/> is false.
    /// </summary>
    public CypherBuilder And(string condition, bool when = true)
        => AddCondition(condition, "AND", when);

    /// <summary>
    /// Append an OR condition (or WHERE if no condition exists yet).
    /// Skipped when <paramref name="when"/> is false.
    /// </summary>
    public CypherBuilder Or(string condition, bool when = true)
        => AddCondition(condition, "OR", when);

    // ── Ordering and pagination ────────────────────────────────────────────────

    /// <summary>Append an ORDER BY clause. Skipped when <paramref name="when"/> is false.</summary>
    public CypherBuilder OrderBy(string clause, bool when = true)
        => when ? Append("ORDER BY " + clause) : this;

    /// <summary>Append a SKIP clause. Skipped when <paramref name="when"/> is false.</summary>
    public CypherBuilder Skip(string param, bool when = true)
        => when ? Append("SKIP " + param) : this;

    /// <summary>Append a LIMIT clause. Skipped when <paramref name="when"/> is false.</summary>
    public CypherBuilder Limit(string param, bool when = true)
        => when ? Append("LIMIT " + param) : this;

    // ── Vector search ──────────────────────────────────────────────────────────

    /// <summary>
    /// Append a CALL+YIELD block for a vector similarity search query.
    /// </summary>
    /// <param name="indexName">The vector index name.</param>
    /// <param name="embeddingParam">
    /// Cypher expression for the query vector, e.g. <c>$embedding</c> or <c>node.embedding</c>.
    /// </param>
    /// <param name="nodeAlias">Alias for the yielded node.</param>
    /// <param name="topK">Maximum number of candidate results from the index.</param>
    public CypherBuilder WithVectorSearch(string indexName, string embeddingParam, string nodeAlias, int topK)
    {
        var lines = new List<string>(_lines)
        {
            $"CALL db.index.vector.queryNodes('{indexName}', {topK}, {embeddingParam})",
            $"YIELD {nodeAlias}, score"
        };
        return new CypherBuilder(lines, _whereStarted);
    }

    /// <summary>
    /// R9-EXACT-VECTOR-SCORES: replaces the index's score with the exact cosine of the stored vector, right after a
    /// vector-index head. A vector index on Neo4j 5.23 and later quantizes its vectors by default, so the score it
    /// yields is approximate (measured on neo4j:5.26: up to 0.011 off the exact cosine) and can differ between two
    /// builds of the same index; two near-equal candidates then swap places from run to run. The exact score is the
    /// one <see cref="WithOwnerScan"/> already uses. Skipped when <paramref name="when"/> is false, which leaves the
    /// query byte-for-byte what it was.
    /// </summary>
    public CypherBuilder WithExactScore(string nodeAlias, string embeddingParam, bool when = true)
        => when
            ? new CypherBuilder(new List<string>(_lines) { $"WITH {nodeAlias}, vector.similarity.cosine({nodeAlias}.embedding, {embeddingParam}) AS score" }, whereStarted: false)
            : this;

    /// <summary>
    /// G-16: the head of an owner-filtered vector search (Neo4j 2026.x, Cypher 25): the owner-filtered index, filtered
    /// inside the index on <c>owner_key = {ownerKeyParam}</c> (the server accepts an exact value there, not a list or
    /// an OR), yielding the same <c>node, score</c> pair as <see cref="WithVectorSearch"/> so every clause after it is
    /// shared with the global-index query.
    /// </summary>
    public CypherBuilder WithFilteredVectorSearch(string label, string indexName, string embeddingParam, string nodeAlias, int topK, string ownerKeyParam)
    {
        var lines = new List<string>(_lines)
        {
            "CYPHER 25",
            $"MATCH ({nodeAlias}:{label})",
            $"SEARCH {nodeAlias} IN (VECTOR INDEX {indexName} FOR {embeddingParam} WHERE {nodeAlias}.owner_key = {ownerKeyParam} LIMIT {topK}) SCORE AS score",
            $"WITH {nodeAlias}, score",
        };
        return new CypherBuilder(lines, whereStarted: false);
    }

    /// <summary>
    /// G-14: the head of an owner-scoped similarity scan, the index-free twin of
    /// <see cref="WithVectorSearch"/>: this owner's rows by the indexed <c>owner_id</c> (derived facts and rows
    /// older than <c>owner_key</c> included) and, with shared included, the shared rows by the indexed
    /// <c>owner_key = '*'</c> (two seeks, profiled), each scored with <c>vector.similarity.cosine</c>, yielding the
    /// same <c>node, score</c> pair so every clause after it is shared with the indexed query. Rows of another
    /// dimension are skipped, as the index skips them (cosine would throw on them). Known gap: a derived fact
    /// with no owner carries no <c>owner_key</c> (guard G2), so the shared branch does not see it; such a fact
    /// exists only when an owner-less write meets derived memory, both off by default.
    /// <paramref name="sharedPredicate"/> replaces the shared test for a label that carries no <c>owner_key</c>
    /// (preferences: <c>node.owner_id IS NULL</c>, a label scan); null keeps the text above.
    /// </summary>
    public CypherBuilder WithOwnerScan(string label, bool includeShared, string embeddingParam, string nodeAlias, string? sharedPredicate = null)
    {
        var owner = includeShared
            ? $"({nodeAlias}.owner_id = $ownerId OR {sharedPredicate ?? $"({nodeAlias}.owner_key = '*' AND {nodeAlias}.owner_id IS NULL)"})"
            : $"{nodeAlias}.owner_id = $ownerId";
        var lines = new List<string>(_lines)
        {
            $"MATCH ({nodeAlias}:{label})",
            $"WHERE {owner} AND {nodeAlias}.embedding IS NOT NULL AND size({nodeAlias}.embedding) = size({embeddingParam})",
            $"WITH {nodeAlias}, vector.similarity.cosine({nodeAlias}.embedding, {embeddingParam}) AS score",
        };
        return new CypherBuilder(lines, whereStarted: false);
    }

    // ── Raw fragment escape hatch (internal: builder-generated fragments only) ──

    /// <summary>
    /// Appends a pre-formatted, <b>already-parameterized</b> Cypher fragment verbatim — specifically the
    /// <c>AND</c>-condition lines produced by <see cref="Queries.MetadataFilterBuilder.Build"/>, whose
    /// values are always bound as <c>$param</c> placeholders. Multi-line fragments are split and each
    /// non-empty line is appended as a separate clause. Skipped when the fragment is null, whitespace,
    /// or <paramref name="when"/> is false.
    /// </summary>
    /// <remarks>
    /// Deliberately <c>internal</c> rather than public: this is not a general raw-Cypher escape hatch.
    /// Callers must never pass untrusted or hand-concatenated text here — use the typed clause methods
    /// (<see cref="Where(string, bool)"/>, <see cref="And(string, bool)"/>) for those.
    /// </remarks>
    internal CypherBuilder AndRawFragment(string? fragment, bool when = true)
    {
        if (!when || string.IsNullOrWhiteSpace(fragment))
            return this;

        var fragmentLines = fragment
            .Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
            .Where(l => !string.IsNullOrWhiteSpace(l))
            .ToArray();

        if (fragmentLines.Length == 0) return this;

        var newLines = new List<string>(_lines);
        newLines.AddRange(fragmentLines);
        return new CypherBuilder(newLines, _whereStarted);
    }

    // ── Build ──────────────────────────────────────────────────────────────────

    /// <summary>Returns the composed Cypher query as a single string with newline separators.</summary>
    public string Build()
        => string.Join(Environment.NewLine, _lines);

    // ── Private helpers ────────────────────────────────────────────────────────

    private CypherBuilder AddCondition(string condition, string connector, bool when)
    {
        if (!when) return this;
        var prefix = _whereStarted ? connector : "WHERE";
        var lines = new List<string>(_lines) { $"{prefix} {condition}" };
        return new CypherBuilder(lines, whereStarted: true);
    }

    private CypherBuilder Append(string line)
        => new(new List<string>(_lines) { line }, _whereStarted);
}
