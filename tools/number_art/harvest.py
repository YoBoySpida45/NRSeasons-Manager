#!/usr/bin/env python3
"""Harvest real car-number artwork for NR2003 Season Manager.

Sources (see THIRD_PARTY_NOTICES.md):
  aa      The Asphalt Archives Cup season pages (www.asphaltarchives.com/<year>cup): one transparent PNG per car.
  ber     Big Evil Racing NR2003 number sets (bigevilracing.com, Cup / O'Reilly / Truck, current + historical):
          a zip or rar with a layered PSD; the number layers are composited without the background and watermark.
  direct  direct_png_url column of data/numbers/nascar_number_artwork_partial_2007-2026.csv.

Every image is trimmed to its visible pixels, scaled to fit 320x200 and saved as a palette PNG with alpha in
assets/NumberArt/<art_id>.png; data/numbers/number_art_manifest.csv lists each one with series, number, team,
season(s) and source URLs. Needs Python 3.10+, Pillow and psd-tools (pip install psd-tools). Uses curl and bsdtar (libarchive-tools,
for the rar archives). Re-running "ber" only downloads sets that are not in the manifest yet.

  python3 tools/number_art/harvest.py --repo . aa ber direct
"""
import argparse, csv, hashlib, html, io, json, os, re, subprocess, sys, tempfile, time, urllib.parse, zipfile
from concurrent.futures import ThreadPoolExecutor
from PIL import Image

UA = "NR2003SeasonManager-art-harvester/1.0 (personal sim-racing tool)"
MAX_W, MAX_H = 320, 200
YEARS = range(2006, 2027)
BER_CATS = {  # category -> series
    "15-cup-series": "Cup", "58-historical": "Cup",
    "53-o-reilly-auto-parts-series": "Nxs", "57-historical": "Nxs",
    "64-craftsman-truck-series": "Truck", "65-historical": "Truck",
}
FIELDS = ["art_id", "file", "series", "number", "team", "design_year", "seasons", "variant", "source", "title", "image_url", "page_url"]


def curl(url, binary=True, tries=4):
    for i in range(tries):
        p = subprocess.run(["curl", "-sS", "-L", "--fail", "--max-time", "180", "-A", UA, "-H", "Accept: image/png,image/*;q=0.9,*/*;q=0.8", url], capture_output=True)
        if p.returncode == 0 and p.stdout:
            return p.stdout if binary else p.stdout.decode("utf-8", "replace")
        time.sleep(2 ** i)
    raise RuntimeError(f"download failed: {url}: {p.stderr.decode(errors='replace').strip()}")


def normalize(im: Image.Image):
    """Trim to visible pixels, fit MAX_W x MAX_H, palette PNG with alpha. None if the image has no transparency."""
    im = im.convert("RGBA")
    alpha = im.getchannel("A")
    if alpha.getextrema()[0] > 200:
        return None  # opaque background: not a cut-out number
    box = alpha.point(lambda a: 255 if a > 8 else 0).getbbox()
    if not box:
        return None
    im = im.crop(box)
    scale = min(MAX_W / im.width, MAX_H / im.height, 1.0)
    if scale < 1.0:
        im = im.resize((max(1, round(im.width * scale)), max(1, round(im.height * scale))), Image.LANCZOS)
    q = im.quantize(colors=256, method=Image.Quantize.FASTOCTREE)
    buf = io.BytesIO()
    q.save(buf, "PNG", optimize=True)
    return buf.getvalue(), im.size


def slug(s):
    return re.sub(r"[^A-Z0-9]+", "-", s.upper()).strip("-")[:40]


class Out:
    def __init__(self, repo):
        self.dir = os.path.join(repo, "assets", "NumberArt")
        self.manifest = os.path.join(repo, "data", "numbers", "number_art_manifest.csv")
        os.makedirs(self.dir, exist_ok=True)
        self.rows = {}
        if os.path.exists(self.manifest):
            with open(self.manifest, encoding="utf-8") as f:
                for r in csv.DictReader(f):
                    self.rows[r["art_id"]] = r

    def drop_source(self, source):
        for k in [k for k, r in self.rows.items() if r["source"] == source]:
            del self.rows[k]

    def add(self, row, png):
        path = os.path.join(self.dir, row["art_id"] + ".png")
        with open(path, "wb") as f:
            f.write(png)
        row["file"] = "assets/NumberArt/" + row["art_id"] + ".png"
        self.rows[row["art_id"]] = {k: str(row.get(k, "")) for k in FIELDS}

    def save(self):
        with open(self.manifest, "w", encoding="utf-8", newline="") as f:
            w = csv.DictWriter(f, FIELDS)
            w.writeheader()
            for r in sorted(self.rows.values(), key=lambda r: (r["series"], r["number"].zfill(3), r["design_year"], r["art_id"])):
                w.writerow(r)


def harvest_aa(out: Out):
    """The Asphalt Archives: one page per Cup season; each car's number image links to its team page."""
    images = {}  # image url -> {number, team, seasons}
    for y in YEARS:
        page = f"https://www.asphaltarchives.com/{y}cup"
        s = curl(page, binary=False)
        linked = dict((u, h) for h, u in re.findall(r'<a[^>]+href="(/[^"]*)"[^>]*>\s*<img[^>]+data-src="(https://images\.squarespace-cdn\.com/[^"]+)"', s))
        for u in dict.fromkeys(re.findall(r'data-src="(https://images\.squarespace-cdn\.com/[^"]+)"', s)):
            stem = urllib.parse.unquote_plus(u.rsplit("/", 1)[1]).rsplit(".", 1)[0]
            m = re.match(r"^(\d{1,3})([A-Za-z]?)\s*[-_ ]+\s*((?:19|20)\d\d)", stem)
            if not m:
                continue
            team = re.sub(r"^\d+-", "", linked.get(u, "").strip("/")).replace("-", " ").title()
            e = images.setdefault(u, {"number": m.group(1), "variant": m.group(2).lower(), "design_year": m.group(3), "team": team, "seasons": [], "page": page})
            e["seasons"].append(y)
            if team and not e["team"]:
                e["team"] = team
        print(f"aa {y}: {len(images)} images so far", file=sys.stderr)
    out.drop_source("asphaltarchives")

    def one(item):
        u, e = item
        try:
            got = normalize(Image.open(io.BytesIO(curl(u + "?format=500w"))))
        except Exception as ex:  # noqa: BLE001
            return u, None, str(ex)
        return u, got, None

    with ThreadPoolExecutor(6) as ex:
        for u, got, err in ex.map(one, images.items()):
            e = images[u]
            if not got:
                print(f"aa skip {u}: {err or 'no transparency'}", file=sys.stderr)
                continue
            h = hashlib.sha1(u.encode()).hexdigest()[:6]
            art_id = f"AA-CUP-{e['number']}{e['variant'].upper()}-{e['design_year']}-{h}"
            out.add({"art_id": art_id, "series": "Cup", "number": e["number"], "team": e["team"], "design_year": e["design_year"],
                     "seasons": ";".join(map(str, sorted(set(e["seasons"])))), "variant": e["variant"], "source": "asphaltarchives",
                     "title": f"#{e['number']} {e['team']} ({e['design_year']} design)", "image_url": u, "page_url": e["page"]}, got[0])


def ber_list():
    items = []
    for cat in BER_CATS:
        seen, start = set(), 0
        while True:
            s = curl(f"https://bigevilracing.com/index.php/downloads/viewcategory/{cat}?limit=30&start={start}", binary=False)
            found = [(i, html.unescape(t).strip()) for i, t in re.findall(r'href="/index.php/downloads/viewdownload/([^"]+)"[^>]*>([^<]+)<', s) if i.startswith(cat + "/")]
            new = [x for x in found if x[0] not in seen]
            if not new:
                break
            for i, t in new:
                seen.add(i)
                shot = re.search(r'href="/index.php/downloads/viewdownload/' + re.escape(i) + r'".{0,1500}?(https://bigevilracing\.com/images/jdownloads/screenshots/[^"\']+)', s, re.S)
                items.append({"cat": cat, "id": i, "title": t, "shot": shot.group(1) if shot else ""})
            start += 30
    return items


def parse_ber_title(t):
    t = re.sub(r"^((?:19|20)\d\d)\s*-\s*(.*)$", r"\2 - \1", t)  # "2025 - Haas Factory Team Numbers"
    m = re.match(r"^#?(\d{1,3})\s*[-–]?\s*(.*?)\s*[-–]\s*((?:19|20)\d\d)\b\s*(.*)$", t)
    if not m:
        m2 = re.match(r"^#?(\d{1,3})\s+(.*?)\s+((?:19|20)\d\d)\s*(.*)$", t)  # "52 Gase 2013"
        m = m2
    if not m:
        return None
    special = re.search(r"\s*-\s*((?:Retro|Dega|Conway|Ole' Blue).*)$", m.group(2))
    team = m.group(2)[:special.start()].strip(" -") if special else m.group(2).strip(" -")
    extra = " ".join(x for x in [special.group(1) if special else "", (m.group(4) or "").strip(" ()-")] if x)
    return m.group(1), team, int(m.group(3)), extra


def psd_number(data: bytes):
    """Composite a BER number-set PSD without its background and watermark layers."""
    from psd_tools import PSDImage
    psd = PSDImage.open(io.BytesIO(data))
    W, H = psd.size
    canvas = Image.new("RGBA", (W, H), (0, 0, 0, 0))
    for layer in psd:
        name = (layer.name or "").strip().lower()
        if not layer.visible or name in ("background", "ber", "watermark", "bg") or "bigevil" in name.replace(" ", "") or "big evil" in name:
            continue
        if layer.kind == "pixel" and layer.bbox == (0, 0, W, H) and name.startswith(("layer", "back")):
            continue  # full-canvas fill
        try:
            img = layer.composite()
        except Exception:  # noqa: BLE001
            continue
        if img is None:
            continue
        x, y = layer.offset if layer.kind != "group" else (layer.bbox[0], layer.bbox[1])
        canvas.alpha_composite(img.convert("RGBA"), (max(0, x), max(0, y)))
    return canvas


def harvest_ber(out: Out, cache):
    items = ber_list()
    print(f"ber: {len(items)} number sets listed", file=sys.stderr)
    os.makedirs(cache, exist_ok=True)

    def art_id_of(it, num, year):
        ident = it["id"].split("/", 1)[1].split("-", 1)[0]
        return f"BER-{BER_CATS[it['cat']].upper()}-{num}-{year}-{ident}"

    listed = set()
    for it in items:
        p = parse_ber_title(it["title"])
        if p and p[2] in YEARS:
            k = art_id_of(it, p[0], p[2])
            listed.add(k)
            if k in out.rows:  # refresh parsed fields of sets harvested earlier
                out.rows[k].update(team=p[1], variant=p[3], title=it["title"])
    for k in [k for k, r in out.rows.items() if r["source"] == "bigevilracing" and k not in listed]:
        del out.rows[k]

    def unpack(data):
        """(name, bytes) of every file in a zip / rar / 7z archive (bsdtar handles all of them)."""
        with tempfile.TemporaryDirectory(dir=cache) as tmp:
            arc = os.path.join(tmp, "archive.bin")
            with open(arc, "wb") as f:
                f.write(data)
            dest = os.path.join(tmp, "x")
            os.makedirs(dest)
            subprocess.run(["bsdtar", "-xf", arc, "-C", dest], check=True, capture_output=True)
            for root, _, files in os.walk(dest):
                for fn in files:
                    with open(os.path.join(root, fn), "rb") as f:
                        yield fn, f.read()

    def one(it):
        parsed = parse_ber_title(it["title"])
        if not parsed:
            return it, None, "title not parsed"
        num, team, year, extra = parsed
        if year not in YEARS:
            return it, None, "outside 2006-2026"
        if art_id_of(it, num, year) in out.rows and os.path.exists(os.path.join(out.dir, art_id_of(it, num, year) + ".png")):
            return it, None, "already harvested"
        try:
            files = list(unpack(curl("https://bigevilracing.com/index.php/downloads/finish/" + it["id"])))
        except Exception as ex:  # noqa: BLE001
            return it, None, f"download: {ex}"
        best = None
        for n, data in files:
            low = n.lower()
            try:
                if low.endswith(".psd"):
                    img = psd_number(data)
                elif low.endswith((".png", ".tga")):
                    img = Image.open(io.BytesIO(data))
                else:
                    continue
                got = normalize(img)
            except Exception as ex:  # noqa: BLE001
                got = None
                print(f"ber {it['id']} {n}: {ex}", file=sys.stderr)
            if got and (best is None or got[1][0] * got[1][1] > best[1][0] * best[1][1]):
                best = got
        if not best:
            return it, None, "no usable layer"
        return it, (num, team, year, extra, best), None

    with ThreadPoolExecutor(4) as ex:
        for it, res, err in ex.map(one, items):
            if not res:
                if err not in ("outside 2006-2026", "already harvested"):
                    print(f"ber skip {it['id']} ({it['title']}): {err}", file=sys.stderr)
                continue
            num, team, year, extra, got = res
            series = BER_CATS[it["cat"]]
            art_id = art_id_of(it, num, year)
            out.add({"art_id": art_id, "series": series, "number": num, "team": team, "design_year": year, "seasons": "",
                     "variant": extra, "source": "bigevilracing", "title": it["title"],
                     "image_url": "https://bigevilracing.com/index.php/downloads/finish/" + it["id"],
                     "page_url": "https://bigevilracing.com/index.php/downloads/viewdownload/" + it["id"]}, got[0])


def harvest_direct(out: Out, repo):
    out.drop_source("artwork_csv")
    with open(os.path.join(repo, "data", "numbers", "nascar_number_artwork_partial_2007-2026.csv"), encoding="utf-8-sig") as f:
        for r in csv.DictReader(f):
            u = r["direct_png_url"].strip()
            if not u:
                continue
            got = normalize(Image.open(io.BytesIO(curl(u + ("&" if "?" in u else "?") + "format=500w"))))
            if not got:
                print(f"direct skip {u}", file=sys.stderr)
                continue
            s = r["series"]
            series = "Cup" if s.startswith("Cup") else "Truck" if s.startswith("Truck") else "Nxs"
            out.add({"art_id": f"CSV-{r['record_id']}", "series": series, "number": r["number"], "team": r["team"],
                     "design_year": r["artwork_reference_year"], "seasons": "", "variant": "", "source": "artwork_csv",
                     "title": r["design_label"], "image_url": u, "page_url": r["artwork_source_or_lookup_url"]}, got[0])


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--repo", default=".")
    ap.add_argument("--cache", default=os.path.join(tempfile.gettempdir(), "nr2003-art-cache"))
    ap.add_argument("sources", nargs="+", choices=["aa", "ber", "direct"])
    a = ap.parse_args()
    out = Out(a.repo)
    for s in a.sources:
        {"aa": lambda: harvest_aa(out), "ber": lambda: harvest_ber(out, a.cache), "direct": lambda: harvest_direct(out, a.repo)}[s]()
        out.save()
    print(f"manifest: {len(out.rows)} images", file=sys.stderr)


if __name__ == "__main__":
    main()
