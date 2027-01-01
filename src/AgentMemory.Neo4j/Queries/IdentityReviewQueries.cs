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
    /// The other decisions confirmed into this decision's observation, by a fact binding or by the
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

    /// <summary>
    /// AUTHORITY (<c>IdentityProofOptions.RefuseLowerRank</c>, opt-in): the authority rank of the decision's current revision, written with
    /// its proof record; null when it has none.
    /// </summary>
    internal const string DecisionAuthorityRank = """
        MATCH (d:IdentityDecision {id:$decisionId,owner_scope:$ownerScope})
        WHERE d.owner_id=$ownerId
        RETURN d.authority_rank AS rank
        """;

    /// <summary>
    /// F04 REOPEN (<c>IdentityReviewRequest.ReopenRelyingCloses</c>, opt-in): the owner's standing closure premises that relied on the
    /// decision, one row for each <c>RELIED_ON</c> edge, with the stored record of the decision revision that edge names (null when the
    /// decision holds no revision of that number). Bounded by <c>$limit</c>.
    /// </summary>
    internal const string StandingPremisesRelyingOn = """
        MATCH (p:ClosurePremise {owner_scope:$ownerScope})-[e:RELIED_ON]->(d:IdentityDecision {id:$decisionId,owner_scope:$ownerScope})
        WHERE p.owner_id=$ownerId AND p.state='standing'
        RETURN p.id AS id,p.kind AS kind,p.state AS state,p.prior_invalidated_at IS NULL AS liveBefore,e.identity_revision AS revision,e.side AS side,
            head([(d)-[:HAS_IDENTITY_REVISION]->(v:IdentityDecisionRevision)
                WHERE v.owner_scope=$ownerScope AND v.identity_revision=e.identity_revision | v.identity_record_json]) AS recordJson
        ORDER BY id,revision LIMIT $limit
        """;

    /// <summary>
    /// F04 REOPEN: undoes the closes of the given premises: only the owner's standing <c>reopenable</c> premises whose closed fact was
    /// live before the close. The close's own <c>SUPERSEDED_BY</c> edge goes. The closed fact gets back what the close overwrote
    /// (<c>invalidated_at</c>, <c>invalidated_reason</c>, <c>period_key</c>, <c>valid_until</c>, <c>valid_until_recorded_at</c>,
    /// <c>confidence</c>), unless another fact of the owner holds the same value in the period it would go back to (the value was said
    /// again: <c>restated</c>) or another close still stands on it (<c>closed_again</c>); then it stays closed and the premise says
    /// why. The closing fact is not touched. One row for each premise reopened.
    /// </summary>
    internal const string ReopenPremises = """
        UNWIND $ids AS premiseId
        MATCH (closed:Fact)-[:CLOSED_ON]->(p:ClosurePremise {id:premiseId,owner_scope:$ownerScope})
        WHERE p.owner_id=$ownerId AND closed.owner_id=$ownerId AND closed.id=p.closed_fact_id
          AND p.state='standing' AND p.kind='reopenable' AND p.prior_invalidated_at IS NULL
        WITH p,closed,
            EXISTS { MATCH (t:Fact {subject_key:closed.subject_key,predicate_key:closed.predicate_key,object_key:closed.object_key,
                owner_key:closed.owner_key,period_key:coalesce(p.prior_period_key,'')}) WHERE t<>closed } AS restated,
            EXISTS { MATCH (closed)-[:SUPERSEDED_BY]->(other:Fact) WHERE other.id<>p.closing_fact_id } AS closedAgain
        CALL (p,closed) {
            MATCH (closed)-[s:SUPERSEDED_BY]->(:Fact {id:p.closing_fact_id})
            DELETE s
        }
        WITH p,closed,CASE WHEN restated THEN 'restated' WHEN closedAgain THEN 'closed_again' ELSE null END AS note
        FOREACH (_ IN CASE WHEN note IS NULL THEN [1] ELSE [] END |
            SET closed.invalidated_at=p.prior_invalidated_at,closed.invalidated_reason=p.prior_invalidated_reason,
                closed.period_key=p.prior_period_key,closed.valid_until=p.prior_valid_until,
                closed.valid_until_recorded_at=p.prior_valid_until_recorded_at,closed.confidence=p.prior_confidence)
        SET p.state='reopened',p.reopened_at=datetime($reopenedAt),p.reopened_by=$actor,p.reopened_operation_id=$operationId,
            p.reopened_note=note
        RETURN p.id AS id,note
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
