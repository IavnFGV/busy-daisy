"""Capture design/plough.html frames for refs in model.json.

Run: python -B design/motion/frames.py
"""
import json
import pathlib
import re
import subprocess
import sys

HERE = pathlib.Path(__file__).resolve().parent
MODEL = HERE / "model.json"
PLOUGH = HERE.parent / "plough.html"
FRAMES = HERE / "frames"
EDGE = r"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe"

STAGE_RE = re.compile(r"\bstage\s+([A-Za-z0-9_-]+)")


def collect_refs(model):
    """All ref strings, in model order."""
    refs = []

    def walk(node):
        if isinstance(node, dict):
            for key, value in node.items():
                if key == "ref" and isinstance(value, str):
                    refs.append(value)
                else:
                    walk(value)
        elif isinstance(node, list):
            for item in node:
                walk(item)

    walk(model)
    return refs


def ref_stage(ref):
    """(stage, silence) for refs with plough.html and stage <stage>; else None."""
    if "plough.html" not in ref:
        return None
    match = STAGE_RE.search(ref)
    if not match:
        return None
    return match.group(1), "Звук: Тишина" in ref


def frame_name(stage, silence):
    return f"{stage}-silence" if silence else stage


def capture(stage, silence, out):
    params = ["stage=" + stage, "at=1", "voices=1"]
    if silence:
        params.append("sound=silence")
    url = PLOUGH.resolve().as_uri() + "#" + "&".join(params)
    cmd = [EDGE, "--headless=new", "--disable-gpu", "--window-size=1320,700",
           "--virtual-time-budget=4000", "--screenshot=" + str(out), url]
    try:
        proc = subprocess.run(cmd, capture_output=True, timeout=120)
    except FileNotFoundError:
        raise SystemExit(f"Edge not found: {EDGE}")
    if proc.returncode != 0:
        sys.stderr.write(proc.stderr.decode("utf-8", "replace"))
        raise SystemExit(f"Edge failed for {url}")
    if not out.exists():
        raise SystemExit(f"Edge wrote no screenshot: {out}")


def main():
    sys.stdout.reconfigure(encoding="utf-8")
    model = json.loads(MODEL.read_text(encoding="utf-8"))
    names = {}
    index = {}
    for ref in collect_refs(model):
        if ref in index:
            continue
        info = ref_stage(ref)
        if info is None:
            continue
        stage, silence = info
        name = frame_name(stage, silence)
        names.setdefault((stage, silence), name)
        index[ref] = "frames/" + name + ".png"
    FRAMES.mkdir(exist_ok=True)
    for (stage, silence), name in names.items():
        capture(stage, silence, FRAMES / (name + ".png"))
    (FRAMES / "index.json").write_text(
        json.dumps(index, ensure_ascii=False, indent=1) + "\n", encoding="utf-8")
    print(f"снимков сделано: {len(names)}")


if __name__ == "__main__":
    sys.exit(main())
