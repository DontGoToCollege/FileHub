"""Convert, headless: makes small files of every kind, converts them with a debug build and compares what comes out by FFmpeg's own eyes.
convert.py <FileHub.exe> <FileHub-Library> <empty work folder> [pictures|sound|video|names|stop]...
Cancels and kills at every stage are in "stop". The work folder is the caller's to delete."""
import hashlib, os, re, struct, subprocess, sys, zlib, json, glob

exe, lib, work = map(os.path.abspath, sys.argv[1:4])
parts = sys.argv[4:] or ["pictures", "sound", "video", "names", "stop"]
FF, PROBE = os.path.join(lib, "ffmpeg", "ffmpeg.exe"), os.path.join(lib, "ffmpeg", "ffprobe.exe")
env = dict(os.environ, FILEHUB_INSTANCE="convert-" + parts[0], FILEHUB_DATA=os.path.join(work, "data"), FILEHUB_LIBRARY=lib)
bad = 0

def ff(*a, binary=False):
    r = subprocess.run([FF, "-y", "-nostdin", "-v", "error", *map(str, a)], capture_output=True)
    if r.returncode: raise SystemExit("ffmpeg " + " ".join(map(str, a)) + "\n" + r.stderr.decode(errors="replace"))
    return r.stdout
def probe(f):
    r = subprocess.run([PROBE, "-v", "error", "-print_format", "json", "-show_format", "-show_streams", "-show_chapters", f], capture_output=True)
    return json.loads(r.stdout or b"{}")
def convert(fmt, *files, opts=()):
    subprocess.run([exe, "--test", *opts, "--convert", fmt, *files], env=env, stdout=subprocess.DEVNULL, timeout=300)
    p = os.path.join(work, "data", "convert-report.txt")
    if not os.path.exists(p): return ["KILLED"], [], [], []
    t = open(p, encoding="utf-8-sig").read().splitlines(); os.remove(p)
    pick = lambda k: [l[len(k):] for l in t if l.startswith(k)]
    return t, pick("made: "), pick("left: "), pick("note: ")
def must(what, ok, more=""):
    global bad
    if not ok: bad += 1
    print(("ok   " if ok else "BAD  ") + what + ("" if ok else "   " + str(more)[:600]), flush=True)
def folder(name):
    d = os.path.join(work, name); os.makedirs(d, exist_ok=True); return d
def rgba(f):
    s = probe(f)["streams"][0]; w, h = s["width"], s["height"]
    p = ff("-i", f, "-frames:v", 1, "-f", "rawvideo", "-pix_fmt", "rgba", "-")
    return w, h, lambda x, y: tuple(p[(y * w + x) * 4:(y * w + x) * 4 + 4])
def near(a, b, by=12): return all(abs(x - y) <= by for x, y in zip(a, b))
def sha(f): return hashlib.sha256(open(f, "rb").read()).hexdigest()
def temps(d): return [f for f in glob.glob(d + "/**/*", recursive=True) if f.endswith(".fhpart") or ".cropping-" in f]

# ------------------------------------------------------------------ pictures
W, H = 96, 64
RED, GREEN, BLUE, YELLOW = (220, 30, 30), (30, 200, 40), (30, 40, 210), (230, 220, 40)
def quarters(alpha=255):
    out = bytearray()
    for y in range(H):
        for x in range(W):
            c = (RED if x < W // 2 else GREEN) if y < H // 2 else (BLUE if x < W // 2 else YELLOW)
            out += bytes((*c, alpha if y >= H // 2 and x >= W // 2 else 255))
    return bytes(out)
def raw(to, data, *args, pix="rgba"):
    p = to + ".raw"; open(p, "wb").write(data)
    ff("-f", "rawvideo", "-pix_fmt", pix, "-s", f"{W}x{H}", "-i", p, *args, to); os.remove(p); return to
def exif(turn):
    def entry(tag, typ, n, v): return struct.pack("<HHI", tag, typ, n) + v
    make, date = b"TestCam\0", b"2019:03:04 05:06:07\0"
    base = 8 + 2 + 3 * 12 + 4
    ifd = struct.pack("<H", 3) + entry(0x10F, 2, len(make), struct.pack("<I", base)) + entry(0x112, 3, 1, struct.pack("<HH", turn, 0)) + entry(0x8769, 4, 1, struct.pack("<I", base + 8)) + struct.pack("<I", 0)
    sub = struct.pack("<H", 2) + entry(0x9003, 2, len(date), struct.pack("<I", base + 8 + 2 + 24 + 4)) + entry(0xA001, 3, 1, struct.pack("<HH", 1, 0)) + struct.pack("<I", 0)
    return b"II*\0" + struct.pack("<I", 8) + ifd + make + sub + date
def icc():   # a wide gamut (Adobe RGB's primaries), gamma 2.2
    s15 = lambda v: struct.pack(">i", round(v * 65536))
    xyz = lambda *v: b"XYZ \0\0\0\0" + b"".join(map(s15, v))
    text = b"Test wide\0"
    tags = {b"desc": b"desc\0\0\0\0" + struct.pack(">I", len(text)) + text + b"\0" * 78, b"cprt": b"text\0\0\0\0none\0", b"wtpt": xyz(0.9642, 1, 0.8249),
            b"rXYZ": xyz(0.60974, 0.31111, 0.01947), b"gXYZ": xyz(0.20528, 0.62567, 0.06087), b"bXYZ": xyz(0.14919, 0.06322, 0.74457),
            **{k: b"curv\0\0\0\0" + struct.pack(">IH", 1, 563) for k in (b"rTRC", b"gTRC", b"bTRC")}}
    at = 128 + 4 + 12 * len(tags); table, body = b"", b""
    for k, v in tags.items():
        v += b"\0" * (-len(v) % 4); table += k + struct.pack(">II", at + len(body), len(v)); body += v
    head = struct.pack(">I4sI4s4s4s", at + len(body), b"none", 0x02100000, b"mntr", b"RGB ", b"XYZ ") + struct.pack(">6H", 2019, 1, 1, 0, 0, 0) + b"acsp" + b"\0" * 28 + s15(0.9642) + s15(1) + s15(0.8249)
    return head.ljust(128, b"\0") + struct.pack(">I", len(tags)) + table + body
def into_jpeg(f, *segments):
    d = open(f, "rb").read()
    open(f, "wb").write(d[:2] + b"".join(b"\xff" + bytes((m,)) + struct.pack(">H", len(s) + 2) + s for m, s in segments) + d[2:])
def into_heif(f, ex, prof):
    """an AVIF from FFmpeg, rebuilt with camera data and a colour profile (what a phone's HEIC has)"""
    d = open(f, "rb").read()
    def boxes(b, at=0):
        while at + 8 <= len(b): n = struct.unpack(">I", b[at:at + 4])[0]; yield b[at + 4:at + 8], b[at + 8:at + n]; at += n
    box = lambda t, b: struct.pack(">I", len(b) + 8) + t + b
    top = dict(boxes(d)); meta = dict(boxes(top[b"meta"], 4)); image = top[b"mdat"]
    block = struct.pack(">I", 6) + b"Exif\0\0" + ex
    iinf = meta[b"iinf"]; items = [box(t, b) for t, b in boxes(iinf, 6)] + [box(b"infe", b"\x02\0\0\x01" + struct.pack(">HH", 9, 0) + b"Exif\0")]
    props = dict(boxes(meta[b"iprp"])); ipco = b"".join(box(t, b"prof" + prof if t == b"colr" else b) for t, b in boxes(props[b"ipco"]))
    def build(at):
        loc = b"\0\0\0\0\x44\0" + struct.pack(">H", 2) + struct.pack(">HHHII", 1, 0, 1, at, len(image)) + struct.pack(">HHHII", 9, 0, 1, at + len(image), len(block))
        m = b"\0\0\0\0" + b"".join(box(t, {b"iloc": loc, b"iinf": b"\0\0\0\0" + struct.pack(">H", len(items)) + b"".join(items), b"iprp": box(b"ipco", ipco) + box(b"ipma", props[b"ipma"])}.get(t, b)) for t, b in boxes(top[b"meta"], 4))
        return box(b"ftyp", top[b"ftyp"]) + box(b"meta", m)
    head = build(0); open(f, "wb").write(build(len(head) + 8) + box(b"mdat", image + block))
def exif_of(f):
    d = open(f, "rb").read(); i = d.find(b"II*\0\x08\0\0\0")
    if i < 0: return None
    n = struct.unpack("<H", d[i + 8:i + 10])[0]; tags = {}
    for k in range(n): t, y, c, v = struct.unpack("<HHII", d[i + 10 + k * 12:i + 22 + k * 12]); tags[t] = v & 0xFFFF if y == 3 else v
    return tags.get(0x112), b"TestCam" in d[i:i + 400], b"2019:03:04 05:06:07" in d[i:i + 400]
def icc_of(f):
    d = open(f, "rb").read(); i = d.find(b"iCCP")
    if i > 0: n = struct.unpack(">I", d[i - 4:i])[0]; c = d[i + 4:i + 4 + n]; return zlib.decompress(c[c.index(b"\0") + 2:])
    i = d.find(b"acsp"); return d[i - 36:i - 36 + struct.unpack(">I", d[i - 36:i - 32])[0]] if i > 0 else None
def corners(f, turned=False, last=None, by=14):
    w, h, at = rgba(f)
    want = [RED, GREEN, BLUE, last or YELLOW] if not turned else [BLUE, RED, last or YELLOW, GREEN]
    got = [at(w // 4, h // 4), at(w * 3 // 4, h // 4), at(w // 4, h * 3 // 4), at(w * 3 // 4, h * 3 // 4)]
    return (w, h) == ((H, W) if turned else (W, H)) and all(near(g, (*c, 255) if len(c) == 3 else c, by) for g, c in zip(got, want)), (w, h, got)

def pictures():
    d = folder("pictures"); P = lambda n: os.path.join(d, n)
    clear = raw(P("clear.png"), quarters(0)); solid = raw(P("solid.png"), quarters())
    photo = raw(P("photo.jpg"), quarters(), "-q:v", 2, "-pix_fmt", "yuvj444p"); into_jpeg(photo, (0xE1, b"Exif\0\0" + exif(6)), (0xE2, b"ICC_PROFILE\0\x01\x01" + icc()))
    kinds = [solid, photo, clear]; plain = raw(P("plain.jpg"), quarters(), "-q:v", 2, "-pix_fmt", "yuvj444p"); into_jpeg(plain, (0xE1, b"Exif\0\0" + exif(8))); kinds.append(plain)   # no profile, as most cameras write it
    for e in ("bmp", "tga", "tiff", "qoi", "jxl"): kinds.append(raw(P("other." + e), quarters(), *(["-distance", 0] if e == "jxl" else [])))
    kinds.append(raw(P("deep.png"), quarters(), "-pix_fmt", "rgba64be"))
    kinds.append(raw(P("grey.png"), bytes(range(96)) * H, pix="gray"))
    phone = raw(P("phone.avif"), quarters(), "-c:v", "libaom-av1", "-still-picture", 1, "-crf", 5, "-pix_fmt", "yuv444p"); into_heif(phone, exif(1), icc()); kinds.append(phone)
    before = {f: sha(f) for f in kinds}
    for fmt in ("jpg", "png", "webp", "gif"):
        t, made, left, notes = convert(fmt, *kinds); must(f"to {fmt}", not left and not notes, t)
        for m in made:
            n = os.path.basename(m); b = n.split(".")[0].split(" ")[0]
            if b == "grey": w, h, at = rgba(m); must(f"  {n} greys", near(at(20, 5), (20, 20, 20, 255)) and near(at(90, 5), (90, 90, 90, 255)), at(20, 5)); continue
            if b in ("photo", "phone") and fmt == "gif": w, h, at = rgba(m); must(f"  {n} in sRGB", at(w * 3 // 4, h // 4)[0] > 240 if b == "photo" else at(w // 4, h // 4)[0] > 240, [at(w // 4, h // 4), at(w * 3 // 4, h // 4)]); continue
            if b == "phone": print("     phone.avif", rgba(m)[2](24, 16), "profile", icc_of(m) == icc()); must(f"  {n} camera data", exif_of(m) == (1, True, True), exif_of(m)); continue
            ok, got = corners(m, b == "photo", ((0, 0, 0, 0) if fmt == "gif" else None) if b == "clear" and fmt != "jpg" and fmt == "gif" else (255, 255, 255) if b == "clear" and fmt == "jpg" else None if b != "clear" else (0, 0, 0, 0)) if b != "clear" else (None, None)
            if b == "plain": w, h, at = rgba(m); ok = (w, h) == (H, W) and near(at(16, 24), (*GREEN, 255), 14) and near(at(48, 72), (*BLUE, 255), 14); got = (w, h, at(16, 24), at(48, 72))
            if b == "clear":
                w, h, at = rgba(m); c = at(80, 50); ok = near(c, (255, 255, 255, 255)) if fmt == "jpg" else c[3] == 0; ok = ok and near(at(20, 16), (*RED, 255)); got = c
            must(f"  {n} pixels", ok, got)
            if b == "photo": must(f"  {n} camera data, upright", exif_of(m) == (1, True, True), exif_of(m)); must(f"  {n} profile", icc_of(m) == icc())
    must("originals as they were", before == {f: sha(f) for f in kinds}); must("no temporary files", not temps(d), temps(d))
    # animations
    ff("-f", "lavfi", "-i", "color=black@0:s=120x80:r=10:d=1.2,format=rgba", "-f", "lavfi", "-i", "color=blue:s=30x30:r=10:d=1.2", "-filter_complex", "[0][1]overlay=x='t*70':y=10:format=auto,format=rgba,split[a][b];[a]palettegen=reserve_transparent=1[p];[b][p]paletteuse", "-loop", 2, P("moves.gif"))
    t, made, _, _ = convert("webp", P("moves.gif")); must("moving GIF to WebP", made and probe(made[0])["streams"][0]["codec_name"].startswith("webp") and open(made[0], "rb").read().count(b"ANMF") == 12, t)
    a = open(made[0], "rb").read(); must("  plays three times", struct.unpack("<H", a[a.index(b"ANIM") + 12:a.index(b"ANIM") + 14])[0] == 3)
    os.rename(made[0], P("moves2.webp")); t, made, _, _ = convert("gif", P("moves2.webp")); g = open(made[0], "rb").read()
    must("and back", probe(made[0])["format"]["duration"].startswith("1.2") and g[g.index(b"NETSCAPE2.0") + 13] == 2, t); must("  see-through", rgba(made[0])[2](110, 70)[3] == 0)
    for f in ("moves.gif", "moves2.webp"): t, made, _, _ = convert("png", P(f)); must(f"{f} to PNG: first frame", made and rgba(made[0])[0] == 120, t)
    # refused, with a reason
    cuts = []
    for f in (solid, photo, phone, P("solid.webp"), P("moves.gif"), P("other.tiff"), P("other.bmp"), P("other.jxl")):
        whole = open(f, "rb").read(); cuts.append(P("cut " + os.path.basename(f))); open(cuts[-1], "wb").write(whole[:len(whole) * 2 // 3])
    t, made, left, _ = convert("jpg", *cuts[:1], *cuts[2:]); t2, made2, left2, _ = convert("png", cuts[1]); print("    ", *left, *left2, *made, *made2, sep="\n     "); must("cut-off pictures refused", not made + made2, t)
    open(P("empty.png"), "wb").close(); open(P("text.bmp"), "wb").write(b"hello" * 50); open(P("camera.nef"), "wb").write(open(P("other.tiff"), "rb").read())
    t, made, left, _ = convert("jpg", P("empty.png"), P("text.bmp"), P("camera.nef"), P("not there.png")); print("    ", *left, *made, sep="\n     "); must("damaged pictures refused", len(left) == 4 and not temps(d), t)

# ------------------------------------------------------------------ sound
def sound():
    d = folder("sound"); P = lambda n: os.path.join(d, n)
    cover = raw(P("cover.png"), quarters()); tone = ["-f", "lavfi", "-i", "sine=440:d=5:r=44100"]; tags = ["-metadata", "title=Tïtle", "-metadata", "artist=Me", "-metadata", "album=Alb"]
    ff(*tone, "-ac", 2, *tags, P("plain.wav")); ff("-f", "lavfi", "-i", "sine=440:d=5:r=96000", "-ac", 2, "-c:a", "pcm_s24le", P("fine.wav")); ff("-f", "lavfi", "-i", "sine=440:d=5:r=88200", "-ac", 1, "-c:a", "pcm_f32le", P("float.wav"))
    ff("-f", "lavfi", "-i", "anullsrc=cl=5.1:r=48000:d=5", "-c:a", "flac", *tags, P("around.flac"))
    art = ["-i", cover, "-map", "0:a", "-map", "1:v", "-c:v", "copy", "-disposition:v", "attached_pic"]
    ff(*tone, *art, *tags, "-c:a", "flac", P("song.flac")); ff(*tone, *art, *tags, "-c:a", "libmp3lame", "-b:a", "128k", P("song.mp3")); ff(*tone, *art, *tags, "-c:a", "aac", P("song.m4a"))
    ff(*tone, *tags, "-c:a", "libvorbis", P("vorbis.ogg")); ff(*tone, *tags, "-c:a", "libopus", P("opus.opus")); ff(*tone, *tags, "-c:a", "wmav2", P("win.wma")); ff(*tone, *tags, P("apple.aiff")); ff(*tone, "-c:a", "aac", P("bare.aac"))
    files = [f for f in glob.glob(d + "/*") if not f.endswith("png")]; before = {f: sha(f) for f in files}
    for fmt, codec in (("mp3", "mp3"), ("flac", "flac"), ("wav", "pcm"), ("m4a", "aac")):
        t, made, left, notes = convert(fmt, *files); must(f"to {fmt}: {len(made)} files", not left and not notes and len(made) >= len(files) - 3, t)
        for m in made:
            p = probe(m); a = next(s for s in p["streams"] if s["codec_type"] == "audio"); n = os.path.basename(m); b = n.split(".")[0].split(" ")[0]
            have = {k.lower(): v for k, v in p["format"].get("tags", {}).items()}; picture = any(s["codec_type"] == "video" for s in p["streams"])
            rate = {"fine": 48000 if fmt == "mp3" else 96000, "float": 44100 if fmt == "mp3" else 88200, "around": 48000, "opus": 48000}.get(b, 44100)
            ok = a["codec_name"].startswith(codec) and int(a["sample_rate"]) == rate and abs(float(p["format"]["duration"]) - 5) < 0.2 and a["channels"] == ({"mp3": 2}.get(fmt, 6) if b == "around" else a["channels"])
            must(f"  {n} {a['codec_name']} {a['sample_rate']} {a['channels']} ch {int(p['format']['bit_rate']) // 1000}k", ok, p["format"])
            if b not in ("fine", "float", "bare"): must("    tags" + (", cover" if picture else ""), have.get("title") == "Tïtle" and (have.get("artist") == "Me" or b == "apple") and (picture or fmt == "wav" or b != "song"), have)
    must("bare AAC and M4A sound copied, not encoded again", ff("-i", P("bare.aac"), "-f", "md5", "-") == ff("-i", glob.glob(P("bare.m4a"))[0], "-f", "md5", "-"))
    must("originals as they were", before == {f: sha(f) for f in files}); must("no temporary files", not temps(d))
    w = open(P("plain.wav"), "rb").read(); open(P("cut.wav"), "wb").write(w[:len(w) // 3]); f = open(P("song.m4a"), "rb").read(); open(P("cut.m4a"), "wb").write(f[:len(f) // 2]); open(P("junk.ogg"), "wb").write(os.urandom(5000))
    t, made, left, notes = convert("mp3", P("cut.wav"), P("cut.m4a"), P("junk.ogg")); print("    ", *left, *notes, sep="\n     "); must("damaged sound refused, a short WAV named", len(left) == 2 and len(notes) == 1, t)

# ------------------------------------------------------------------ video
def video():
    d = folder("video"); P = lambda n: os.path.join(d, n)
    pic = ["-f", "lavfi", "-i", "testsrc2=s=640x360:r=25:d=4"]; tone = ["-f", "lavfi", "-i", "sine=440:d=4:r=48000"]
    open(P("s.srt"), "w").write("1\n00:00:00,500 --> 00:00:02,000\nHello there\n\n2\n00:00:02,500 --> 00:00:03,500\nBye\n")
    open(P("c.txt"), "w").write(";FFMETADATA1\ntitle=Film\n[CHAPTER]\nTIMEBASE=1/1000\nSTART=0\nEND=2000\ntitle=One\n[CHAPTER]\nTIMEBASE=1/1000\nSTART=2000\nEND=4000\ntitle=Two\n")
    h264 = ["-c:v", "libopenh264", "-b:v", "1M", "-pix_fmt", "yuv420p"]
    ff(*pic, *tone, *tone, "-i", P("s.srt"), "-i", P("c.txt"), "-map", 0, "-map", 1, "-map", 2, "-map", 3, "-map_metadata", 4, *h264, "-c:a:0", "aac", "-c:a:1", "libopus", "-c:s", "srt", "-metadata:s:a:0", "language=eng", "-metadata:s:a:1", "language=ger", P("film.mkv"))
    ff(*pic, *tone, "-c:v", "libvpx-vp9", "-b:v", "600k", "-c:a", "libopus", P("web.webm")); ff(*pic, *tone, "-c:v", "mpeg4", "-q:v", 4, "-c:a", "libmp3lame", P("old.avi")); ff(*pic, *tone, *h264, "-c:a", "aac", P("tv.ts"))
    ff("-f", "lavfi", "-i", "testsrc2=s=720x576:r=25:d=4,setfield=tff,setsar=16/15", *tone, "-c:v", "mpeg2video", "-flags", "+ildct+ilme", "-b:v", "5M", "-c:a", "mp2", P("dvd.mpg"))
    ff(*pic, *tone, *h264, "-c:a", "aac", P("flat.mov")); ff("-display_rotation", 90, "-i", P("flat.mov"), "-c", "copy", P("turned.mov"))
    ff(*pic, *h264, P("mute.mkv")); ff(*tone, "-c:a", "aac", P("only.mov")); os.remove(P("flat.mov"))
    ff(*pic, *tone, "-c:v", "wmv2", "-b:v", "1M", "-c:a", "wmav2", P("win.wmv")); ff("-f", "lavfi", "-i", "testsrc2=s=641x361:r=25:d=4", "-c:v", "ffv1", "-pix_fmt", "yuv444p", P("odd.mkv"))
    files = [P(n) for n in ("film.mkv", "web.webm", "old.avi", "tv.ts", "dvd.mpg", "turned.mov", "mute.mkv", "win.wmv", "odd.mkv")]
    r = subprocess.run([FF, "-y", "-nostdin", "-v", "error", "-f", "lavfi", "-i", "testsrc2=s=1280x720:r=25:d=4,format=p010le,setparams=color_primaries=bt2020:color_trc=smpte2084:colorspace=bt2020nc", "-c:v", "hevc_nvenc", "-profile:v", "main10", P("hdr.mkv")], capture_output=True)
    if r.returncode == 0:
        files.append(P("hdr.mkv")); ff("-i", P("hdr.mkv"), "-c:v", "libvpx-vp9", "-b:v", "1M", "-pix_fmt", "yuv420p10le", P("hdr9.webm")); files.append(P("hdr9.webm"))
    before = {f: sha(f) for f in files + [P("only.mov")]}
    t, made, left, notes = convert("mp4", *files, P("only.mov")); print("    ", t[0], *left, *notes, sep="\n     "); must("to mp4", len(left) == 1 and "only.mov" in left[0] and len(made) == len(files), t)
    for m, f in zip(made, files):
        p, q = probe(m), probe(f); v = next(s for s in p["streams"] if s["codec_type"] == "video"); u = next(s for s in q["streams"] if s["codec_type"] == "video"); kinds = [s["codec_type"][0] + ":" + s.get("codec_name", "?") for s in p["streams"]]
        n = os.path.basename(m); must(f"  {n} {u['codec_name']} → {kinds} {v['width']}x{v['height']} {v.get('sample_aspect_ratio')} {v['pix_fmt']} {int(p['format']['bit_rate']) // 1000}k", abs(float(p["format"]["duration"]) - float(q["format"]["duration"])) < 0.3)
        md5 = lambda x: ff("-i", x, "-map", "0:v:0", "-f", "md5", "-")
        if n in ("film.mp4", "tv.mp4", "mute.mp4", "turned.mp4", "hdr.mp4"): must("    picture copied exactly", md5(m) == md5(f))
        if n == "film.mp4":
            must("    chapters, languages, title", len(p["chapters"]) == 2 and [s["tags"]["language"] for s in p["streams"] if s["codec_type"] == "audio"] == ["eng", "ger"] and p["format"]["tags"]["title"] == "Film", p)
            must("    subtitles", b"Hello there" in ff("-i", m, "-map", "0:s:0", "-f", "srt", "-"))
        if n == "turned.mp4": must("    upright", any("rotation" in s for s in v.get("side_data_list", [])))
        if n == "hdr9.mp4": must("    still HDR", v.get("color_transfer") == "smpte2084" and "10" in v["pix_fmt"], v)
        if n == "dvd.mp4": must("    not combed, shape kept", v.get("field_order") in ("progressive", None) and v["sample_aspect_ratio"] == "16:15", v)
    for fmt, codec in (("mp3", "mp3"), ("m4a", "aac"), ("wav", "pcm_s16le"), ("flac", "flac")):
        t, made, left, notes = convert(fmt, P("film.mkv"), P("tv.ts"), P("web.webm"), P("win.wmv"), P("mute.mkv")); ok = len(made) == 4 and len(left) == 1 and "no sound" in left[0]
        for m in made: p = probe(m); ok = ok and [s["codec_name"] for s in p["streams"] if s["codec_type"] != "data"] == [codec] and abs(float(p["format"]["duration"]) - 4) < 0.3
        must(f"sound only: {fmt}", ok, t + [str(probe(m)["streams"]) for m in made]); print("    ", *notes, sep="\n     ")
    must("originals as they were", before == {f: sha(f) for f in before}); must("no temporary files", not temps(d))
    x = open(P("film.mkv"), "rb").read(); open(P("cut.mkv"), "wb").write(x[:len(x) // 2]); open(P("junk.mp4"), "wb").write(os.urandom(9000)); open(P("junk.avi"), "wb").write(os.urandom(9000)); open(P("code.ts"), "w").write("export const a = 1;\n" * 50)
    t, made, left, _ = convert("mp4", P("cut.mkv"), P("junk.avi"), P("code.ts")); print("    ", *left, *made, sep="\n     "); must("damaged video refused", len(left) == 3 and not made, t)

# ------------------------------------------------------------------ names, many files
def names():
    d = folder("names"); P = lambda n: os.path.join(d, n)
    one = raw(P("x.png"), quarters()); raw(P("x.bmp"), quarters()); open(P("x.jpg"), "w").write("mine"); os.makedirs(P("y.jpg")); raw(P("y.png"), quarters())
    data = open(one, "rb").read()
    odd = ["Ünï ☃ 日本 🎉.png", "a" * 251 + ".png", "two.dots.here.png", "it's %d & 100% [x].PNG"]
    for n in odd: open(P(n), "wb").write(data)
    deep = d
    for k in range(6): deep = os.path.join(deep, "f" * 60)
    os.makedirs("\\\\?\\" + deep); long = os.path.join(deep, "long.png"); open("\\\\?\\" + long, "wb").write(data)
    for fmt in ("jpg", "webp"):
        t, made, left, _ = convert(fmt, one, P("x.bmp"), P("y.png"), *map(P, odd), long); names = sorted(os.path.basename(m) for m in made)
        must(f"names to {fmt}", not left and len(made) == 8 and all(os.path.exists("\\\\?\\" + m) for m in made), t); print("    ", *(n[:60] for n in names), sep="\n     ")
    must("what had the name is untouched", open(P("x.jpg")).read() == "mine" and os.path.isdir(P("y.jpg")))
    must("both x's converted", all(os.path.exists(P(n)) for n in ("x (2).jpg", "x (3).jpg", "y (2).jpg")))
    ff("-f", "lavfi", "-i", "sine=440:d=2", P("Lied ☃ 🎉.wav")); open(P("b" * 251 + ".wav"), "wb").write(open(P("Lied ☃ 🎉.wav"), "rb").read())
    t, made, left, _ = convert("mp3", P("Lied ☃ 🎉.wav"), P("b" * 251 + ".wav")); must("names to mp3", len(made) == 2 and not left, t)
    many = folder("many"); photo = os.path.join(many, "p0.png"); ff("-f", "lavfi", "-i", "mandelbrot=s=1600x1200", "-frames:v", 1, photo); b = open(photo, "rb").read()
    for k in range(1, 200): open(os.path.join(many, f"p{k}.png"), "wb").write(b)
    t, made, left, _ = convert("jpg", *glob.glob(many + "/*.png")); must("200 pictures: " + t[0], len(made) == 200 and not left, t)
    must("no temporary files", not temps(work))

# ------------------------------------------------------------------ cancelled and killed
def stop():
    d = folder("stop"); P = lambda n: os.path.join(d, n)
    pics = []; ff("-f", "lavfi", "-i", "mandelbrot=s=1600x1200", "-frames:v", 1, P("a0.png")); b = open(P("a0.png"), "rb").read()
    for k in range(20): open(P(f"a{k}.png"), "wb").write(b); pics.append(P(f"a{k}.png"))
    ff("-f", "lavfi", "-i", "testsrc2=s=1280x720:r=30:d=40", "-f", "lavfi", "-i", "sine=440:d=40", "-c:v", "mpeg4", "-q:v", 3, "-c:a", "libmp3lame", P("v.avi")); ff("-f", "lavfi", "-i", "sine=440:d=1500", P("s.wav"))
    files = pics + [P("v.avi"), P("s.wav")]; before = {f: sha(f) for f in files}
    clean = lambda: [os.remove(f) for f in glob.glob(d + "/*") if f not in files]
    for fmt, what, stages in (("jpg", pics, ["planned", "recorded", "written:3", "placed:5"]), ("webp", pics, ["recorded", "written:3", "placed:5"]), ("mp4", [P("v.avi")], ["planned", "recorded", "working:2", "written"]), ("mp3", [P("s.wav")], ["working:2", "written"])):
        for s in stages:
            t, made, left, _ = convert(fmt, *what, opts=("--cancel-at", s)); there = [f for f in glob.glob(d + "/*") if f not in files]
            must(f"cancel {fmt} at {s}: {t[0]}", t[0].startswith("CANCELLED") and not temps(d) and sorted(there) == sorted(made) and len(made) + len(left) == len(what), t); clean()
    for fmt, what, s in (("jpg", pics, "placed:5"), ("mp4", [P("v.avi")], "working:2")):
        convert(fmt, *what, opts=("--stop-at", s)); there = [f for f in glob.glob(d + "/*") if f not in files]
        left = subprocess.run([exe, "--test", "--filework-left"], env=env, capture_output=True); print(f"     killed {fmt} at {s}: {len(there)} there, {len(temps(d))} temporary, told: {left.stdout.decode(errors='replace')[:150]!r}")
        busy = subprocess.run(["powershell", "-NoProfile", "-Command", "(Get-CimInstance Win32_Process -Filter \"name='ffmpeg.exe'\").CommandLine"], capture_output=True, text=True).stdout
        must("  FFmpeg went with it", d not in busy, busy); clean()
    must("originals as they were", before == {f: sha(f) for f in files})

for p in parts: print("==", p); globals()[p]()
print("ALL OK" if not bad else f"{bad} BAD"); sys.exit(bad > 0)
