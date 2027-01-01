namespace AgentMemory.Neo4j.Schema.Extensions;

/// <summary>Explicit host evidence and decision-owned reversible fact-role support.</summary>
internal sealed class IdentityEvidenceSchemaExtension : ISchemaExtension
{
    internal const string ExtensionId = "identity-evidence";
    public string Id => ExtensionId;
    public int Version => 9;
    public IReadOnlyDictionary<string, IReadOnlySet<string>> DeclaredProperties { get; } =
        new Dictionary<string, IReadOnlySet<string>>(StringComparer.Ordinal)
        {
            ["Entity"] = new HashSet<string>(["identity_evidence_version", "identity_calendar_key", "identity_observation_key", "identity_surfaces"], StringComparer.Ordinal),
            // AREAS-P1-FILE: a fact's name filings (IdentityResolutionOptions.FileFactsByNameWord), the ids of the decisions it is
            // filed under, apart from its bindings. A property, no index: read by the owner export and the scorer only.
            ["Fact"] = new HashSet<string>(["identity_name_filings"], StringComparer.Ordinal),
            ["IdentityEvidenceAssertion"] = new HashSet<string>(["id", "owner_id", "assertion_kind", "namespace", "authority", "source_id", "owner_scope",
                "payload", "lookup_key", "surface", "subject_kind", "calendar_key", "created_at"], StringComparer.Ordinal),
            ["IdentityDecision"] = new HashSet<string>(["id", "owner_id", "owner_scope", "identity_observation_key", "identity_record_json", "identity_target_snapshot",
                "identity_revision", "identity_lock_version", "created_at",
                // Version 9 (B-SCHEMA-1, opt-in): the decision's proof class and who decided, written when their switch is on.
                "proof_class", "outcome", "proof_basis", "decider_kind", "decider_name", "authority_rank", "chosen_entity_id", "chosen_score", "estimate", "margin",
                "score_profile", "widened_to", "would_change", "candidates_truncated", "said_canonical", "decided_at"], StringComparer.Ordinal),
            ["IdentityDecisionRevision"] = new HashSet<string>(["id", "owner_id", "owner_scope", "identity_record_json", "identity_revision",
                "identity_reassertion_root_id", "created_at",
                "proof_class", "outcome", "proof_basis", "decider_kind", "decider_name", "authority_rank", "chosen_entity_id", "chosen_score", "estimate", "margin",
                "score_profile", "widened_to", "would_change", "candidates_truncated", "said_canonical", "decided_at", "trigger", "trigger_ref"], StringComparer.Ordinal),
            ["IdentityFactBinding"] = new HashSet<string>(["id", "owner_id", "owner_scope", "identity_decision_id", "identity_fact_role", "identity_observed_surface",
                "identity_source_ids", "created_at"], StringComparer.Ordinal),
            ["IdentityRelationshipObservation"] = new HashSet<string>(["id", "owner_id", "owner_scope", "identity_record_json",
                "identity_source_ids", "identity_source_decision_id", "identity_target_decision_id", "identity_role_fact_id", "identity_role_root_id",
                "identity_lock_version", "created_at", "valid_until", "relation_type", "confidence", "description", "attributes"], StringComparer.Ordinal),
            ["IdentityEvidenceScopeLock"] = new HashSet<string>(["owner_scope", "owner_id", "identity_lock_version"], StringComparer.Ordinal),
            // R9-RECORD (version 6): unresolved-mention records, written only by LlmExtractionOptions.MemoryWriterUnresolvedMentions.
            ["UnresolvedMention"] = new HashSet<string>(["id", "owner_id", "owner_scope", "said", "said_canonical", "said_type", "quote_start", "quote_end",
                "said_at", "created_at", "identity_source_ids", "identity_candidate_ids", "identity_pointer_id", "origin", "refusal_code"], StringComparer.Ordinal),
            // Version 9 (B-SCHEMA-1): the said form of each mention, the candidates of a decision revision, the descriptors of an
            // identity (written by a later unit) and what a close relied on. All opt-in: empty until their switch is on.
            ["IdentityMention"] = new HashSet<string>(["id", "owner_id", "owner_scope", "message_id", "session_id", "said", "said_canonical", "said_form",
                "quote_start", "quote_end", "said_located", "written", "written_differs", "speaker_role", "descriptor", "descriptor_kind",
                "descriptor_start", "descriptor_end", "descriptor_message_id", "said_at", "created_at"], StringComparer.Ordinal),
            ["IdentityHypothesis"] = new HashSet<string>(["id", "owner_id", "owner_scope", "decision_id", "identity_revision", "kind", "candidate_entity_id",
                "rank", "score", "estimate", "chosen", "eligible", "ineligible_reason", "f_name_form", "f_name_holders", "f_writer_offered", "f_turn_gap",
                "f_in_session", "f_sessions_since", "f_descriptor", "f_descriptor_sim", "f_co_mentions", "f_fact_fit", "f_relation_cue", "f_keys", "f_fuzzy",
                "f_semantic", "f_model_pick", "created_at"], StringComparer.Ordinal),
            ["IdentityDescriptor"] = new HashSet<string>(["id", "owner_id", "owner_scope", "entity_id", "text", "canonical", "kind", "embedding",
                "support_class", "count", "first_said_at", "last_said_at"], StringComparer.Ordinal),
            ["ClosurePremise"] = new HashSet<string>(["id", "owner_id", "owner_scope", "closed_fact_id", "closing_fact_id", "kind", "state", "source",
                "closed_decision_id", "closed_decision_revision", "closing_decision_id", "closing_decision_revision", "closed_class", "closing_class",
                "same_identity", "judge_confidence", "prior_valid_until", "prior_valid_until_precision", "prior_valid_until_recorded_at",
                "prior_invalidated_reason", "prior_period_key", "prior_invalidated_at", "prior_confidence", "created_at", "reopened_at", "reopened_by",
                // F04 REOPEN (IdentityReviewRequest.ReopenRelyingCloses, opt-in): written only by a review that reopens a close.
                "reopened_operation_id", "reopened_note"], StringComparer.Ordinal)
        };
    public IReadOnlySet<string> DeclaredLabels { get; } = new HashSet<string>(
        ["IdentityEvidenceAssertion", "IdentityDecision", "IdentityDecisionRevision", "IdentityFactBinding", "IdentityEvidenceScopeLock", "IdentityRelationshipObservation",
            "UnresolvedMention", "IdentityMention", "IdentityHypothesis", "IdentityDescriptor", "ClosurePremise"], StringComparer.Ordinal);
    // POSSIBLY_REPLACED_BY (B-FILE-3, ExtractionOptions.ClassAwareClose): a held close, from the fact that stays live to the fact that
    // would have closed it. An edge between two facts: no migration, no constraint.
    public IReadOnlySet<string> DeclaredRelationshipTypes { get; } = new HashSet<string>(
        ["HAS_IDENTITY_EVIDENCE", "HAS_IDENTITY_BINDING", "DECIDED_BY", "RESOLVES_TO", "HAS_IDENTITY_REVISION", "POSSIBLE_SAME_AS", "SOURCE_IDENTITY", "TARGET_IDENTITY",
            "HAS_UNRESOLVED_MENTION", "MENTION_IN", "MENTION_DECIDED_BY", "HELD_AS", "SAID_END", "HAS_HYPOTHESIS", "HYPOTHESIS_OF", "CLOSED_ON", "CLOSED_BY", "RELIED_ON",
            "POSSIBLY_REPLACED_BY"], StringComparer.Ordinal);
    public IReadOnlyList<string> MigrationScripts { get; } = ["0001_identity_evidence.cypher", "0002_identity_decisions.cypher", "0003_identity_owner_stamps.cypher", "0004_identity_relationship_observations.cypher", "0005_person_surfaces.cypher",
        "0006_unresolved_mentions.cypher", "0007_competing_role_claims.cypher", "0008_repeated_role_receipts.cypher", "0009_proof_classes.cypher"];
    public IReadOnlySet<string> BaseResidentMigrations { get; } = new HashSet<string>(StringComparer.Ordinal);
    public SchemaParityDelta ParityDelta { get; } = SchemaParityDelta.Create(
        addNetOnlyLabels: ["IdentityEvidenceAssertion", "IdentityDecision", "IdentityDecisionRevision", "IdentityFactBinding", "IdentityEvidenceScopeLock", "IdentityRelationshipObservation",
            "UnresolvedMention", "IdentityMention", "IdentityHypothesis", "IdentityDescriptor", "ClosurePremise"],
        addNetOnlyRelationshipTypes: ["HAS_IDENTITY_EVIDENCE", "HAS_IDENTITY_BINDING", "DECIDED_BY", "RESOLVES_TO", "HAS_IDENTITY_REVISION", "POSSIBLE_SAME_AS", "SOURCE_IDENTITY", "TARGET_IDENTITY",
            "HAS_UNRESOLVED_MENTION", "MENTION_IN", "MENTION_DECIDED_BY", "HELD_AS", "SAID_END", "HAS_HYPOTHESIS", "HYPOTHESIS_OF", "CLOSED_ON", "CLOSED_BY", "RELIED_ON",
            "POSSIBLY_REPLACED_BY"],
        addNetSupersetProperties: ["identity_evidence_version", "identity_calendar_key", "identity_surfaces", "assertion_kind", "namespace", "authority", "source_id", "owner_scope",
            "payload", "lookup_key", "surface", "subject_kind", "calendar_key", "identity_observation_key", "identity_record_json", "identity_target_snapshot",
            "identity_revision", "identity_lock_version", "identity_decision_id", "identity_fact_role", "identity_observed_surface", "identity_source_ids", "identity_source_decision_id", "identity_target_decision_id",
            "said", "said_canonical", "said_type", "quote_start", "quote_end", "said_at", "identity_candidate_ids", "identity_pointer_id", "origin", "refusal_code",
            "identity_name_filings", "identity_role_fact_id", "identity_role_root_id", "identity_reassertion_root_id",
            "proof_class", "outcome", "proof_basis", "decider_kind", "decider_name", "authority_rank", "chosen_entity_id", "chosen_score", "estimate", "margin",
            "score_profile", "widened_to", "would_change", "candidates_truncated", "decided_at", "trigger", "trigger_ref",
            "message_id", "said_form", "said_located", "written", "written_differs", "speaker_role", "descriptor", "descriptor_kind", "descriptor_start",
            "descriptor_end", "descriptor_message_id", "decision_id", "kind", "candidate_entity_id", "rank", "score", "chosen", "eligible", "ineligible_reason",
            "f_name_form", "f_name_holders", "f_writer_offered", "f_turn_gap", "f_in_session", "f_sessions_since", "f_descriptor", "f_descriptor_sim",
            "f_co_mentions", "f_fact_fit", "f_relation_cue", "f_keys", "f_fuzzy", "f_semantic", "f_model_pick", "entity_id", "text", "canonical", "embedding",
            "support_class", "count", "first_said_at", "last_said_at", "closed_fact_id", "closing_fact_id", "state", "closed_decision_id",
            "closed_decision_revision", "closing_decision_id", "closing_decision_revision", "closed_class", "closing_class", "same_identity", "judge_confidence",
            "prior_valid_until", "prior_valid_until_precision", "prior_valid_until_recorded_at", "prior_invalidated_reason", "prior_period_key", "prior_invalidated_at", "prior_confidence", "reopened_at",
            "reopened_by", "reopened_operation_id", "reopened_note"]);
    public IReadOnlySet<string> DependsOn { get; } = new HashSet<string>(StringComparer.Ordinal);
    public TckProfileDescriptor TckProfile => TckProfileDescriptor.None;
}
