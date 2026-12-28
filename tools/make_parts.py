"""Turn a full mod package into a small upload: only the chunks no published release has yet.

    python -I make_parts.py <package.bpmod> --base v0.3.2

make_mod.py --base does this itself; run it alone to redo an existing package. Reads the package and
the .index.json beside it, and writes next to them:

    <package>.bpdata      the new chunks, one after another (after an 8 byte header)
    <package>.parts.json  the index: every file, its chunks, and where each stretch of it is published

If the new chunks are too big for one GitHub file, the rest goes in <package>.bpdata2, .bpdata3, ...

Publish all of those, NOT the .bpmod. Every release named in Sources must stay on GitHub.

In the .parts.json, Sources lists {Name, Url, Size}; the empty Url is the release's own .bpdata. A
file's Parts is "source:offset:length,..." in file order. --base is the release to build on: its own
index says where all its chunks are, so older releases needn't be named.
"""
import argparse, hashlib, json, os, sys, urllib.request

REPOSITORY = "AustinZM/blank-project-mods"
FORMAT = 2
HEADER = b"BPDATA2\n"             # also keeps the file from being empty, which GitHub refuses
VOLUME = 1500 << 20               # GitHub refuses files of 2 GB and over


def fetch(url, method="GET"):
    request = urllib.request.Request(url, method=method, headers={"User-Agent": "BPModMaker"})
    return urllib.request.urlopen(request, timeout=60)


def parse_chunks(text):
    return [(name, int(size)) for name, size in (c.split(":") for c in text.split(",") if c)]


def load_base(tag):
    """(sources, {(chunk name, size): (source, offset)}) of a published release."""
    with fetch("https://api.github.com/repos/%s/releases/tags/%s" % (REPOSITORY, tag)) as r:
        assets = json.load(r)["assets"]

    def asset(ending):
        return next((x for x in assets if x["name"].endswith(ending)), None)

    index_asset, data_asset = asset(".parts.json"), asset(".bpdata")
    if not (index_asset and data_asset):
        index_asset, data_asset = asset(".index.json"), asset(".bpmod")
    if not (index_asset and data_asset):
        sys.exit("Release %s can't be built on: it has no index (0.3.2 is the first that can)." % tag)
    with fetch(index_asset["browser_download_url"]) as r:
        index = json.loads(r.read().decode("utf-8-sig"))

    own = dict(Name=data_asset["name"], Url=data_asset["browser_download_url"], Size=data_asset["size"])
    sources = [own if not s["Url"] else s for s in index.get("Sources") or [own]]
    for s in sources:
        with fetch(s["Url"], "HEAD") as r:
            if int(r.headers["Content-Length"]) != s["Size"]:
                sys.exit("%s isn't the size the index of %s says." % (s["Url"], tag))

    where = {}
    for f in index["Files"]:
        parts = [tuple(map(int, p.split(":"))) for p in f["Parts"].split(",") if p] if "Parts" in f \
            else [(0, f["DataOffset"], f["Size"])]
        part, used = 0, 0
        for name, size in parse_chunks(f["Chunks"]):
            while used == parts[part][2]:
                part, used = part + 1, 0
            source, offset, length = parts[part]
            assert used + size <= length, f["Path"]  # parts are joined whole chunks
            where.setdefault((name, size), (source, offset + used))
            used += size
    return sources, where


def make(package, base):
    stem = package[:-len(".bpmod")]
    with open(stem + ".index.json", encoding="utf-8-sig") as f:
        index = json.load(f)
    if base.lstrip("vV") == index["ModVersion"]:
        sys.exit("The base release has the version being made.")
    sources, where = load_base(base)
    own = len(sources)
    index_path = stem + ".parts.json"
    volumes = []     # the paths of this release's own data files

    def new_volume():
        volumes.append(stem + ".bpdata" + (str(len(volumes) + 1) if volumes else ""))
        file = open(volumes[-1] + ".part", "wb")
        file.write(HEADER)
        return file

    out = new_volume()
    with open(package, "rb") as raw:
        for f in index["Files"]:
            parts, at = [], f["DataOffset"]
            for name, size in parse_chunks(f["Chunks"]):
                if (name, size) not in where:
                    raw.seek(at)
                    piece = raw.read(size)
                    assert hashlib.sha256(piece).hexdigest()[:32] == name, f["Path"]
                    if out.tell() + size > VOLUME:
                        out.close()
                        out = new_volume()
                    where[name, size] = (own + len(volumes) - 1, out.tell())
                    out.write(piece)
                source, offset = where[name, size]
                if parts and parts[-1][0] == source and parts[-1][1] + parts[-1][2] == offset:
                    parts[-1][2] += size
                else:
                    parts.append([source, offset, size])
                at += size
            assert at == f["DataOffset"] + f["Size"], f["Path"]
            f["Parts"] = parts
            del f["DataOffset"]
    out.close()
    # The manager fills in the first one's address itself; the others need theirs, known before publishing.
    for i, path in enumerate(volumes):
        name = os.path.basename(path)
        url = "https://github.com/%s/releases/download/v%s/%s" % (REPOSITORY, index["ModVersion"], name) if i else ""
        sources.append(dict(Name=name, Url=url, Size=os.path.getsize(path + ".part")))
    new_size = sum(s["Size"] for s in sources[own:])
    own_names = {s["Name"] for s in sources[own:]}

    # Name only the releases this one really uses.
    used = sorted({p[0] for f in index["Files"] for p in f["Parts"]} | set(range(own, len(sources))))
    renumber = {old: new for new, old in enumerate(used)}
    sources = [sources[i] for i in used]
    for f in index["Files"]:
        for p in f["Parts"]:
            p[0] = renumber[p[0]]

    check(index, sources, os.path.dirname(os.path.abspath(package)), own_names)
    ranges = sum(len(f["Parts"]) for f in index["Files"])
    for f in index["Files"]:
        f["Parts"] = ",".join("%d:%d:%d" % tuple(p) for p in f["Parts"])
    index = dict(index, Format=FORMAT, Sources=sources)
    with open(index_path + ".part", "w", encoding="utf-8") as out:
        json.dump(index, out, separators=(",", ":"))
    for path in volumes:
        os.replace(path + ".part", path)
    os.replace(index_path + ".part", index_path)
    print("small upload on %s: %.1f MB instead of %.0f MB, %d ranges in %d files -> %s + %s"
          % (base, new_size / 1048576, os.path.getsize(package) / 1048576, ranges, len(index["Files"]),
             " + ".join(volumes), os.path.basename(index_path)))
    print("must stay published: " + ", ".join(s["Url"].split("/")[-2] for s in sources if s["Name"] not in own_names))


def check(index, sources, folder, own_names):
    """Rebuild every file from its parts and compare checksums, using the local copies of older releases."""
    paths = [os.path.join(folder, s["Name"]) + (".part" if s["Name"] in own_names else "") for s in sources]
    missing = [p for p, s in zip(paths, sources) if not os.path.exists(p) or os.path.getsize(p) != s["Size"]]
    if missing:
        sys.exit("Can't check the result: put the published %s in that folder first." % ", ".join(missing))
    opened = [open(p, "rb") for p in paths]
    try:
        for f in index["Files"]:
            digest = hashlib.sha256()
            for source, offset, length in f["Parts"]:
                opened[source].seek(offset)
                while length:
                    piece = opened[source].read(min(length, 1 << 20))
                    if not piece:
                        sys.exit("%s runs past the end of %s." % (f["Path"], paths[source]))
                    digest.update(piece)
                    length -= len(piece)
            if digest.hexdigest() != f["Sha256"]:
                sys.exit("%s doesn't come out right from its parts." % f["Path"])
    finally:
        for o in opened:
            o.close()


if __name__ == "__main__":
    ap = argparse.ArgumentParser()
    ap.add_argument("package")
    ap.add_argument("--base", required=True, help="tag of the published release to build on, e.g. v0.3.2")
    a = ap.parse_args()
    make(a.package, a.base)
