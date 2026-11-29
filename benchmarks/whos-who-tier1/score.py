"""Who's who, tier 1: score a memory system's identities against the 134 scripted cases. Python 3.9+, no dependencies.

A system reads each case's turns in order, as given (text, mentions with name and type, session, time), and reports, for
every mention, the identity it is stored under once the case's last turn is in. Two mentions under one identity are,
to that system, one thing. This scorer compares that with the real things the case's author wrote down.

usage: python score.py cases.json results.json [--json scored.json]

results.json:
  {"system": "name and version", "cases": {"<case id>": {"identities": [["id of mention 1 of turn 1", ...], ...],
                                                          "openProposals": 0}}}
  One list per turn, one identity per mention, in the case file's order. "openProposals" is optional: how many of the
  case's mentions the system holds as "possibly the same as ..." for a person to review.

Per case:
  right    every real thing is held by exactly one identity, and no identity holds two real things
  split    a real thing is held by two or more identities (it is "forgotten" as one thing), and nothing is merged
  merged   an identity holds two or more real things (two lives mixed up): a wrong merge, the worse error
  failed   the case is missing from the results or its shape does not match the case file
Filler mentions (thing 100 and above) are not scored.
"""
import json
import sys
from collections import Counter, defaultdict

FILLER = 100


def score_case(case, result):
    turns = case["turns"]
    got = (result or {}).get("identities")
    if not isinstance(got, list) or len(got) != len(turns) or any(
            not isinstance(ids, list) or len(ids) != len(t["mentions"]) for ids, t in zip(got, turns)):
        return {"case": case["id"], "verdict": "failed", "why": "missing, or not one identity per mention"}
    pairs = [(m["thing"], str(i)) for t, ids in zip(turns, got) for m, i in zip(t["mentions"], ids) if m["thing"] < FILLER]
    ids_of = defaultdict(set)
    things_of = defaultdict(set)
    for thing, ident in pairs:
        ids_of[thing].add(ident)
        things_of[ident].add(thing)
    wrong = sum(len(things) - 1 for things in things_of.values())
    split = any(len(ids) > 1 for ids in ids_of.values())
    verdict = "merged" if wrong > 0 else "split" if split else "right"
    last = None
    must = case.get("lastMustJoinThing")
    if must is not None:
        mine = [ident for thing, ident in pairs if thing == must]
        last = len(mine) >= 2 and mine[-1] == mine[0]
    return {"case": case["id"], "kind": case["kind"], "situation": case["situation"], "realThings": case["realThings"],
            "separateIdentities": len(things_of), "verdict": verdict, "wrongMerges": wrong,
            "lastMentionJoinedToTheRightThing": last, "openProposals": (result or {}).get("openProposals")}


def main(argv):
    if len(argv) < 3:
        print(__doc__)
        return 2
    cases = json.load(open(argv[1], encoding="utf-8"))["cases"]
    results = json.load(open(argv[2], encoding="utf-8"))
    rows = [score_case(c, (results.get("cases") or {}).get(c["id"])) for c in cases]
    total = Counter(r["verdict"] for r in rows)
    wrong = sum(r.get("wrongMerges") or 0 for r in rows)
    print(f"{results.get('system', '?')}: {len(rows)} cases: right {total['right']}, split {total['split']}, "
          f"merged {total['merged']}, failed {total['failed']}; wrong merges {wrong}")
    for field in ("situation", "kind"):
        by = defaultdict(Counter)
        for r in rows:
            if r["verdict"] != "failed":
                by[r[field]][r["verdict"]] += 1
        print(f"  by {field}: " + "; ".join(f"{k} {v['right']}/{sum(v.values())}" for k, v in sorted(by.items())))
    if "--json" in argv:
        out = argv[argv.index("--json") + 1]
        json.dump({"system": results.get("system"), "totals": dict(total), "wrongMerges": wrong, "rows": rows},
                  open(out, "w", encoding="utf-8"), indent=1, ensure_ascii=False)
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv))
