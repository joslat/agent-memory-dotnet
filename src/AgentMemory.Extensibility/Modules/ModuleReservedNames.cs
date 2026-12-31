// SPDX-License-Identifier: Apache-2.0
using System.Collections.Frozen;

namespace AgentMemory.Extensibility.Modules;

// Pinned against core constants and built-in declarations by the SDK tests; no storage dependency.
internal static class ModuleReservedNames
{
    internal static readonly FrozenSet<string> Labels = new[]
    {
        "Conversation", "Message", "Entity", "Fact", "Preference", "ReasoningTrace", "ReasoningStep",
        "ToolCall", "Tool", "Extractor", "ConsolidationRun", "MemoryReadAudit", "Schema", "User",
        "Migration", "ModuleMigration", "ModuleKey", "PackLocalMount", "PackLocalChange", "PackLocalRevision", "PackLocalGate",
        "IdentityEvidenceAssertion", "IdentityDecision", "IdentityDecisionRevision",
        "IdentityFactBinding", "IdentityEvidenceScopeLock", "IdentityRelationshipObservation", "UnresolvedMention",
        "IdentityMention", "IdentityHypothesis", "IdentityDescriptor", "ClosurePremise"
    }.ToFrozenSet(StringComparer.Ordinal);

    internal static readonly FrozenSet<string> Relationships = new[]
    {
        "HAS_MESSAGE", "FIRST_MESSAGE", "NEXT_MESSAGE", "EXTRACTED_FROM", "MENTIONS", "SAME_AS",
        "SUPERSEDED_BY", "RELATED_TO", "ABOUT", "HAS_STEP", "USES_TOOL", "INSTANCE_OF", "TOUCHED",
        "HAS_TRACE", "INITIATED_BY", "TRIGGERED_BY", "EXTRACTED_BY", "HAS_FACT", "HAS_PREFERENCE",
        "IN_SESSION", "DERIVED_FROM",
        "HAS_IDENTITY_EVIDENCE", "HAS_IDENTITY_BINDING", "DECIDED_BY", "RESOLVES_TO",
        "HAS_IDENTITY_REVISION", "POSSIBLE_SAME_AS", "SOURCE_IDENTITY", "TARGET_IDENTITY", "HAS_UNRESOLVED_MENTION",
        "MENTION_IN", "MENTION_DECIDED_BY", "HELD_AS", "SAID_END", "HAS_HYPOTHESIS", "HYPOTHESIS_OF", "CLOSED_ON", "CLOSED_BY", "RELIED_ON"
    }.ToFrozenSet(StringComparer.Ordinal);

    internal static readonly FrozenSet<string> Properties = new[]
    {
        "id", "key", "key_id", "owner_id", "created_at", "invalidated_at", "superseded_by",
        "valid_from", "valid_to", "expires_at", "review_by", "confidence_micro",
        "source_session_id", "source_message_ids", "source_excerpt",
        "source_pack", "source_pack_version", "source_pack_digest", "source_pack_file", "source_pack_line",
        "source_carrier", "source_carrier_version", "source_carrier_digest", "source_carrier_signer", "source_policy", "source_pack_transferred_from",
        "identity_evidence_version", "identity_calendar_key", "identity_observation_key", "identity_surfaces"
    }.ToFrozenSet(StringComparer.Ordinal);

    // Base/bootstrap, all built-in migration objects, upstream snapshot and module bookkeeping.
    internal static readonly FrozenSet<string> SchemaObjects = new[]
    {
        "closure_premise_closed",
        "closure_premise_id",
        "consolidation_run_id",
        "consolidation_run_kind_idx",
        "conversation_archived_idx",
        "conversation_id",
        "conversation_session_idx",
        "entity_canonical_idx",
        "entity_created_at_idx",
        "entity_embedding_idx",
        "entity_embedding_owner_idx",
        "entity_id",
        "entity_location_idx",
        "entity_name",
        "entity_name_idx",
        "entity_owner_idx",
        "entity_owner_key_idx",
        "entity_owner_key_type",
        "entity_owner_type",
        "entity_type_idx",
        "extractor_name",
        "fact_category",
        "fact_content",
        "fact_created_at_idx",
        "fact_derivation_key_idx",
        "fact_embedding_idx",
        "fact_embedding_owner_idx",
        "fact_id",
        "fact_invalidated_at_idx",
        "fact_kind_idx",
        "fact_merge_key_idx",
        "fact_owner_idx",
        "fact_owner_key_idx",
        "fact_predicate_key_idx",
        "fact_valid_from_idx",
        "fact_valid_until_idx",
        "identity_binding_decision",
        "identity_binding_id",
        "identity_calendar_key",
        "identity_decision_id",
        "identity_decision_observation",
        "identity_decision_said",
        "identity_descriptor_entity",
        "identity_descriptor_id",
        "identity_evidence_id",
        "identity_evidence_lookup",
        "identity_evidence_surface",
        "identity_hypothesis_decision",
        "identity_hypothesis_id",
        "identity_mention_id",
        "identity_mention_message",
        "identity_mention_said",
        "identity_mention_session",
        "identity_revision_id",
        "identity_relationship_observation_id",
        "identity_relationship_observation_owner",
        "identity_relationship_legacy_id",
        "identity_repeated_role_root",
        "identity_role_claim_fact",
        "identity_role_claim_root",
        "identity_scope_lock",
        "memory_read_audit_id",
        "memory_read_audit_kind_idx",
        "memory_read_audit_memory_id_idx",
        "message_content",
        "message_embedding_idx",
        "message_extraction_deferred_idx",
        "message_id",
        "message_role_idx",
        "message_session_idx",
        "message_session_timestamp_idx",
        "message_timestamp_idx",
        "migration_version",
        "module_key_id",
        "pack_local_mount_id", "pack_local_change_id", "pack_local_change_scope",
        "pack_local_revision_id", "pack_local_revision_scope", "pack_local_gate_id",
        "module_migration_key",
        "preference_category_idx",
        "preference_created_at_idx",
        "preference_embedding_idx",
        "preference_id",
        "preference_invalidated_at_idx",
        "preference_owner_idx",
        "reasoning_step_embedding_idx",
        "reasoning_step_id",
        "reasoning_step_timestamp",
        "reasoning_trace_id",
        "rel_owner_idx",
        "schema_id_idx",
        "schema_name_idx",
        "schema_version_idx",
        "step_embedding_idx",
        "task_embedding_idx",
        "tool_call_id",
        "tool_call_status_idx",
        "tool_name",
        "trace_error_kind_idx",
        "trace_kind_idx",
        "trace_owner_idx",
        "trace_session_idx",
        "trace_success_idx",
        "unresolved_mention_id",
        "unresolved_mention_owner",
        "user_identifier",
    }.ToFrozenSet(StringComparer.Ordinal);

}
