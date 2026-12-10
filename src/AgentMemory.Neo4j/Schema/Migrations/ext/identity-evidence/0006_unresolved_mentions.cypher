// R9-RECORD: the unresolved-mention records (LlmExtractionOptions.MemoryWriterUnresolvedMentions, opt-in): a mention no kept
// identity path confirmed, with the owner's entities it fits. One record per message and canonical words, so its id is
// unique, and the owner's records are read by their canonical words. Empty until the option writes one: no backfill.
CREATE CONSTRAINT unresolved_mention_id IF NOT EXISTS FOR (u:UnresolvedMention) REQUIRE u.id IS UNIQUE;
CREATE INDEX unresolved_mention_owner IF NOT EXISTS FOR (u:UnresolvedMention) ON (u.owner_scope, u.said_canonical);
