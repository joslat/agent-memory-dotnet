namespace AgentMemory.Neo4j.Queries;

/// <summary>
/// The identity contract check's reads (<c>IIdentityContractCheck</c>): each one statement, read-only, counts only. A fact's
/// "named subject" is one whose subject text is non-empty, is not "user", does not contain "user's" and starts with an upper
/// case letter. Nothing here reads a property or label that a store written today lacks in a way that fails: a missing
/// <c>proof_class</c>, a missing <c>ClosurePremise</c> or a missing <c>IdentityMention</c> is what the check counts.
/// </summary>
internal static class IdentityContractQueries
{
    /// <summary>The named-subject test, for a fact bound to <c>f</c>.</summary>
    private const string NamedSubject = """
        f.subject IS NOT NULL AND trim(f.subject) <> '' AND toLower(trim(f.subject)) <> 'user'
          AND NOT toLower(f.subject) CONTAINS "user's"
          AND left(trim(f.subject), 1) = toUpper(left(trim(f.subject), 1))
          AND left(trim(f.subject), 1) <> toLower(left(trim(f.subject), 1))
        """;

    /// <summary>
    /// I1, the part countable today: named-subject facts, and those whose subject text is in none of their source messages'
    /// content (a fact with no stored source message is one of them).
    /// </summary>
    internal const string SubjectNotSaid = $$"""
        MATCH (f:Fact)
        WHERE ($ownerId IS NULL OR f.owner_id = $ownerId) AND {{NamedSubject}}
        CALL (f) {
          OPTIONAL MATCH (m:Message) WHERE m.id IN coalesce(f.source_message_ids, [])
          WITH collect(m.content) AS contents
          RETURN any(c IN contents WHERE c IS NOT NULL AND c CONTAINS trim(f.subject)) AS said
        }
        RETURN count(f) AS named, count(CASE WHEN said THEN null ELSE 1 END) AS violations
        """;

    /// <summary>
    /// I1, the part the mention records make countable: the owner's mentions, those whose said form was located, and those among
    /// them whose <c>said</c> is not the exact characters of their message at their offsets (a located mention with no message or no
    /// offsets is one of them). Offsets are counted as the store counts characters, so a message with characters outside the basic
    /// plane may be counted as a violation of an exact mention.
    /// </summary>
    internal const string MentionsNotSaid = """
        MATCH (x:IdentityMention)
        WHERE $ownerId IS NULL OR x.owner_id = $ownerId
        CALL (x) {
          OPTIONAL MATCH (x)-[:MENTION_IN]->(m:Message)
          RETURN head(collect(m.content)) AS content
        }
        RETURN count(x) AS mentions,
               count(CASE WHEN x.said_located = true THEN 1 END) AS located,
               count(CASE WHEN x.said_located = true AND (content IS NULL OR x.quote_start IS NULL OR x.quote_end IS NULL
                 OR substring(content, x.quote_start, x.quote_end - x.quote_start) <> x.said) THEN 1 END) AS violations
        """;

    /// <summary>I2: identity decisions, and those without a proof class (<c>proved</c>, <c>presumed</c> or <c>open</c>).</summary>
    internal const string DecisionsWithoutProofClass = """
        MATCH (d:IdentityDecision)
        WHERE $ownerId IS NULL OR d.owner_id = $ownerId
        RETURN count(d) AS total,
               count(CASE WHEN d.proof_class IS NULL OR NOT d.proof_class IN ['proved', 'presumed', 'open'] THEN 1 END) AS violations
        """;

    /// <summary>
    /// I4, the decisions part (design 53, section 6.1): revisions that carry an authority rank (proof records on), and those whose rank is
    /// lower than the rank of an earlier revision of the same decision: a lower rank that replaced a higher one.
    /// </summary>
    internal const string LowerRankAfterHigher = """
        MATCH (d:IdentityDecision)-[:HAS_IDENTITY_REVISION]->(v:IdentityDecisionRevision)
        WHERE ($ownerId IS NULL OR d.owner_id = $ownerId) AND v.authority_rank IS NOT NULL
        OPTIONAL MATCH (d)-[:HAS_IDENTITY_REVISION]->(u:IdentityDecisionRevision)
        WHERE u.identity_revision < v.identity_revision AND u.authority_rank > v.authority_rank
        WITH v, count(u) AS higherBefore
        RETURN count(v) AS ranked, count(CASE WHEN higherBefore > 0 THEN 1 END) AS violations
        """;

    /// <summary>I3: closed (invalidated) facts, and those with no closure premise.</summary>
    internal const string ClosesWithoutPremise = """
        MATCH (f:Fact)
        WHERE ($ownerId IS NULL OR f.owner_id = $ownerId) AND f.invalidated_at IS NOT NULL
        RETURN count(f) AS closed,
               count(CASE WHEN NOT EXISTS { (f)-[:CLOSED_ON]->(:ClosurePremise) } THEN 1 END) AS violations
        """;

    /// <summary>
    /// I5: named-subject facts, split into bound (a binding of role Subject), held (not bound, and an unresolved-mention record
    /// sits in one of the fact's source messages whose said text starts with the subject's first word, any case) and neither.
    /// </summary>
    internal const string SubjectsBoundOrHeld = $$"""
        MATCH (f:Fact)
        WHERE ($ownerId IS NULL OR f.owner_id = $ownerId) AND {{NamedSubject}}
        WITH f, toLower(head(split(trim(f.subject), ' '))) AS word,
             EXISTS { (f)-[:HAS_IDENTITY_BINDING]->(b:IdentityFactBinding) WHERE b.identity_fact_role = 'Subject' } AS bound
        CALL (f, word, bound) {
          OPTIONAL MATCH (u:UnresolvedMention)
          WHERE NOT bound AND coalesce(u.owner_id, '') = coalesce(f.owner_id, '')
            AND any(s IN coalesce(u.identity_source_ids, []) WHERE s IN coalesce(f.source_message_ids, []))
            AND toLower(head(split(trim(coalesce(u.said, '')), ' '))) = word
          RETURN count(u) > 0 AS held
        }
        RETURN count(f) AS named,
               count(CASE WHEN bound THEN 1 END) AS bound,
               count(CASE WHEN NOT bound AND held THEN 1 END) AS held,
               count(CASE WHEN NOT bound AND NOT held THEN 1 END) AS neither
        """;
}
