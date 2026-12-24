"""Puts the data and the font of Busy Garden into the mock-up: python -X utf8 design/daisy.build.py <folder of busy-garden>"""
import base64
import json
import pathlib
import sys

here = pathlib.Path(__file__).parent
data = pathlib.Path(sys.argv[1]) / "data"


def read(path):
    return path.read_text(encoding="utf8")


def picture(path, kind="image/png"):
    return f"data:{kind};base64," + base64.b64encode(path.read_bytes()).decode()


shots = {f"{name}-{theme}": picture(here / "screens" / f"{name}-{theme}.png") for name in ("call", "calls", "settings") for theme in ("light", "dark")}
shots["tray-light"] = picture(here.parent / "docs/images/tray-menu-light.png")
marks = {
    "/*FONT*/": picture(data / "fonts/Onest.ttf", "font/ttf"),
    "/*DATA*/": read(data / "data.js"),
    "/*RAYS*/": read(data / "rays.js"),
    "/*OWN*/": json.dumps([{**{k: v for k, v in icon.items() if k != "color"}, "class": "own", **({"ink": icon["color"]} if "color" in icon else {})}
                           for icon in json.loads(read(here.parent / "overlay/HandySteno.Overlay/icons.json"))], ensure_ascii=False),
    "/*SHOTS*/": json.dumps(shots),
}
page = read(here / "daisy.src.html")
for mark, text in marks.items():
    assert page.count(mark) == 1, mark
    page = page.replace(mark, text)
(here / "daisy.html").write_text(page, encoding="utf8", newline="\n")
