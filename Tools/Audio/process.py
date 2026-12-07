"""
Cleans the raw takes from generate.py into game-ready WAVs (44.1 kHz, 16-bit).

  python Tools/Audio/process.py              # every raw take that has no processed copy yet (or is newer)
  python Tools/Audio/process.py hit_hull     # only these ids
  python Tools/Audio/process.py --force      # redo everything (after changing the settings below)

ArtSource/Audio/raw/<id>/*.flac  ->  ArtSource/Audio/processed/<id>/*.wav

One-shots: cut the silence before the attack and after the tail, 3 ms fade-in, fade-out over the tail, peak -1 dBFS.
Loops (loop: true): drop the first/last moments (generated clips often swell in and out), then crossfade the end into
the start with an equal-power curve so the file repeats without a seam; level by RMS so loops sit at a similar volume.
mono: true folds to mono: Unity positions 3D sounds itself, stereo only for 2D/ambient beds.

Only the Python standard library and ffmpeg (on PATH) are used.
"""
import argparse
import array
import json
import math
import os
import shutil
import subprocess
import sys
import wave

HERE = os.path.dirname(os.path.abspath(__file__))
ROOT = os.path.abspath(os.path.join(HERE, "..", ".."))
RAW = os.path.join(ROOT, "ArtSource", "Audio", "raw")
OUT = os.path.join(ROOT, "ArtSource", "Audio", "processed")
RATE = 44100
AUDIO_EXT = (".flac", ".wav", ".mp3", ".opus", ".ogg")

# one-shots
START_DB = -36.0      # attack = first moment louder than this relative to the peak
END_DB = -48.0        # tail ends after the last moment louder than this
PRE_ROLL = 0.004      # seconds kept before the attack
FADE_IN = 0.003
FADE_OUT_MAX = 0.25   # fade-out length cap, seconds
PEAK_DB = -1.0
# loops
LOOP_EDGE = 0.4       # seconds dropped at each end
LOOP_XFADE = 2.0      # crossfade length cap, seconds
LOOP_RMS_DB = -18.0


def load_catalog():
    with open(os.path.join(HERE, "sounds.json"), encoding="utf-8") as f:
        cat = json.load(f)
    return {s["id"]: {**cat["defaults"], **s} for s in cat["sounds"]}


# Named ffmpeg filter chains a sound can ask for with "fx" in sounds.json, run before trimming and normalising.
FX = {
    # a man yelling over gunfire on an open deck: thin the chest, push the bite (2-3 kHz), squash hard,
    # drive into soft clipping (a strained, cracking voice) and a short slap off the deck and sails
    "shout": ",".join([
        "highpass=f=170",
        "equalizer=f=350:t=o:w=1.2:g=-3",
        "equalizer=f=2600:t=o:w=1.4:g=7",
        "acompressor=threshold=-26dB:ratio=9:attack=2:release=90:makeup=9",
        "volume=5dB",
        "asoftclip=type=tanh",
        "aecho=0.8:0.5:45|110:0.22|0.12",
    ]),
}


def decode(path, channels, fx=None):
    af = ["-af", FX[fx]] if fx else []
    cmd = ["ffmpeg", "-v", "error", "-i", path] + af + ["-f", "f32le", "-ac", str(channels), "-ar", str(RATE), "pipe:1"]
    data = subprocess.run(cmd, capture_output=True, check=True).stdout
    a = array.array("f")
    a.frombytes(data)
    return a


def write_wav(path, samples, channels):
    pcm = array.array("h", (int(max(-1.0, min(1.0, x)) * 32767.0) for x in samples))
    if sys.byteorder == "big":
        pcm.byteswap()
    with wave.open(path, "wb") as w:
        w.setnchannels(channels)
        w.setsampwidth(2)
        w.setframerate(RATE)
        w.writeframes(pcm.tobytes())


def db(x):
    return 10 ** (x / 20.0)


def block_peaks(s, ch, block):
    """Peak of every block of `block` frames."""
    step = block * ch
    return [max(map(abs, s[i:i + step])) for i in range(0, len(s), step)]


def one_shot(s, ch):
    peak = max(map(abs, s)) if s else 0.0
    if peak < 1e-4:
        return None
    block = 128
    peaks = block_peaks(s, ch, block)
    above_start = [i for i, p in enumerate(peaks) if p >= peak * db(START_DB)]
    above_end = [i for i, p in enumerate(peaks) if p >= peak * db(END_DB)]
    start = max(0, above_start[0] * block - int(PRE_ROLL * RATE))
    end = min(len(s) // ch, (above_end[-1] + 1) * block)
    frames = end - start
    if frames < int(0.03 * RATE):
        return None
    out = s[start * ch:end * ch]

    fin = int(FADE_IN * RATE)
    fout = min(int(FADE_OUT_MAX * RATE), frames // 3)
    for f in range(fin):
        g = f / fin
        for c in range(ch):
            out[f * ch + c] *= g
    for f in range(fout):
        g = math.cos(0.5 * math.pi * f / fout) ** 2  # smooth to zero
        i = (frames - fout + f) * ch
        for c in range(ch):
            out[i + c] *= g

    gain = db(PEAK_DB) / peak
    return array.array("f", (x * gain for x in out))


def make_loop(s, ch):
    frames = len(s) // ch
    edge = int(LOOP_EDGE * RATE)
    if frames < 4 * edge:
        edge = 0
    s = s[edge * ch:(frames - edge) * ch]
    frames = len(s) // ch
    xf = min(int(LOOP_XFADE * RATE), frames // 4)
    body = frames - xf
    # out = s[0:body], with its first xf frames replaced by (tail fading out + head fading in):
    # the file ends at s[body-1], which runs straight on into the tail s[body..] that the start of the file opens with.
    out = array.array("f", s[:body * ch])
    for f in range(xf):
        t = f / xf
        g_in, g_out = math.sin(0.5 * math.pi * t), math.cos(0.5 * math.pi * t)
        for c in range(ch):
            out[f * ch + c] = s[f * ch + c] * g_in + s[(body + f) * ch + c] * g_out

    rms = math.sqrt(sum(x * x for x in out) / max(1, len(out)))
    peak = max(map(abs, out)) if out else 0.0
    if rms < 1e-5:
        return None
    gain = min(db(LOOP_RMS_DB) / rms, db(PEAK_DB) / peak)
    return array.array("f", (x * gain for x in out))


def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("ids", nargs="*")
    ap.add_argument("--force", action="store_true")
    args = ap.parse_args()
    if not shutil.which("ffmpeg"):
        sys.exit("ffmpeg not found on PATH")
    if not os.path.isdir(RAW):
        sys.exit("No raw takes yet: run generate.py first")

    catalog = load_catalog()
    ids = args.ids or sorted(os.listdir(RAW))
    done = skipped = dropped = 0
    for sid in ids:
        src_dir = os.path.join(RAW, sid)
        if not os.path.isdir(src_dir):
            continue
        spec = catalog.get(sid)
        if spec is None:
            print("! %s: not in sounds.json, skipped" % sid)
            continue
        ch = 1 if spec["mono"] else 2
        dst_dir = os.path.join(OUT, sid)
        os.makedirs(dst_dir, exist_ok=True)
        for name in sorted(n for n in os.listdir(src_dir) if n.lower().endswith(AUDIO_EXT)):
            src = os.path.join(src_dir, name)
            dst = os.path.join(dst_dir, os.path.splitext(name)[0] + ".wav")
            if not args.force and os.path.exists(dst) and os.path.getmtime(dst) >= os.path.getmtime(src):
                skipped += 1
                continue
            s = decode(src, ch, spec.get("fx"))
            out = make_loop(s, ch) if spec["loop"] else one_shot(s, ch)
            if out is None:
                print("! %s: silent, skipped" % name)
                dropped += 1
                continue
            write_wav(dst, out, ch)
            done += 1
            print("  %-36s %5.2fs %s" % (name, len(out) / ch / RATE, "loop" if spec["loop"] else ""))
    print("Processed %d, up to date %d, silent %d. Next: python Tools/Audio/review.py" % (done, skipped, dropped))


if __name__ == "__main__":
    main()
