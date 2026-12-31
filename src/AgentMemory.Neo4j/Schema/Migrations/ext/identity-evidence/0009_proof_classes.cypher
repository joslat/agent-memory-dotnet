// B-SCHEMA-1: the identity proof schema (opt-in, nothing writes these labels or properties until its switch is on). New labels and
// new properties only, so no existing node, edge or property changes, and nothing is backfilled.
//   IdentityMention     the said form of a person's name, one per place it is said (id: hash of scope, message, quote span, said form)
//   IdentityHypothesis  one per candidate considered in one decision revision, plus one for "a new person"
//   IdentityDescriptor  the describing words kept per identity (constraint and indexes only, written by a later unit)
//   ClosurePremise      what a closed fact relied on, with what the close overwrote
//   IdentityDecision    gains said_canonical (and proof_class and the other decision properties, written when their switch is on)
CREATE CONSTRAINT identity_mention_id IF NOT EXISTS FOR (m:IdentityMention) REQUIRE m.id IS UNIQUE;
CREATE INDEX identity_mention_said IF NOT EXISTS FOR (m:IdentityMention) ON (m.owner_scope, m.said_canonical);
CREATE INDEX identity_mention_message IF NOT EXISTS FOR (m:IdentityMention) ON (m.owner_scope, m.message_id);
CREATE INDEX identity_mention_session IF NOT EXISTS FOR (m:IdentityMention) ON (m.owner_scope, m.session_id);
CREATE CONSTRAINT identity_hypothesis_id IF NOT EXISTS FOR (h:IdentityHypothesis) REQUIRE h.id IS UNIQUE;
CREATE INDEX identity_hypothesis_decision IF NOT EXISTS FOR (h:IdentityHypothesis) ON (h.owner_scope, h.decision_id);
CREATE CONSTRAINT identity_descriptor_id IF NOT EXISTS FOR (d:IdentityDescriptor) REQUIRE d.id IS UNIQUE;
CREATE INDEX identity_descriptor_entity IF NOT EXISTS FOR (d:IdentityDescriptor) ON (d.owner_scope, d.entity_id);
CREATE CONSTRAINT closure_premise_id IF NOT EXISTS FOR (p:ClosurePremise) REQUIRE p.id IS UNIQUE;
CREATE INDEX closure_premise_closed IF NOT EXISTS FOR (p:ClosurePremise) ON (p.owner_scope, p.closed_fact_id);
CREATE INDEX identity_decision_said IF NOT EXISTS FOR (d:IdentityDecision) ON (d.owner_scope, d.said_canonical);
