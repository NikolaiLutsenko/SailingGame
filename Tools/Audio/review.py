"""
Listening page: hear every processed take, tick the keepers, copy them into the Unity project.

  python Tools/Audio/review.py          # opens http://127.0.0.1:8765 in the browser

- click a take to play it (loops play looped, so a seam is easy to hear); the checkbox keeps it
- "+ batch" generates a new batch of that sound in ComfyUI (generate.py + process.py) and reloads the page
- picks are saved to Tools/Audio/picks.json at once (versioned: it records which seeds went into the game)
- "Import to Unity" copies the picks to SailingGame/Assets/_Project/Audio/<Group>/<id>_01.wav, _02 ...;
  files of that id that are no longer picked are removed, the rest keep their .meta (and GUID)
"""
import html
import json
import os
import re
import shutil
import subprocess
import sys
import threading
import urllib.parse
import webbrowser
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer

HERE = os.path.dirname(os.path.abspath(__file__))
ROOT = os.path.abspath(os.path.join(HERE, "..", ".."))
PROCESSED = os.path.join(ROOT, "ArtSource", "Audio", "processed")
RAW = os.path.join(ROOT, "ArtSource", "Audio", "raw")
PICKS = os.path.join(HERE, "picks.json")
UNITY_AUDIO = os.path.join(ROOT, "SailingGame", "Assets", "_Project", "Audio")
PORT = 8765
lock = threading.Lock()


def catalog():
    with open(os.path.join(HERE, "sounds.json"), encoding="utf-8") as f:
        cat = json.load(f)
    return [{**cat["defaults"], **s} for s in cat["sounds"]]


def load_picks():
    if os.path.exists(PICKS):
        with open(PICKS, encoding="utf-8") as f:
            return json.load(f)
    return {}


def save_picks(p):
    with open(PICKS, "w", encoding="utf-8") as f:
        json.dump({k: sorted(v) for k, v in sorted(p.items()) if v}, f, indent=2)


def takes(sid):
    d = os.path.join(PROCESSED, sid)
    return sorted(n for n in os.listdir(d) if n.endswith(".wav")) if os.path.isdir(d) else []


def batches(sid):
    path = os.path.join(RAW, sid, "batches.json")
    if os.path.exists(path):
        with open(path, encoding="utf-8") as f:
            return json.load(f)
    return {}


def import_to_unity():
    picks = load_picks()
    report = []
    for s in catalog():
        sid = s["id"]
        chosen = [n for n in sorted(picks.get(sid, [])) if os.path.exists(os.path.join(PROCESSED, sid, n))]
        folder = os.path.join(UNITY_AUDIO, s["group"])
        existing = [n for n in os.listdir(folder)] if os.path.isdir(folder) else []
        pattern = re.compile(r"^%s_\d\d\.wav$" % re.escape(sid))
        if not chosen and not any(pattern.match(n) for n in existing):
            continue
        os.makedirs(folder, exist_ok=True)
        keep = set()
        for i, n in enumerate(chosen, 1):
            dst = "%s_%02d.wav" % (sid, i)
            shutil.copyfile(os.path.join(PROCESSED, sid, n), os.path.join(folder, dst))
            keep.add(dst)
        for n in existing:
            if pattern.match(n) and n not in keep:
                os.remove(os.path.join(folder, n))
                meta = os.path.join(folder, n + ".meta")
                if os.path.exists(meta):
                    os.remove(meta)
        report.append("%s: %d" % (sid, len(chosen)))
    return report


SEED = re.compile(r"_s(\d+)_\d\d$")


def clean_unused(dry):
    """Deletes the raw and processed takes that are not picked, but only for sounds with at least one pick:
    a sound nobody has picked from yet has not been reviewed, so all its takes stay. Batches left with no takes
    are dropped from raw/<id>/batches.json. dry: only count. Returns (files, bytes, sounds cleaned, sounds skipped)."""
    picks = load_picks()
    files = size = 0
    cleaned, skipped = [], []
    sids = sorted(set(os.listdir(PROCESSED) if os.path.isdir(PROCESSED) else []) |
                  set(os.listdir(RAW) if os.path.isdir(RAW) else []))
    for sid in sids:
        keep = {os.path.splitext(n)[0] for n in picks.get(sid, [])}
        if not keep:
            if takes(sid):
                skipped.append(sid)
            continue
        n0 = files
        for d in (os.path.join(PROCESSED, sid), os.path.join(RAW, sid)):
            if not os.path.isdir(d):
                continue
            for n in os.listdir(d):
                stem, ext = os.path.splitext(n)
                if ext.lower() not in (".wav", ".flac", ".mp3", ".ogg") or stem in keep:
                    continue
                path = os.path.join(d, n)
                files += 1
                size += os.path.getsize(path)
                if not dry:
                    os.remove(path)
        if files > n0:
            cleaned.append(sid)
        if not dry:
            path = os.path.join(RAW, sid, "batches.json")
            if os.path.exists(path):
                left = {m.group(1) for m in (SEED.search(k) for k in keep) if m}
                b = batches(sid)
                with open(path, "w", encoding="utf-8") as f:
                    json.dump({k: v for k, v in b.items() if k in left}, f, indent=2, ensure_ascii=False)
    return files, size, cleaned, skipped


PAGE_CSS = """
body{font:14px system-ui,sans-serif;background:#14181c;color:#d8dde2;margin:0;padding:16px 24px 80px}
h1{font-size:20px;margin:0 0 4px} h2{font-size:16px;margin:28px 0 6px;color:#8fb8d8;border-bottom:1px solid #2a323a}
.snd{margin:10px 0 14px} .hdr{display:flex;gap:12px;align-items:baseline}
.id{font-weight:600;font-family:ui-monospace,monospace} .prompt{color:#7d8790;font-size:12px;max-width:900px}
.n{color:#8fb8d8;font-size:12px}
.bp{color:#c9a66b;font-size:12px;margin-top:8px;max-width:900px} .bp.cur{color:#5fbf6f}
.takes{display:flex;flex-wrap:wrap;gap:6px;margin-top:6px}
.take{background:#1f262d;border:1px solid #2e3740;border-radius:6px;padding:5px 8px;cursor:pointer;user-select:none;
      display:flex;gap:6px;align-items:center;font-family:ui-monospace,monospace;font-size:12px}
.take.on{border-color:#5fbf6f;background:#1d3324} .take.playing{outline:2px solid #e0b050}
button{background:#2a3540;color:#d8dde2;border:1px solid #3c4a56;border-radius:5px;padding:4px 10px;cursor:pointer}
button:hover{background:#344250} #bar{position:fixed;left:0;right:0;bottom:0;background:#0e1114;padding:10px 24px;
      border-top:1px solid #2a323a;display:flex;gap:16px;align-items:center} #msg{color:#e0b050}
"""

PAGE_JS = """
const player = new Audio(); let cur = null;
function play(el, loop){
  if (cur) cur.classList.remove('playing');
  if (cur === el && !player.paused){ player.pause(); cur = null; return; }
  player.src = el.dataset.src; player.loop = loop; player.currentTime = 0; player.play();
  cur = el; el.classList.add('playing');
}
player.onended = () => { if (cur) cur.classList.remove('playing'); cur = null; };
async function pick(ev, id, name, cb){
  ev.stopPropagation();
  cb.parentElement.classList.toggle('on', cb.checked);
  await fetch('/pick', {method:'POST', body: JSON.stringify({id, name, on: cb.checked})});
  const n = document.querySelectorAll(`[data-id="${id}"] input:checked`).length;
  document.getElementById('n_'+id).textContent = n ? n + ' picked' : '';
}
async function more(id, btn){
  btn.disabled = true; btn.textContent = 'generating...';
  const r = await fetch('/more?id=' + encodeURIComponent(id), {method:'POST'});
  const t = await r.text();
  if (!r.ok) { alert(t); btn.disabled = false; btn.textContent = '+ batch'; return; }
  location.hash = id; location.reload();
}
async function doClean(){
  const r = await (await fetch('/clean?dry=1', {method:'POST'})).json();
  if (!r.files) { document.getElementById('msg').textContent = 'Nothing to clean' + (r.skipped.length ? ' (not reviewed yet, kept: ' + r.skipped.join(', ') + ')' : ''); return; }
  if (!confirm(`Delete ${r.files} unpicked takes (${r.mb} MB) from ${r.cleaned.length} sounds?

` +
               `Sounds with no picks at all are kept untouched:
${r.skipped.join(', ') || '-'}`)) return;
  const d = await (await fetch('/clean', {method:'POST'})).json();
  alert(`Deleted ${d.files} files, ${d.mb} MB`); location.reload();
}
async function doImport(){
  const r = await fetch('/import', {method:'POST'});
  document.getElementById('msg').textContent = await r.text();
}
"""


def render():
    picks = load_picks()
    parts = ["<!DOCTYPE html><html><head><meta charset='utf-8'><title>SailingGame sounds</title><style>%s</style>"
             "<script>%s</script></head><body><h1>SailingGame · sounds</h1>"
             "<div class='prompt'>Click a take to play (loops repeat), tick to keep. Space stops nothing: click again to stop.</div>"
             % (PAGE_CSS, PAGE_JS)]
    group = None
    for s in catalog():
        sid = s["id"]
        if s["group"] != group:
            group = s["group"]
            parts.append("<h2>%s</h2>" % html.escape(group))
        chosen = set(picks.get(sid, []))
        ts = takes(sid)
        jid = json.dumps(sid)
        parts.append("<div class='snd' id='%s' data-id='%s'><div class='hdr'><span class='id'>%s</span>"
                     "<span>%s%d takes</span><span class='n' id='n_%s'>%s</span>"
                     "<button onclick='more(%s,this)'>+ batch</button></div><div class='prompt'>%s</div>"
                     % (html.escape(sid), html.escape(sid), html.escape(sid), "loop · " if s["loop"] else "", len(ts),
                        html.escape(sid), ("%d picked" % len(chosen & set(ts))) if chosen & set(ts) else "",
                        html.escape(jid, quote=True), html.escape(s["prompt"])))
        # takes grouped by batch (seed), newest first; a batch made with another prompt shows that prompt
        info = batches(sid)
        by_seed = {}
        for n in ts:
            m = re.match(r".*_s(\d+)_\d\d\.wav$", n)
            by_seed.setdefault(m.group(1) if m else "?", []).append(n)
        varied = len({b.get("prompt") for b in info.values()} | {s["prompt"]}) > 1
        for seed in sorted(by_seed, key=lambda k: info.get(k, {}).get("time", ""), reverse=True):
            b = info.get(seed, {})
            if varied:
                same = b.get("prompt") == s["prompt"]
                parts.append("<div class='bp%s'>batch s%s · %s · %s</div>" % (
                    " cur" if same else "", html.escape(seed), html.escape(b.get("time", "")),
                    "current prompt" if same else html.escape(b.get("prompt", "prompt unknown"))))
            parts.append("<div class='takes'>")
            for n in by_seed[seed]:
                src = "/a/%s/%s" % (urllib.parse.quote(sid), urllib.parse.quote(n))
                label = n[len(sid) + 1:-4]
                on = n in chosen
                parts.append("<label class='take%s' data-src='%s' onclick='if(event.target.tagName!==\"INPUT\"){event.preventDefault();play(this,%s)}'>"
                             "<input type='checkbox'%s onclick='pick(event,%s,%s,this)'>%s</label>"
                             % (" on" if on else "", src, "true" if s["loop"] else "false", " checked" if on else "",
                                html.escape(jid, quote=True), html.escape(json.dumps(n), quote=True), html.escape(label)))
            parts.append("</div>")
        parts.append("</div>")
    parts.append("<div id='bar'><button onclick='doImport()'>Import picks to Unity</button> <button onclick='doClean()'>Clean unpicked takes</button><span id='msg'></span></div></body></html>")
    return "".join(parts)


class Handler(BaseHTTPRequestHandler):
    def log_message(self, *a):
        pass

    def send(self, code, body, ctype="text/plain; charset=utf-8"):
        data = body if isinstance(body, bytes) else body.encode("utf-8")
        self.send_response(code)
        self.send_header("Content-Type", ctype)
        self.send_header("Content-Length", str(len(data)))
        self.send_header("Cache-Control", "no-store")
        self.end_headers()
        self.wfile.write(data)

    def do_GET(self):
        path = urllib.parse.urlparse(self.path).path
        if path == "/":
            return self.send(200, render(), "text/html; charset=utf-8")
        if path.startswith("/a/"):
            sid, _, name = urllib.parse.unquote(path[3:]).partition("/")
            if sid in {s["id"] for s in catalog()} and name in takes(sid):
                with open(os.path.join(PROCESSED, sid, name), "rb") as f:
                    return self.send(200, f.read(), "audio/wav")
        self.send(404, "not found")

    def do_POST(self):
        url = urllib.parse.urlparse(self.path)
        length = int(self.headers.get("Content-Length") or 0)
        body = self.rfile.read(length) if length else b""
        ids = {s["id"] for s in catalog()}
        if url.path == "/pick":
            req = json.loads(body)
            if req["id"] not in ids or req["name"] not in takes(req["id"]):
                return self.send(400, "bad take")
            with lock:
                p = load_picks()
                cur = set(p.get(req["id"], []))
                (cur.add if req["on"] else cur.discard)(req["name"])
                p[req["id"]] = sorted(cur)
                save_picks(p)
            return self.send(200, "ok")
        if url.path == "/more":
            sid = urllib.parse.parse_qs(url.query).get("id", [""])[0]
            if sid not in ids:
                return self.send(400, "unknown id")
            for script in ("generate.py", "process.py"):
                r = subprocess.run([sys.executable, os.path.join(HERE, script), sid], capture_output=True, text=True)
                if r.returncode != 0 or "FAILED" in r.stdout:
                    return self.send(500, "%s failed:\n%s%s" % (script, r.stdout[-1500:], r.stderr[-1500:]))
            return self.send(200, "ok")
        if url.path == "/clean":
            dry = urllib.parse.parse_qs(url.query).get("dry", [""])[0] == "1"
            with lock:
                files, size, cleaned, skipped = clean_unused(dry)
            return self.send(200, json.dumps({"files": files, "mb": round(size / 1048576, 1), "cleaned": cleaned,
                                              "skipped": skipped}), "application/json")
        if url.path == "/import":
            with lock:
                rep = import_to_unity()
            return self.send(200, ("Imported: " + ", ".join(rep)) if rep else "Nothing picked yet")
        self.send(404, "not found")


def main():
    srv = ThreadingHTTPServer(("127.0.0.1", PORT), Handler)
    url = "http://127.0.0.1:%d/" % PORT
    print("Review page at %s  (Ctrl+C to stop)" % url)
    webbrowser.open(url)
    try:
        srv.serve_forever()
    except KeyboardInterrupt:
        pass


if __name__ == "__main__":
    main()
