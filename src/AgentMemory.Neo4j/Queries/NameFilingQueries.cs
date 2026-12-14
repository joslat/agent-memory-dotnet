namespace AgentMemory.Neo4j.Queries;

/// <summary>
/// AREAS-P1-FILE: a fact's name filings (<c>IdentityResolutionOptions.FileFactsByNameWord</c>, opt-in), kept on the fact as
/// the ids of the decisions it is filed under, apart from its bindings. Declared by the identity-evidence extension.
/// </summary>
internal static class NameFilingQueries
{
    /// <summary>Adds each decision id to its fact's filings once; only the owner's facts.</summary>
    internal const string Save = """
        UNWIND $rows AS r
        MATCH (f:Fact {id: r.factId})
        WHERE ($ownerId IS NULL AND f.owner_id IS NULL) OR ($ownerId IS NOT NULL AND f.owner_id = $ownerId)
        SET f.identity_name_filings = CASE WHEN r.decisionId IN coalesce(f.identity_name_filings, [])
            THEN f.identity_name_filings ELSE coalesce(f.identity_name_filings, []) + r.decisionId END
        RETURN count(DISTINCT f) AS written
        """;
}
