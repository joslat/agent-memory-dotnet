namespace AgentMemory.Cli;

/// <summary>
/// Parsed command-line invocation: the first bare token is the command; <c>--key value</c>,
/// <c>--key=value</c>, and bare <c>--flag</c> become options. Parsed independently of the host's
/// configuration so a bare command token (e.g. <c>migrate</c>) never trips the config command-line provider.
/// </summary>
public sealed class CliArgs
{
    public string? Command { get; }
    public string? Subcommand => Positionals.FirstOrDefault();
    public IReadOnlyList<string> Positionals { get; }
    public IReadOnlyDictionary<string, string?> Options { get; }

    private CliArgs(
        string? command,
        IReadOnlyList<string> positionals,
        IReadOnlyDictionary<string, string?> options)
    {
        Command = command;
        Positionals = positionals;
        Options = options;
    }

    /// <summary>True if the flag was present (with or without a value).</summary>
    public bool HasFlag(string name) => Options.ContainsKey(name);

    /// <summary>The option's value, or null if absent / value-less.</summary>
    public string? Get(string name) => Options.TryGetValue(name, out var v) ? v : null;

    public static CliArgs Parse(string[] args)
    {
        string? command = null;
        var positionals = new List<string>();
        var options = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);

        for (var i = 0; i < args.Length; i++)
        {
            var token = args[i];
            if (token.StartsWith("--", StringComparison.Ordinal))
            {
                var body = token[2..];
                var eq = body.IndexOf('=');
                if (eq >= 0)
                {
                    options[body[..eq]] = body[(eq + 1)..];
                }
                // The next token is this option's VALUE unless it is itself a long option ("--..."). Only
                // "--" is treated as a separate option, NOT any "-", so a dash-leading value like
                // `--owner -42` or `--password -s3cret` is consumed correctly. (Treating any "-" as a new
                // option silently dropped such values — e.g. `--owner -42` became a null owner, widening a
                // scoped destructive prune to ALL owners.)
                else if (i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal))
                {
                    options[body] = args[++i];
                }
                else
                {
                    options[body] = null; // bare flag
                }
            }
            else
            {
                if (command is null)
                    command = token;
                else
                    positionals.Add(token);
            }
        }

        return new CliArgs(command, positionals, options);
    }
}

/// <summary>Usage text for the CLI.</summary>
public static class CliHelp
{
    public static void Print(TextWriter output)
    {
        output.WriteLine("""
            agentmemory — operational CLI for AgentMemory for .NET

            USAGE:
              agentmemory <command> [options]

            COMMANDS:
              migrate                Apply pending Cypher migrations. Base only, unless --extensions
                                     names schema extensions — see SCHEMA EXTENSIONS below.
              modules plan|apply --profile <path> [--store <alias>] [--actor <name>]
                                     Experimental module migrations for neo4j-direct. Plan only reads;
                                     apply requires an actor. Sources are inspected without loading code.
                                     --host-features History,Reminders declares target requirements,
                                     not a probe of host availability. JSON report; exit 2 on refusal.
                                     Connection options below select this one store's database.
              packs keygen --private <file> --public <file>
              packs public-key --key <private key file> --out <file>
              packs sign <folder> --key <private key file> [--id <id> --version <v>]
              packs verify <folder> [--developer-key <file>[,<file>]] [--pin <digest>]
                                     Experimental. Sign a bundle (a files list with every file's sha256 and an
                                     ECDSA P-256 signature) and verify it as a host does. Offline; exit 2 on refusal.
              bootstrap              Create schema constraints and indexes.
              schema-check           Verify the LIVE database has every constraint/index the bootstrap
                                     creates (runtime conformance). Exit 1 listing any missing objects.
              consolidate [--apply]  Run the memory-hygiene pass (dry-run unless --apply).
                [--close-generic-entities] [--close-unsaid-preferences] [--owner <id>] [--approve <id,id,...>]
                                     Dreaming (experimental, off by default): close generic entities a
                                     live fact names, and preferences their message never said (asks
                                     the chat model); a dry run lists each proposal, --approve applies
                                     only the listed ones.
              retrim [--apply]       Repair facts whose predicate repeats their object ("is a chef | chef"), stored
                                     before write-time trimming (dry-run unless --apply).
              conflicts              Detect fact contradictions (detect-only).
              invalidate --type <fact|entity|preference> --id <id> [--owner <id>]
                                     Soft-invalidate a node (D5): drops from live recall, kept + as-of-recallable.
              supersede --type <fact|preference> --loser <id> --winner <id> [--owner <id>]
                                     Supersede a loser with a winner (D7): non-destructive, links :SUPERSEDED_BY.
              history [--type <fact|entity|preference>] [--id <id>] [--owner <id>]
                      [--live-only] [--own-only] [--limit <n>] [--as-of <iso-date>]
                                     Read long-term memory lifecycle history, including soft-invalidated
                                     rows, supersession links, valid-time windows, and source messages.
              evaluate [--iterations <n>] [--owner <id>] [--output <path>]
                                     Run deterministic memory-layer quality/performance scenarios and
                                     write a JSON report under artifacts/evaluation by default.
              evaluate --pack <core|file|directory> [--output <path>]
                                     Run validation packs (a schema, conversations with what extraction
                                     yields, expected storage, questions): deterministic, no model.
              evaluate --traversal <fixture> [--rounds <n>] [--warmup <pass|one>] [--output <path>]
                                     The traversal trial: compile each fixture task with its anchors and
                                     with its question alone; report tests and decisions offered, latency.
              codemap scan [--root <repo>] [--scip <index.scip>[,...]] [--output <map.jsonl>]
                                     Read a code map: C# with Roslyn, other languages from SCIP indexes
                                     (offline); report counts.
              codemap import [--root <repo>] [--scip <index.scip>[,...]] [--source git:<sha>]
                                     Write the code map into the store: only what changed since the last.
              codemap pack --root <repo> --id <id> --version <v> --key <private.pem> --out <file.ampack>
                                     Share the code map as a signed snapshot pack (offline).
              codemap import --pack <file.ampack> --trust <trust.json> [--root <repo> [--rebuild-if-stale]]
                                     Import a shared snapshot pack, verified, instead of reading the repo;
                                     with --root, say whether it was built at the repo's commit, and with
                                     --rebuild-if-stale read the repo instead when it was not.
              evaluate --gate <pack id> --repo <repo> --host-key <private.pem> --activations <folder>
                       [--pack <definition.ampack> --trust <trust.json>] [--previous <active.ampack>]
                       [--variant mediocre|weak] [--output <path>]
                                     Trial a pack on this repository's history and sign the decision; with
                                     --pack, the pack as loaded from its verified .ampack; with --previous, an
                                     upgrade compared against the version that passed here, on the same tasks.
              project --pack decisions|architecture|intent|work --root <repo> [--out docs/memory]
                      [--agents AGENTS.md] [--ledger <tasks.json>] [--check] [--force]
                                     Write the pack's records as one Markdown file and an AGENTS.md section,
                                     deterministically; a hand edit is never overwritten without --force;
                                     --check writes nothing and fails when anything is not up to date.
              onboard propose --pack decisions|architecture|intent --root <repo> [--dry-run] [--docs <globs>]
                      [--types T1,T2] [--max-calls 40] [--review <file>] [--raw <folder>]
                                     A model reads the project's documents and proposes records, each with the
                                     lines it quotes (checked) and a confidence, into docs/memory/review as
                                     pending; --dry-run spends nothing and prints what would be sent and its cost.
              onboard list|decide --pack <pack> --root <repo> [--state pending] | --accept k1,k2 | --reject k1
                      [--edit '{"status":"accepted"}'] [--note <text>] [--by <name>]
                                     Read the review set; record a person's decision. Scan, import and project
                                     merge what is accepted; the project's own files win a clash.
              intent scan|import --root <repo> [--source git:<sha>]
                                     Read requirements (EARS), Gherkin features, OpenSLO objectives and
                                     ideas; import writes what changed.
              architecture scan|import --root <repo> [--source git:<sha>]
                                     Read Backstage catalogs, OpenAPI and AsyncAPI documents, SBOMs and
                                     Structurizr workspaces; import writes what changed.
              decisions scan|import --root <repo> [--source git:<sha>]
                                     Read ADRs and Squad's decision log; import writes what changed.
              work scan|import --ledger <tasks.json> | --github-issues <issues.json> [--github-milestones <m.json>]
                    --root <repo> [--source <text>]
                                     Read a task ledger and the repository's commits: work items linked to
                                     the code map files their commits changed (import the code map first).
              owner <export|import|erase> --owner <id> [--file <path>] [--confirm]
                                     An owner's data as a whole: export to a JSON file, import a file under
                                     an owner (fresh ids), or erase everything of theirs (needs --confirm).
              owner backfill-conversations [--apply]
                                     Conversations written before owners were stamped get the one owner their
                                     memories came from; none or several owners are listed. Dry run without
                                     --apply; safe to run again.
              integrity [--owner <id>]
                                     Check the store's integrity rules (no edge across owners, closed facts
                                     have successors, ordered validity windows, sources). Read-only.
              doctor [--owner <id>] [--samples <n>]
                                     The database round trip, what each leg of memory runs at, traps in
                                     this command's configuration, and store health, each with its fix.
                                     Read-only. A host runs IMemoryDoctor to check its own options.
              routing-score --set <file> [--split <dev|heldout|all>] [--policy <today|everything|rules>] [--misses]
                                     Score a routing policy on a frozen routing set: which memory kinds
                                     it reads against the kinds that hold each answer. No store, no model.
              perf [--label <name>] [--scenarios <ids|all>] [--iterations <n>] [--warmup <n>]
                   [--scale <S|M>] [--latency <zero|remote>] [--embedding-dimensions <n>]
                   [--output <dir>] [--quality-gate <true|false>]
                   [--batch-resolution-snapshots <true|false>]
                   [--coalesced-persistence <true|false>] [--db-latency <ms>]
                                     Measure a complete agent TURN: database transactions and queries,
                                     embedding requests, model calls, and per-stage timing. Provisions its own
                                     Neo4j via Testcontainers (Docker required) with deterministic
                                     embeddings and a scripted model, so counters are reproducible.
                                     Quality gate defaults on. Writes a dated run directory under
                                     artifacts/perf by default. --db-latency puts a link proxy between
                                     the product and Neo4j: it counts round trips on the wire
                                     (neo4j.round_trips) and, for a delay above 0, measures every
                                     scenario again with each round trip costing that many ms, to
                                     report the round trips a caller waits for (summary databaseWaiting).
              perf cold [--label <name>] [--scenarios <one-id>] [--samples <n>] [--warmup <n>]
                        [--scale <S|M>] [--latency <zero|remote>]
                                     Run each cold observation in a fresh process, then a separate
                                     warm reference. Reports ordered cold samples, cold median, warm
                                     median, and the cold-penalty ratio. Records exactly which caches
                                     were and were not reset. Default scenario: PERF-R-04; samples: 5.
              perf concurrency [--label <name>] [--levels <1,10,100>] [--pool-size <n>]
                               [--embedding-dimensions <n>] [--output <dir>]
                                     Opt-in concurrent correctness and local saturation characterization.
                                     Proves owner isolation, dedup-on-create, and non-destructive
                                     supersession while reporting request p50/p95/p99, operations/s,
                                     error rate, and transaction-entry-delay estimates. Timings are not
                                     deployment performance. Default fixed product-driver pool: 16.
              perf ledger add --run <dir> --compared-to <seq> --verdict <value>
                              [--ledger <path>]
                                     Append a summary-derived entry with automatic seq assignment.
                                     Verdict: improvement, no-effect, or reverted.
              perf ab --control <spec> --candidate <spec> [--scenarios <ids|all>]
                      [--iterations <n>] [--warmup <n>] [--latency <zero|remote>]
                                     Run counterbalanced control/candidate pairs in one process/database.
                                     Iterations must be a multiple of 6 and at least 12 (default 30).
                                     Specs use `default` or recall assignments such as
                                     `Recall.MaxEntities=2`. Reports exact counter deltas, paired
                                     timing ratios with bootstrap 95% CIs, and quality side by side.
              perf baseline --update --report <summary.json> [--output <path>]
                                     Write deterministic counters and quality to a reviewable baseline.
                                     Default output: eng/perf/baselines/hermetic-S.json.
              perf gate --baseline <path> --report <summary.json>
                        [--allow-counter-change <true|false>]
                        [--counter-change-justification <PR body>]
                                     Fail on a structural counter increase or quality regression.
                                     A counter increase needs both the perf-counter-change label
                                     (passed as allow-counter-change) and a PR-body justification.
              decay [--owner <id>]   Decay-prune memories: soft-invalidate by default (kept + recoverable;
                                     set MemoryDecay:NonDestructive=false to hard-delete). Owner-scoped, or global.
              schema-parity [--upstream-version <v>] [--extensions <id,...>]
                                     Verify the .NET schema is compatible with an embedded upstream
                                     neo4j-agent-memory snapshot (default: newest). No DB needed; exit 1
                                     on a break. CI-friendly self-check. With --extensions, ALSO verifies
                                     under the effective policy those schema extensions compose; base is
                                     checked either way, so an extension cannot hide a base break behind
                                     its own allowlist.
              help                   Show this help.

            CONNECTION (precedence: CLI option > Neo4j:* config > NEO4J_* env > default):
              --uri <bolt-uri>       Default bolt://localhost:7687  (or Neo4j:Uri / NEO4J_URI)
              --user <name>          Default neo4j                  (or Neo4j:Username / NEO4J_USERNAME)
              --password <secret>    Default neo4j                  (or Neo4j:Password / NEO4J_PASSWORD)
              --database <name>      Default neo4j                  (or Neo4j:Database / NEO4J_DATABASE)
              --embedding-dimensions <n>  Default 1536              (or Neo4j:EmbeddingDimensions / NEO4J_EMBEDDING_DIMENSIONS)

            SCHEMA EXTENSIONS (--extensions <id,...>, same precedence as above via
            Neo4j:Extensions / NEO4J_EXTENSIONS):
              A schema extension is an additive, named schema module. Its DDL lives in
              ext/<id>/000N scripts that `migrate` applies ONLY when the extension is
              activated — so activating one in application code is not enough: SOMEONE
              MUST RUN `migrate --extensions <id>` against that database, and that
              someone is whoever owns the deployment's schema.
              Skipping it does not error. The queries still run and the only symptom is
              a scan where a seek belonged, which is why this is spelled out here.
              Available: arithmetic, delta-recall, module-bookkeeping, procedural, working-memory.
              module-bookkeeping declares ownership only; explicit module application is separate.
              Empty (the default) is the base schema, byte-identical.
              Applies to every database-backed command, so `schema-check` reports on the
              same set `migrate` applied. See docs/extensions/README.md.

            EXAMPLES:
              agentmemory migrate --uri bolt://db:7687 --password s3cret
              agentmemory migrate --extensions arithmetic,delta-recall   # base + those two
              agentmemory schema-check --extensions arithmetic           # who owns which shape
              agentmemory consolidate            # dry-run report
              agentmemory consolidate --apply    # perform hygiene mutations
              agentmemory decay                  # global prune (all owners)
              agentmemory decay --owner user-42  # prune only user-42's memories
              agentmemory history --type fact --owner user-42 --limit 20
              agentmemory evaluate --iterations 3 --output artifacts/evaluation/local.json
              agentmemory evaluate --pack core
              agentmemory perf --label baseline --iterations 10
              agentmemory perf --label scale-m --scale M --scenarios PERF-R-04
              agentmemory perf cold --label cold-r04 --scenarios PERF-R-04 --samples 5
              agentmemory perf concurrency --label m18 --levels 1,10,100 --pool-size 16
              agentmemory perf ledger add --run artifacts/perf/run --compared-to 1 \
                  --verdict improvement
              agentmemory perf --label feat-01-access-tracking --latency remote
              agentmemory perf ab --control default --candidate default --scenarios PERF-R-04
              agentmemory perf ab --control default --candidate Recall.MaxEntities=2
              agentmemory perf baseline --update --report artifacts/perf/run/summary.json
              agentmemory perf gate --baseline eng/perf/baselines/hermetic-S.json \
                  --report artifacts/perf/run/summary.json
            """);
    }
}
