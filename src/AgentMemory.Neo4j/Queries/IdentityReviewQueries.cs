namespace AgentMemory.Neo4j.Queries;

/// <summary>Scoped immutable review revisions and rewiring of decision-owned support only.</summary>
internal static class IdentityReviewQueries
{
    internal const string GetOperation = """
        MATCH (r:IdentityDecisionRevision {id:$revisionId,owner_scope:$ownerScope})
        RETURN r.identity_record_json AS recordJson
        """;

    internal const string History = """
        MATCH (d:IdentityDecision {id:$decisionId,owner_scope:$ownerScope})-[:HAS_IDENTITY_REVISION]->(r:IdentityDecisionRevision)
        WHERE r.owner_scope=$ownerScope AND ($beforeVersion IS NULL OR r.identity_revision<$beforeVersion)
        RETURN r.identity_record_json AS recordJson ORDER BY r.identity_revision DESC LIMIT $limit
        """;

    internal const string ReadBindings = """
        MATCH (b:IdentityFactBinding {identity_decision_id:$decisionId,owner_scope:$ownerScope})
        OPTIONAL MATCH (f:Fact)-[:HAS_IDENTITY_BINDING]->(b)
        RETURN b.id AS id,b.identity_fact_role AS role,collect(DISTINCT f.id) AS facts
        ORDER BY id LIMIT $limit
        """;

    internal const string ClearBindingTarget = """
        MATCH (b:IdentityFactBinding {id:$bindingId,identity_decision_id:$decisionId,owner_scope:$ownerScope})
              -[:DECIDED_BY]->(d:IdentityDecision {id:$decisionId,owner_scope:$ownerScope})
        WHERE ($ownerId IS NULL AND b.owner_id IS NULL) OR b.owner_id=$ownerId
        OPTIONAL MATCH (b)-[old:RESOLVES_TO]->(:Entity)
        WITH b,collect(old) AS previous WHERE size(previous)=1
        FOREACH (edge IN previous | DELETE edge)
        RETURN b.id AS id
        """;

    /// <summary>
    /// RVW-REVIEW-STRANDS: the other decisions confirmed into this decision's observation, by a fact binding or by the
    /// decision itself. A review that resolves the observation elsewhere hides it from identity lookups, so those would
    /// lose their facts with no signal.
    /// </summary>
    internal const string ConfirmedIntoObservation = """
        CALL {
            MATCH (b:IdentityFactBinding {owner_scope:$ownerScope})-[:RESOLVES_TO]->(:Entity {id:$observationId})
            WHERE b.identity_decision_id <> $decisionId
            RETURN b.identity_decision_id AS id
            UNION
            MATCH (d:IdentityDecision {owner_scope:$ownerScope})-[:RESOLVES_TO]->(:Entity {id:$observationId})
            WHERE d.id <> $decisionId
            RETURN d.id AS id
        }
        WITH DISTINCT id ORDER BY id LIMIT $limit
        RETURN collect(id) AS decisions
        """;

    internal const string SetDecisionTarget = """
        MATCH (d:IdentityDecision {id:$decisionId,owner_scope:$ownerScope}),(t:Entity {id:$targetId})
        WHERE t.invalidated_at IS NULL AND t.merged_into IS NULL AND
            (($ownerId IS NULL AND t.owner_id IS NULL) OR
             ($ownerId IS NOT NULL AND (t.owner_id=$ownerId OR ($includeShared AND t.owner_id IS NULL))))
        OPTIONAL MATCH (d)-[old:RESOLVES_TO]->(:Entity)
        WITH d,t,collect(old) AS previous WHERE size(previous)<=1
        FOREACH (edge IN previous | DELETE edge)
        MERGE (d)-[:RESOLVES_TO]->(t)
        RETURN d.id AS id
        """;

    // Merge copies seen names to the survivor and leaves the original names and a
    // forwarding ID on each predecessor. A decision's immutable evidence still
    // names its original target, including after several successive merges.
    internal const string SeenNameMerges = """
        MATCH (e:Entity {owner_id: $ownerId})
        WHERE e.merged_into IS NOT NULL AND any(s IN e.identity_surfaces WHERE s IN $names)
        RETURN e.id AS id, e.merged_into AS survivor
        """;

    // Initial confirmations can have neither a fact binding nor a decision target edge.
    // Restrict the search to this owner's current records. The repository checks the
    // actual target on the decoded decision before accepting any spelling as evidence.
    internal const string OtherConfirmationRecords = """
        MATCH (t:Entity {id: $targetId, owner_id: $ownerId})
        WHERE t.merged_into IS NULL AND any(s IN t.identity_surfaces WHERE s IN $names)
        MATCH (d:IdentityDecision {owner_scope: $ownerScope, owner_id: $ownerId})
        WHERE d.id <> $decisionId AND d.identity_target_snapshot IS NOT NULL
          AND any(literal IN $targetLiterals WHERE d.identity_record_json CONTAINS literal)
        RETURN d.identity_record_json AS recordJson
        """;

    // Consult bindings after rewiring. The former target can still have a direct
    // binding of its own even if no other decision confirms that spelling.
    internal const string WithdrawSeenNames = """
        MATCH (t:Entity {id: $targetId, owner_id: $ownerId})
        WHERE t.merged_into IS NULL AND any(s IN t.identity_surfaces WHERE s IN $names)
        OPTIONAL MATCH (b:IdentityFactBinding {owner_id: $ownerId, owner_scope: $ownerScope})-[:RESOLVES_TO]->(t)
        WHERE b.identity_observed_surface IN $names
        WITH t, collect(DISTINCT b.identity_observed_surface) AS supported
        SET t.identity_surfaces = [s IN t.identity_surfaces WHERE NOT s IN $names OR s IN supported]
        """;

    internal const string ClearProposals = """
        MATCH (d:IdentityDecision {id:$decisionId,owner_scope:$ownerScope})-[r:POSSIBLE_SAME_AS]->()
        DELETE r
        """;

    internal const string CommitRevision = """
        MATCH (d:IdentityDecision {id:$decisionId,owner_scope:$ownerScope})
        WHERE d.identity_revision=$expectedVersion
        SET d.identity_record_json=$recordJson,d.identity_target_snapshot=$targetSnapshot,d.identity_revision=$version
        CREATE (r:IdentityDecisionRevision {id:$revisionId,owner_scope:$ownerScope,owner_id:$ownerId,
            identity_record_json:$recordJson,identity_revision:$version,created_at:datetime($reviewedAt)})
        CREATE (d)-[:HAS_IDENTITY_REVISION]->(r)
        RETURN d.id AS id
        """;
}
