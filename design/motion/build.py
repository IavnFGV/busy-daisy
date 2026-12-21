"""Glue design/motion/parts/*.json into model.json and model.js, and list problems.

Run: python -B design/motion/build.py
"""
import json
import pathlib
import sys

HERE = pathlib.Path(__file__).parent
KINDS = {"W", "U", "T", "H", "S"}


def load():
    model = {"heroes": [], "invariants": [], "timings": [], "decisions": []}
    # Order of work on a recording, then the rest of the window.
    order = ["homes", "tractor", "agronomist", "gardener", "window"]
    parts = sorted((HERE / "parts").glob("*.json"), key=lambda p: (order.index(p.stem) if p.stem in order else 99, p.stem))
    for part in parts:
        data = json.loads(part.read_text(encoding="utf-8"))
        for key in model:
            for item in data.get(key, []):
                item.setdefault("part", part.stem)
                model[key].append(item)
    return model


def merge_timings(model, problems):
    seen = {}
    for t in model["timings"]:
        old = seen.get(t["id"])
        if old is None:
            seen[t["id"]] = t
        elif old.get("s") != t.get("s"):
            # Same name, different seconds: keep both numbers visible as a question.
            old["question"] = (old.get("question") or "") + f" {t['part']}: {t.get('s')} ({t.get('where')})"
    model["timings"] = list(seen.values())


def covers(pattern, state):
    # "*" is any state, "работает.*" is any sub-state of «работает».
    if pattern == "*" or pattern == state:
        return True
    return bool(pattern) and pattern.endswith(".*") and state.startswith(pattern[:-1])


def known(name, states):
    return any(covers(name, s) for s in states) if name and name.endswith("*") else name in states


def check(model, problems):
    timings = {t["id"] for t in model["timings"]}
    decisions = {d["id"] for d in model["decisions"]}
    ids = set()
    for h in model["heroes"]:
        states = {s["id"] for s in h.get("states", [])}
        exits = {}
        for tr in h.get("transitions", []):
            if tr["id"] in ids:
                problems.append(f"{tr['id']}: номер повторяется")
            ids.add(tr["id"])
            for end in ("from", "to"):
                if not known(tr.get(end), states):
                    problems.append(f"{tr['id']}: нет состояния «{tr.get(end)}» у {h['id']}")
            cause = tr.get("cause") or {}
            if cause.get("kind") not in KINDS or not cause.get("event"):
                problems.append(f"{tr['id']}: нет причины")
            if tr.get("time") not in (None, "", "—") and tr["time"] not in timings:
                problems.append(f"{tr['id']}: время «{tr['time']}» не в таблице")
            if tr.get("decision") and tr["decision"] not in decisions:
                problems.append(f"{tr['id']}: нет решения {tr['decision']}")
            exits.setdefault(tr.get("from"), []).append(tr["id"])
        for s in states:
            if s.startswith("итог") or any(covers(f, s) for f in exits):
                continue
            if True:
                problems.append(f"{h['id']}: из «{s}» нет выхода")


def main():
    sys.stdout.reconfigure(encoding="utf-8")
    model = load()
    frames_path = HERE / "frames" / "index.json"
    if frames_path.exists():
        model["frames"] = json.loads(frames_path.read_text(encoding="utf-8"))
    problems = []
    merge_timings(model, problems)
    check(model, problems)
    model["problems"] = problems
    text = json.dumps(model, ensure_ascii=False, indent=1)
    (HERE / "model.json").write_text(text + "\n", encoding="utf-8")
    (HERE / "model.js").write_text("window.MOTION = " + text + ";\n", encoding="utf-8")
    heroes = len(model["heroes"])
    moves = sum(len(h.get("transitions", [])) for h in model["heroes"])
    print(f"героев {heroes}, переходов {moves}, решений {len(model['decisions'])}, замечаний {len(problems)}")
    for p in problems:
        print(" -", p)
    return 0


if __name__ == "__main__":
    sys.exit(main())
