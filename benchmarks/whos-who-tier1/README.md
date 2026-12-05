# Who's who, tier 1: an open identity test for agent memory

An agent's memory meets the same names again and again. Each time, it has to decide whether this "Luna" is the dog it
already knows, or the sister's cat that happens to have the same name. It can get that wrong in two ways:

- **A split** keeps one real thing as two. The memory forgets that the dog it hears about today is the dog from last week.
- **A wrong merge** keeps two real things as one. The memory mixes up two lives, and answers about the dog with the cat's
  facts. This is the worse error: a split loses something, a merge invents something.

Most memory systems publish recall or answer accuracy, not these two errors. This test measures them, and only them.

## What it is

134 short scripted conversations: 14 kinds of things crossed with 10 situations.

| Kinds (14) | Situations (10) |
|---|---|
| a person, an event, a company, a team, a brand, a pet, a venue, a town, a home, a product, a vehicle, a work (a book or film), a project, a document | the same thing named in three turns; named again after six unrelated turns; named again in another session a week later; two different things with the same name; two namesakes, then the first one again; the same thing given another type in a later turn; the thing and a person with the same name; the namesake turns in another order; named twice inside one turn; the turns stored with times running backwards |

A changed type is only tried where a model might really give another type, and a person namesake only for things that
are not people, which is why there are 134 cases and not 140.

Every mention comes with its name, its type and the real thing it is about, so **no model is needed and every run gives
the same result**. The test isolates the identity decision from extraction. How well a model extracts names and types
from free text is a different question: tier 2, longer conversations run with a model. Its first conversation is in this
repository (`tools/AgentMemory.Scenarios/scenarios/identity-kinds/whos-who-v1.json`, with its answer key); the harder ones
are kept sealed, so that nobody, us included, can tune to them.

Not measured here: long-term recall, answers, extraction, speed, or how long a conversation can be. The turns are short
on purpose.

## Files

| File | What it is |
|---|---|
| `cases.json` | The 134 cases. Generated from the same code the repository's own harness runs, and pinned by a unit test so the two cannot drift |
| `score.py` | The scorer: Python 3.9 or later, no dependencies |
| `naive.py` | Two naive reference systems, to show what the test catches |
| `results/` | Their results files |

## How to run your memory system on it

1. For each case, start an empty store for one user, then give your system the case's turns in order. Each turn has its
   text, its session, its time (seconds from the start) and its mentions (name and type). Use the mentions as your
   system's extraction if it can take them; otherwise let it extract from the text and map its entities back to the
   mentions by name.
2. After the last turn, write down the identity (any string: your entity id) each mention is stored under. Two mentions
   under one identity are, to your system, one thing.
3. Write `results.json`:

   ```json
   {"system": "your system and version",
    "cases": {"person.S01-again": {"identities": [["e1"], ["e1"], ["e1"]], "openProposals": 0}}}
   ```

   One list per turn and one identity per mention, in `cases.json`'s order. `openProposals` is optional: how many
   mentions your system holds as "possibly the same as ..." for a person to review.
4. Score it:

   ```
   python score.py cases.json results.json --json scored.json
   ```

Each case is **right** when every real thing is held by exactly one identity and no identity holds two; **split** when
a real thing is held by two or more identities and nothing is merged; **merged** when an identity holds two real things
(a wrong merge). Mentions of thing 100 and above are unrelated filler and are not scored.

## Reference results

| System | Right of 134 | Split | Merged | Wrong merges |
|---|---|---|---|---|
| Naive: one identity per name | 79 | 0 | 55 | 55 |
| Naive: one identity per name and type | 83 | 9 | 42 | 42 |
| Agent Memory for .NET, the previous resolver (merges on name and type) | 83 | 9 | 42 | 42 |
| Agent Memory for .NET, evidence-based identity, rules only | 27 | 107 | 0 | 0 |
| Agent Memory for .NET, evidence-based identity with a perfect writer (the extraction says which stored thing a mention is) | 47 | 87 | 0 | 0 |

The naive rows come from `naive.py` and `score.py` in this folder. The Agent Memory rows are recorded by the repository's
own Neo4j harness (`tests/AgentMemory.Tests.Integration/Services/IdentityKindsBenchmarkTests.cs`), which judges each
case with the same rule; its recorded file is `tests/AgentMemory.Tests.Unit/TestData/Identity/identity-kinds-tier1-baseline.json`
(version 4, 28 Nov 2026). The previous resolver's row equals the naive name-and-type system case for case: it merged
on name and type. The two evidence-based rows are also in `results/` in the format above (`agent-memory-rules.json`,
`agent-memory-writer.json`: the identity each mention is stored under, written by that harness when
`IKB_TIER1_OPEN=<folder>` is set), and `score.py` gives the same numbers from them.

What the table shows: matching on names gets many cases right and merges every pair of namesakes. Evidence-based
identity merges nothing, and pays for it in splits: a repeat it cannot confirm stays a separate identity with an open
proposal for review. Both are honest positions; the test makes the trade-off visible. The situations where every
system above fails (S04, S05 and S08 for name matching; most repeats for evidence without a confirmer) are where the
work is.

## Licence and citing

MIT, like the rest of this repository's benchmarks (see the repository's `LICENSING.md`). If you publish results, please
give the system and version, whether it used the given mentions or its own extraction, and the `cases.json` version
(currently 1).
