# agentmemory-mds

This read-only adapter maps an authenticated MDS owner to an explicitly configured native owner. Supply a native JSON configuration through `AGENTMEMORY_CONFIG_JSON`. Use `profile: read_only`, `owner: {"mode":"per_request"}`, a Neo4j store, and an embedding endpoint. See the [native contract](../../native/CONTRACT.md).

Install this directory alongside a compatible development wheel of `speech-mds` and run `speech-mds providers add --installed agentmemory-mds --settings owners.json`. The settings file contains an `owners` array of objects with `tenant`, `issuer`, `subject` and `native_id` strings. Repeated native or MDS owners are rejected. Configure the deployment for private scope and install the trusted authentication middleware for both transports. Restart the server after configuration.

A guest has no personal native lookup. Set the deployment's `prepare_timeout_ms` to a measured budget for its embedding and database services. A missed deadline falls back to ordinary speech. Diagnostics for successful configuration establish settings validity; opening the running provider additionally checks native capabilities. Credentials stay in the deployment environment.
