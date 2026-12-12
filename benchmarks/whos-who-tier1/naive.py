"""Who's who, tier 1: two naive reference systems, to show what the test catches. Python 3.9+, no dependencies.

  by-name        one identity per name, case and accents folded: what a memory that merges on the entity's name does
  by-name-type   one identity per name and type: the same, but a thing given another type becomes a second thing

usage: python naive.py cases.json by-name|by-name-type > results.json
"""
import json
import sys
import unicodedata


def fold(name):
    text = unicodedata.normalize("NFD", name)
    return "".join(c for c in text if not unicodedata.combining(c)).casefold().strip()


def main(argv):
    if len(argv) != 3 or argv[2] not in ("by-name", "by-name-type"):
        print(__doc__, file=sys.stderr)
        return 2
    cases = json.load(open(argv[1], encoding="utf-8"))["cases"]
    with_type = argv[2] == "by-name-type"
    out = {"system": f"naive {argv[2]}", "cases": {}}
    for case in cases:
        out["cases"][case["id"]] = {"identities": [
            [fold(m["name"]) + ("|" + m["type"] if with_type else "") for m in turn["mentions"]] for turn in case["turns"]]}
    json.dump(out, sys.stdout, ensure_ascii=False)
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv))
