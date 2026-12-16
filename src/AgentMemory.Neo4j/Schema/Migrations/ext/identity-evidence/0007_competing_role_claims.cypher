// Competing role claims carry the original role fact and the later source message on the observation.
CREATE INDEX identity_role_claim_fact IF NOT EXISTS
FOR (o:IdentityRelationshipObservation) ON (o.owner_id, o.identity_role_fact_id);
CREATE INDEX identity_role_claim_root IF NOT EXISTS
FOR (o:IdentityRelationshipObservation) ON (o.owner_id, o.identity_role_root_id);
