// Index the original receipt by its later turn even after the message or activity is removed.
CREATE INDEX identity_repeated_role_root IF NOT EXISTS
FOR (v:IdentityDecisionRevision) ON (v.owner_id, v.identity_reassertion_root_id);

// Text matching only locates candidate receipts. Readers validate the typed receipt and root.
MATCH (v:IdentityDecisionRevision {identity_revision: 1})<-[:HAS_IDENTITY_REVISION]-(d:IdentityDecision)
      <-[:DECIDED_BY]-(b:IdentityFactBinding {identity_fact_role: 'Subject'})
WHERE v.identity_reassertion_root_id IS NULL
  AND v.owner_scope = 'owned:' + v.owner_id
  AND d.owner_id = v.owner_id AND d.owner_scope = v.owner_scope
  AND b.owner_id = v.owner_id AND b.owner_scope = v.owner_scope
  AND b.identity_decision_id = d.id
  AND COUNT { ()-[:HAS_IDENTITY_REVISION]->(v) } = 1
  AND v.identity_record_json CONTAINS 'repeatedRole'
WITH v, collect(DISTINCT CASE WHEN b.identity_source_ids IS :: LIST<STRING>
                             THEN coalesce(b.identity_source_ids, []) ELSE [] END) AS sourceSets
WHERE size(sourceSets) = 1 AND size(sourceSets[0]) = 1
  AND trim(sourceSets[0][0]) <> ''
SET v.identity_reassertion_root_id = coalesce(v.identity_reassertion_root_id, sourceSets[0][0]);
