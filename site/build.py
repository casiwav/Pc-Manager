"""Builds the static site (site/dist) from site/src. Standard library only.

    python site/build.py

Copy lives in src/content.json, one object per language. Versions, sizes and hashes come from
src/release.json, which the server refreshes hourly from GitHub (see site/deploy).
"""
import hashlib, html, json, re, shutil
from pathlib import Path

ROOT = Path(__file__).resolve().parent
SRC, DIST = ROOT / "src", ROOT / "dist"
ORIGIN = "https://fosheptic.xyz"
LANGS = {"en": "/", "tr": "/tr/"}


def inline(text):
    text = html.escape(text, quote=False)
    text = re.sub(r"`([^`]+)`", r"<code>\1</code>", text)
    text = re.sub(r"\*\*(.+?)\*\*", r"<strong>\1</strong>", text)
    return re.sub(r"\[([^\]]+)\]\((https://[^)\s]+)\)", r'<a href="\2">\1</a>', text)


def number(version):
    return tuple(map(int, version.split(".")))


def changelog(released):
    """Yields (version, date, {lang: [items]}) from CHANGELOG.md, without versions nobody can download yet."""
    text = (ROOT.parent / "CHANGELOG.md").read_text("utf-8")
    for block in re.split(r"^## ", text, flags=re.M)[1:]:
        head, body = block.split("\n", 1)
        version = re.search(r"v?(\d+(?:\.\d+)+)", head).group(1)
        if number(version) > number(released): continue
        body = body.split("\n### Details", 1)[0]  # the full list stays on GitHub
        date = re.search(r"\d{4}-\d\d-\d\d", head)
        items, lang = {"en": [], "tr": []}, "en"
        for line in body.splitlines():
            line = line.strip()
            if line in ("### English", "**EN**"): lang = "en"
            elif line in ("### Türkçe", "**TR**"): lang = "tr"
            elif re.match(r"[-•*] ", line): items[lang].append(line[2:].strip())
        yield version, date and date.group(0), items


def render(template, ctx):
    def each(m):
        rows = ctx[m.group(1)]
        return "".join(render(m.group(2), {**ctx, **(r if isinstance(r, dict) else {"it": r}), "n": i}) for i, r in enumerate(rows))
    template = re.sub(r"\{\{#(\w+)\}\}(.*?)\{\{/\1\}\}", each, template, flags=re.S)

    def value(m):
        raw, key = m.group(1), m.group(2)
        if key not in ctx: raise KeyError(f"missing content key: {key}")
        return str(ctx[key]) if raw else inline(str(ctx[key]))
    return re.sub(r"\{\{(=?)(\w+)\}\}", value, template)


def main():
    if DIST.exists():
        for child in DIST.iterdir():
            shutil.rmtree(child) if child.is_dir() else child.unlink()
    DIST.mkdir(exist_ok=True)
    content = json.loads((SRC / "content.json").read_text("utf-8"))
    release = json.loads((SRC / "release.json").read_text("utf-8"))
    shutil.copytree(SRC / "assets", DIST / "assets")
    for name in ("favicon.ico", "og-image.jpg"):
        shutil.move(DIST / "assets" / name, DIST / name)
    shutil.copy(SRC / "release.json", DIST / "release.json")

    # Content hashes in the names: browsers may keep a file for good, and never show an old picture in a new page
    stamp = {}
    def stamped(text):
        for old, new in stamp.items(): text = text.replace("/assets/" + old, "/assets/" + new)
        return text
    for f in [f for kind in ("*.webp", "*.bin", "*.css", "*.js") for f in sorted((DIST / "assets").rglob(kind))]:
        if f.suffix == ".css": f.write_text(stamped(f.read_text("utf-8")), "utf-8", newline="\n")
        new = f"{f.stem}.{hashlib.sha256(f.read_bytes()).hexdigest()[:10]}{f.suffix}"
        f.rename(f.with_name(new)); stamp[f.relative_to(DIST / "assets").as_posix()] = f.with_name(new).relative_to(DIST / "assets").as_posix()

    layout = (SRC / "layout.html").read_text("utf-8")
    pages = {"": "home.html", "changelog/": "changelog.html", "privacy/": "privacy.html"}
    urls = []
    for lang, base in LANGS.items():
        other = "tr" if lang == "en" else "en"
        for path, file in pages.items():
            c = {**content["shared"], **content[lang]}
            key = path.strip("/") or "home"
            notes = [{"version": v, "date": d or "", "items": "".join(f"<li>{inline(i)}</li>" for i in it[lang])} for v, d, it in changelog(release["version"])]
            ctx = {**c, **release, "size_mb": round(release["size"] / 1e6), "lang": lang, "other": other,
                   "base": base, "alt": LANGS[other] + path, "origin": ORIGIN, "url": ORIGIN + base + path,
                   "url_en": ORIGIN + "/" + path, "url_tr": ORIGIN + "/tr/" + path,
                   "title": c["title_" + key], "description": c["desc_" + key], "page": key, "notes": notes}
            ctx["hubs"] = [{**h, "points": "".join(f"<li>{inline(p)}</li>" for p in h["points"]),
                            "crop": [{}] if h["shot"] != "theme" else [], "swatches": [{}] if h["shot"] == "theme" else []} for h in c["hubs"]]
            ctx["footer"] = render((SRC / "footer.html").read_text("utf-8"), ctx)
            ctx["outside"] = [] if key == "home" else [{}]        # the home page carries it inside its last section
            body = render((SRC / file).read_text("utf-8"), ctx)
            out = stamped(render(layout, {**ctx, "body": body}))
            target = DIST / base.strip("/") / path / "index.html"
            target.parent.mkdir(parents=True, exist_ok=True)
            target.write_text(out, "utf-8", newline="\n"); urls.append(ctx["url"])
    missing = stamped((SRC / "404.html").read_text("utf-8"))
    (DIST / "404.html").write_text(missing, "utf-8", newline="\n")
    (DIST / "robots.txt").write_text(f"User-agent: *\nAllow: /\nSitemap: {ORIGIN}/sitemap.xml\n", "utf-8")
    (DIST / "sitemap.xml").write_text('<?xml version="1.0" encoding="UTF-8"?>\n<urlset xmlns="http://www.sitemaps.org/schemas/sitemap/0.9">'
        + "".join(f"<url><loc>{u}</loc></url>" for u in urls) + "</urlset>\n", "utf-8")
    print(f"{len(urls)} pages -> {DIST}")


if __name__ == "__main__":
    main()
