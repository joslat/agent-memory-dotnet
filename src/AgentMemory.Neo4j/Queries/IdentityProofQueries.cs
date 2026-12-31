namespace AgentMemory.Neo4j.Queries;

/// <summary>
/// The identity proof schema (migration 0009, opt-in): the said form of each mention, the candidates of a decision revision,
/// the proof properties of a decision and what a close relied on. Every write is a MERGE on the unique id, only on a node
/// that is the owner's, and nothing in this file is read by a query that existed before it.
/// </summary>
internal static class IdentityProofQueries
{
    /// <summary>
    /// Writes mentions by id. Links the message (when it is one of the owner's conversation), the decision, the held record and
    /// each fact end that exists and is the owner's. A link whose far end is missing is left out, never the mention.
    /// </summary>
    internal const string SaveMentions = """
        UNWIND $rows AS r
        MERGE (m:IdentityMention {id: r.id})
          ON CREATE SET m.owner_id = $ownerId, m.owner_scope = $scope, m.created_at = datetime(r.createdAt)
        WITH m, r WHERE m.owner_id = $ownerId AND m.owner_scope = $scope
        SET m += r.props,
            m.said_at = CASE WHEN r.saidAt IS NULL THEN null ELSE datetime(r.saidAt) END
        WITH m, r
        CALL (m, r) {
          MATCH (msg:Message {id: m.message_id})<-[:HAS_MESSAGE]-(:Conversation {user_id: $ownerId})
          MERGE (m)-[:MENTION_IN]->(msg)
        }
        CALL (m, r) {
          MATCH (d:IdentityDecision {id: r.decisionId, owner_scope: $scope})
          MERGE (m)-[:MENTION_DECIDED_BY]->(d)
        }
        CALL (m, r) {
          MATCH (u:UnresolvedMention {id: r.heldId}) WHERE u.owner_id = $ownerId
          MERGE (m)-[:HELD_AS]->(u)
        }
        CALL (m, r) {
          UNWIND r.factEnds AS e
          MATCH (f:Fact {id: e.factId}) WHERE f.owner_id = $ownerId
          MERGE (f)-[:SAID_END {role: e.role}]->(m)
        }
        RETURN count(m) AS written
        """;

    /// <summary>The owner's mentions said in one message, with their decision, held record and fact ends.</summary>
    internal const string MentionsInMessage = """
        MATCH (m:IdentityMention {owner_scope: $scope, message_id: $messageId})
        RETURN m AS node,
               head([(m)-[:MENTION_DECIDED_BY]->(d:IdentityDecision) | d.id]) AS decisionId,
               head([(m)-[:HELD_AS]->(u:UnresolvedMention) | u.id]) AS heldId,
               [(f:Fact)-[e:SAID_END]->(m) | {factId: f.id, role: e.role}] AS factEnds
        ORDER BY m.quote_start, m.id
        """;

    /// <summary>
    /// Writes the proof properties on the revision node of one number, and on the decision too when that is its current revision.
    /// A second write for the same revision with a lower authority rank than the one that revision already stores writes nothing.
    /// A new revision is always recorded as it was decided: whether a lower rank may move a decision at all is decided before
    /// the move, not here, so the record never disagrees with the decision it describes. Nothing is written when the decision is
    /// not the owner's or the revision does not exist.
    /// </summary>
    internal const string SaveDecisionProof = """
        MATCH (d:IdentityDecision {id: $decisionId, owner_scope: $scope})-[:HAS_IDENTITY_REVISION]->(v:IdentityDecisionRevision {identity_revision: $revision})
        WHERE d.owner_id = $ownerId AND v.owner_id = $ownerId
          AND (v.authority_rank IS NULL OR v.authority_rank <= $rank)
        SET v += $revisionProps, v.decided_at = datetime($decidedAt)
        FOREACH (_ IN CASE WHEN d.identity_revision = $revision THEN [1] ELSE [] END |
          SET d += $props, d.decided_at = datetime($decidedAt))
        RETURN count(v) AS written
        """;

    /// <summary>The proof properties of a decision and of its revision of one number.</summary>
    internal const string ReadDecisionProof = """
        MATCH (d:IdentityDecision {id: $decisionId, owner_scope: $scope})
        OPTIONAL MATCH (d)-[:HAS_IDENTITY_REVISION]->(v:IdentityDecisionRevision {identity_revision: $revision})
        RETURN properties(d) AS decision, properties(v) AS revision
        """;

    /// <summary>
    /// Writes the candidates of one revision by id, each linked from the revision and, when it names an identity the owner can see
    /// (its own or a shared one), to that identity.
    /// </summary>
    internal const string SaveHypotheses = """
        MATCH (d:IdentityDecision {id: $decisionId, owner_scope: $scope})-[:HAS_IDENTITY_REVISION]->(v:IdentityDecisionRevision {identity_revision: $revision})
        WHERE d.owner_id = $ownerId AND v.owner_id = $ownerId
        UNWIND $rows AS r
        MERGE (h:IdentityHypothesis {id: r.id})
          ON CREATE SET h.owner_id = $ownerId, h.owner_scope = $scope, h.created_at = datetime(r.createdAt)
        WITH v, h, r WHERE h.owner_id = $ownerId AND h.owner_scope = $scope
        SET h += r.props
        MERGE (v)-[:HAS_HYPOTHESIS]->(h)
        WITH h, r
        CALL (h, r) {
          MATCH (e:Entity {id: r.candidateId}) WHERE e.owner_id = $ownerId OR e.owner_id IS NULL
          MERGE (h)-[:HYPOTHESIS_OF]->(e)
        }
        RETURN count(h) AS written
        """;

    /// <summary>The candidates of one revision of a decision, best rank first.</summary>
    internal const string HypothesesOfRevision = """
        MATCH (h:IdentityHypothesis {owner_scope: $scope, decision_id: $decisionId, identity_revision: $revision})
        RETURN h AS node
        ORDER BY h.rank, h.id
        """;

    /// <summary>
    /// Writes closure premises by id, only between two facts of the owner. The closed fact links to it (<c>CLOSED_ON</c>) and it links
    /// to the closing fact (<c>CLOSED_BY</c>) and to each decision a side relied on (<c>RELIED_ON</c>).
    /// </summary>
    internal const string SaveClosurePremises = """
        UNWIND $rows AS r
        MATCH (closed:Fact {id: r.closedFactId}) WHERE closed.owner_id = $ownerId
        MATCH (closing:Fact {id: r.closingFactId}) WHERE closing.owner_id = $ownerId
        MERGE (p:ClosurePremise {id: r.id})
          ON CREATE SET p.owner_id = $ownerId, p.owner_scope = $scope, p.created_at = datetime(r.createdAt)
        WITH p, r, closed, closing WHERE p.owner_id = $ownerId AND p.owner_scope = $scope
        SET p += r.props,
            p.prior_valid_until = CASE WHEN r.priorValidUntil IS NULL THEN null ELSE datetime(r.priorValidUntil) END,
            p.prior_valid_until_recorded_at = CASE WHEN r.priorRecordedAt IS NULL THEN null ELSE datetime(r.priorRecordedAt) END,
            p.reopened_at = CASE WHEN r.reopenedAt IS NULL THEN null ELSE datetime(r.reopenedAt) END
        MERGE (closed)-[:CLOSED_ON]->(p)
        MERGE (p)-[:CLOSED_BY]->(closing)
        WITH p, r
        CALL (p, r) {
          UNWIND r.relied AS x
          MATCH (d:IdentityDecision {id: x.decisionId, owner_scope: $scope})
          MERGE (p)-[e:RELIED_ON {side: x.side}]->(d)
          SET e.identity_revision = x.revision
        }
        RETURN count(p) AS written
        """;

    /// <summary>The premise a closed fact stands on, with the decisions each side relied on.</summary>
    internal const string PremiseOfClosedFact = """
        MATCH (:Fact {id: $closedFactId})-[:CLOSED_ON]->(p:ClosurePremise {owner_scope: $scope})
        RETURN p AS node,
               [(p)-[e:RELIED_ON]->(d:IdentityDecision) | {side: e.side, decisionId: d.id, revision: e.identity_revision}] AS relied
        ORDER BY p.id
        """;
}
