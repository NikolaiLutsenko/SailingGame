"""The shader variants the game really drew, for a test build (PerfBuild -usedShaders, #382).

    python Tools/Shaders/used.py Player.log [another.log ...]

The logs are of a development build run with -shaderLog. What they have is added to Tools/Shaders/used_variants.tsv:
shader, pass, stage, keywords. Delete the list to begin anew."""
import pathlib
import re
import sys

LIST = pathlib.Path(__file__).with_name("used_variants.tsv")
LINE = re.compile(r"Uploaded shader variant to the GPU driver: (.+?) \(instance \w+\), pass: (.*?), stage: (\w+), keywords (.*?), time:")

rows = set(LIST.read_text(encoding="utf-8").splitlines()) if LIST.exists() else set()
before = len(rows)
for log in sys.argv[1:]:
    for m in LINE.finditer(pathlib.Path(log).read_text(encoding="utf-8", errors="replace")):
        words = "" if m[4].startswith("<") else " ".join(sorted(m[4].split()))
        rows.add("\t".join((m[1], m[2], m[3], words)))
LIST.write_text("\n".join(sorted(rows)) + "\n", encoding="utf-8", newline="\n")
print(f"{before} -> {len(rows)} stages of variants, {len({r.split(chr(9))[0] for r in rows})} shaders")
