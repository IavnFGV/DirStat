"""Puts the data and the font of Busy Garden into the pages: python -X utf8 build.py <folder of busy-garden>"""
import base64
import pathlib
import sys

here = pathlib.Path(__file__).parent
data = pathlib.Path(sys.argv[1]) / "data"
parts = {
    "/*FONT*/": "data:font/ttf;base64," + base64.b64encode((data / "fonts/Onest.ttf").read_bytes()).decode(),
    "/*DATA*/": (data / "data.js").read_text(encoding="utf8"),
    "/*RAYS*/": (data / "rays.js").read_text(encoding="utf8"),
    "/*DEMO*/": (here.parents[1] / "src/BusySunflower/demo/ru.json").read_text(encoding="utf8"),
}
for name, marks in {"index": ["/*FONT*/", "/*DATA*/", "/*RAYS*/"], "header": ["/*FONT*/", "/*DEMO*/"], "install": ["/*FONT*/"], "changes": ["/*FONT*/", "/*DEMO*/"]}.items():
    page = (here / f"{name}.src.html").read_text(encoding="utf8")
    for mark in marks:
        assert page.count(mark) == 1, mark
        page = page.replace(mark, parts[mark])
    (here / f"{name}.html").write_text(page, encoding="utf8", newline="\n")
