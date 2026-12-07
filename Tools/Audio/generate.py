"""
Generates sound effect variations with Stable Audio 3 Medium through a running ComfyUI (its HTTP API).

  python Tools/Audio/generate.py                      # every sound in sounds.json that has no takes yet
  python Tools/Audio/generate.py hit_hull splash_ball  # a NEW batch of these (added to the takes already there)
  python Tools/Audio/generate.py --group Cannons       # a new batch of a whole group
  python Tools/Audio/generate.py --all                 # a new batch of everything
  options: --count N (variations per batch), --seed S, --server http://127.0.0.1:8000, --list

Takes land in ArtSource/Audio/raw/<id>/<id>_s<seed>_<n>.flac (outside Assets, not imported by Unity, not in git).
Next: process.py (trim, fades, loops) and review.py (listen and pick what goes into the game).

Needs in ComfyUI (models folder): checkpoints/stable_audio_3_medium.safetensors and
text_encoders/t5gemma_b_b_ul2.safetensors — the "Audio Generation (Stable Audio 3 Medium)" template downloads both.
The graph is that template's core without the optional Qwen prompt rewriter: our prompts are already written
in the form the rewriter produces ("... Length: N seconds.").
"""
import argparse
import json
import os
import random
import sys
import time
import urllib.error
import urllib.parse
import urllib.request

HERE = os.path.dirname(os.path.abspath(__file__))
ROOT = os.path.abspath(os.path.join(HERE, "..", ".."))
CATALOG = os.path.join(HERE, "sounds.json")
RAW = os.path.join(ROOT, "ArtSource", "Audio", "raw")

CKPT = "stable_audio_3_medium.safetensors"
TEXT_ENCODER = "t5gemma_b_b_ul2.safetensors"
SERVERS = ["http://127.0.0.1:8000", "http://127.0.0.1:8188"]  # Comfy Desktop, then the classic port


def load_catalog():
    with open(CATALOG, encoding="utf-8") as f:
        cat = json.load(f)
    out = []
    for s in cat["sounds"]:
        out.append({**cat["defaults"], **s})
    return out


def http_json(url, payload=None, timeout=30):
    data = None if payload is None else json.dumps(payload).encode("utf-8")
    req = urllib.request.Request(url, data=data, headers={"Content-Type": "application/json"})
    with urllib.request.urlopen(req, timeout=timeout) as r:
        return json.loads(r.read().decode("utf-8"))


def find_server(explicit):
    for url in ([explicit] if explicit else SERVERS):
        try:
            http_json(url + "/system_stats", timeout=3)
            return url
        except (urllib.error.URLError, OSError, ValueError):
            pass
    sys.exit("ComfyUI is not reachable (tried %s). Start ComfyUI, or pass --server." % ", ".join([explicit] if explicit else SERVERS))


def check_models(server):
    def options(node, field):
        info = http_json("%s/object_info/%s" % (server, node))
        spec = info[node]["input"]["required"][field]
        # old style: [[...names...], {...}]; new style: ["COMBO", {"options": [...]}]
        if isinstance(spec[0], list):
            return spec[0]
        return spec[1].get("options", []) if len(spec) > 1 else []

    missing = []
    if CKPT not in options("CheckpointLoaderSimple", "ckpt_name"):
        missing.append("models/checkpoints/" + CKPT)
    if TEXT_ENCODER not in options("CLIPLoader", "clip_name"):
        missing.append("models/text_encoders/" + TEXT_ENCODER)
    if missing:
        sys.exit("ComfyUI does not see: %s\nOpen the 'Audio Generation (Stable Audio 3 Medium)' template once to download them, then restart ComfyUI." % ", ".join(missing))


def build_graph(prompt, seconds, count, seed, prefix):
    text = "%s Length: %d seconds." % (prompt.strip(), max(1, round(seconds)))
    return {
        "1": {"class_type": "CheckpointLoaderSimple", "inputs": {"ckpt_name": CKPT}},
        "2": {"class_type": "CLIPLoader", "inputs": {"clip_name": TEXT_ENCODER, "type": "stable_audio", "device": "default"}},
        "3": {"class_type": "CLIPTextEncode", "inputs": {"clip": ["2", 0], "text": text}},
        "4": {"class_type": "CLIPTextEncode", "inputs": {"clip": ["2", 0], "text": ""}},
        "5": {"class_type": "EmptyLatentAudio", "inputs": {"seconds": float(seconds), "batch_size": int(count)}},
        # distilled model: 8 LCM steps at cfg 1, as in the ComfyUI template
        "6": {"class_type": "KSampler", "inputs": {
            "model": ["1", 0], "positive": ["3", 0], "negative": ["4", 0], "latent_image": ["5", 0],
            "seed": int(seed), "steps": 8, "cfg": 1.0, "sampler_name": "lcm", "scheduler": "simple", "denoise": 1.0}},
        "7": {"class_type": "VAEDecodeAudio", "inputs": {"samples": ["6", 0], "vae": ["1", 2]}},
        "8": {"class_type": "SaveAudio", "inputs": {"audio": ["7", 0], "filename_prefix": prefix}},
    }


def record_batch(sid, seed, prompt, seconds):
    """raw/<id>/batches.json: which prompt made which batch (review.py shows it, so prompt variants can be compared)."""
    path = os.path.join(RAW, sid, "batches.json")
    data = {}
    if os.path.exists(path):
        with open(path, encoding="utf-8") as f:
            data = json.load(f)
    data[str(seed)] = {"prompt": prompt, "seconds": seconds, "time": time.strftime("%Y-%m-%d %H:%M")}
    with open(path, "w", encoding="utf-8") as f:
        json.dump(data, f, indent=2, ensure_ascii=False)


def build_tts_graph(text, voice, exaggeration, temperature, cfg_weight, seed, prefix):
    """Speech (TTS Audio Suite, Chatterbox engine): a line spoken in the voice of a reference clip."""
    return {
        "1": {"class_type": "ChatterBoxEngineNode", "inputs": {
            "language": "English", "device": "auto", "exaggeration": float(exaggeration),
            "temperature": float(temperature), "cfg_weight": float(cfg_weight)}},
        "2": {"class_type": "UnifiedTTSTextNode", "inputs": {
            "TTS_engine": ["1", 0], "text": text, "narrator_voice": voice, "seed": int(seed),
            "enable_chunking": False, "enable_audio_cache": False}},
        "3": {"class_type": "SaveAudio", "inputs": {"audio": ["2", 0], "filename_prefix": prefix}},
    }


def submit_and_fetch(server, graph, timeout):
    """Queues a graph, waits for it, returns the saved audio entries (filename/subfolder/type)."""
    pid = http_json(server + "/prompt", {"prompt": graph, "client_id": "sailinggame-audio"})["prompt_id"]
    t0 = time.time()
    while True:
        time.sleep(0.5)
        hist = http_json("%s/history/%s" % (server, pid))
        if pid not in hist:
            if time.time() - t0 > timeout:
                raise RuntimeError("timed out")
            continue
        entry = hist[pid]
        status = entry.get("status", {})
        if status.get("status_str") == "error":
            msgs = [m for m in status.get("messages", []) if m[0] == "execution_error"]
            raise RuntimeError(msgs[0][1].get("exception_message", "error") if msgs else "execution error")
        if status.get("completed") or entry.get("outputs"):
            files = []
            for node_out in entry["outputs"].values():
                files += node_out.get("audio", [])
            return files


def download(server, f, dst):
    q = urllib.parse.urlencode({"filename": f["filename"], "subfolder": f.get("subfolder", ""), "type": f.get("type", "output")})
    with urllib.request.urlopen("%s/view?%s" % (server, q), timeout=60) as r, open(dst, "wb") as out:
        out.write(r.read())


def run_tts(server, sound, count, seed):
    """Each take: a random line, voice and loudness from the sound's lists (sounds.json: lines, voices, exaggeration)."""
    sid = sound["id"]
    rnd = random.Random(seed)
    os.makedirs(os.path.join(RAW, sid), exist_ok=True)
    t0 = time.time()
    saved, takes = [], []
    for i in range(count):
        line = rnd.choice(sound["lines"])
        voice = rnd.choice(sound["voices"])
        ex_lo, ex_hi = sound.get("exaggeration", [0.8, 1.2])
        ex = min(2.0, max(0.25, round(rnd.uniform(ex_lo, ex_hi) * 20) / 20))   # the node takes 0.25..2.0 in 0.05 steps
        graph = build_tts_graph(line, voice, ex, sound.get("temperature", 0.9), sound.get("cfg_weight", 0.3),
                                seed + i, "sailinggame/%s_s%d_%02d" % (sid, seed, i + 1))
        files = submit_and_fetch(server, graph, 1800)   # the first call downloads the model
        for f in files[:1]:
            dst = os.path.join(RAW, sid, "%s_s%d_%02d%s" % (sid, seed, i + 1, os.path.splitext(f["filename"])[1] or ".flac"))
            download(server, f, dst)
            saved.append(dst)
            takes.append("%02d: \"%s\" %s ex %.2f" % (i + 1, line, os.path.basename(voice), ex))
    record_batch(sid, seed, "TTS · " + " | ".join(takes), sound.get("seconds", 2))
    return saved, time.time() - t0


def run(server, sound, count, seed):
    sid = sound["id"]
    if sound.get("engine") == "tts":
        return run_tts(server, sound, count, seed)
    graph = build_graph(sound["prompt"], sound["seconds"], count, seed, "sailinggame/%s_s%d" % (sid, seed))
    pid = http_json(server + "/prompt", {"prompt": graph, "client_id": "sailinggame-audio"})["prompt_id"]

    t0 = time.time()
    while True:
        time.sleep(0.5)
        hist = http_json("%s/history/%s" % (server, pid))
        if pid not in hist:
            if time.time() - t0 > 600:
                raise RuntimeError("timed out")
            continue
        entry = hist[pid]
        status = entry.get("status", {})
        if status.get("status_str") == "error":
            msgs = [m for m in status.get("messages", []) if m[0] == "execution_error"]
            raise RuntimeError(msgs[0][1].get("exception_message", "error") if msgs else "execution error")
        if status.get("completed") or entry.get("outputs"):
            break

    files = []
    for node_out in entry["outputs"].values():
        files += node_out.get("audio", [])
    os.makedirs(os.path.join(RAW, sid), exist_ok=True)
    saved = []
    for i, f in enumerate(files):
        q = urllib.parse.urlencode({"filename": f["filename"], "subfolder": f.get("subfolder", ""), "type": f.get("type", "output")})
        ext = os.path.splitext(f["filename"])[1] or ".flac"
        dst = os.path.join(RAW, sid, "%s_s%d_%02d%s" % (sid, seed, i + 1, ext))
        with urllib.request.urlopen("%s/view?%s" % (server, q), timeout=60) as r, open(dst, "wb") as out:
            out.write(r.read())
        saved.append(dst)
    record_batch(sid, seed, sound["prompt"], sound["seconds"])
    return saved, time.time() - t0


def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("ids", nargs="*", help="sound ids (new batch each)")
    ap.add_argument("--group", help="new batch for every sound of this group")
    ap.add_argument("--all", action="store_true", help="new batch for every sound")
    ap.add_argument("--count", type=int, help="variations per batch (default: from sounds.json)")
    ap.add_argument("--seed", type=int, help="seed (default: random)")
    ap.add_argument("--server", help="ComfyUI url, default autodetect 8000/8188")
    ap.add_argument("--prompt", help="try another prompt for the named id(s) (recorded with the batch; sounds.json unchanged)")
    ap.add_argument("--seconds", type=float, help="override the generated length")
    ap.add_argument("--list", action="store_true", help="list sounds and how many takes each has")
    args = ap.parse_args()

    sounds = load_catalog()
    by_id = {s["id"]: s for s in sounds}

    def takes(sid):
        d = os.path.join(RAW, sid)
        return len([n for n in os.listdir(d) if n.lower().endswith((".flac", ".wav"))]) if os.path.isdir(d) else 0

    if args.list:
        for s in sounds:
            print("%-22s %-12s %3d takes  %s" % (s["id"], s["group"], takes(s["id"]), "loop" if s["loop"] else ""))
        return

    unknown = [i for i in args.ids if i not in by_id]
    if unknown:
        sys.exit("unknown id(s): %s (see --list)" % ", ".join(unknown))
    if args.prompt and not args.ids:
        sys.exit("--prompt needs the id(s) to try it on")
    if args.ids:
        todo = [dict(by_id[i]) for i in args.ids]
        for s in todo:
            if args.prompt:
                s["prompt"] = args.prompt
            if args.seconds:
                s["seconds"] = args.seconds
    elif args.group:
        todo = [s for s in sounds if s["group"].lower() == args.group.lower()]
    elif args.all:
        todo = sounds
    else:
        todo = [s for s in sounds if takes(s["id"]) == 0]
    if not todo:
        print("Nothing to do: every sound has takes. Name ids, --group or --all for new batches.")
        return

    server = find_server(args.server)
    if any(s.get("engine") != "tts" for s in todo):
        check_models(server)
    print("ComfyUI at %s, %d sound(s)" % (server, len(todo)))
    for n, s in enumerate(todo, 1):
        count = args.count or s["count"]
        seed = args.seed if args.seed is not None else random.randrange(1, 2**31)
        print("[%d/%d] %-22s x%-2d %4.1fs seed %d ... " % (n, len(todo), s["id"], count, s["seconds"], seed), end="", flush=True)
        try:
            saved, dt = run(server, s, count, seed)
            print("%d files, %.1fs" % (len(saved), dt))
        except Exception as e:  # keep going with the rest of the list
            print("FAILED: %s" % e)
    print("Done. Next: python Tools/Audio/process.py")


if __name__ == "__main__":
    main()
