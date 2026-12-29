"""Find files in out/ that nothing needs any more. Lists them; deletes them only with --delete.

    python -I clean_out.py [--delete]

Run after every publish. Only looks at the top of out/, and only at the kinds of file listed here:
  packages and data   kept if the newest stable or beta is made of them, or if they are its own package. Others go only
                      if GitHub has the same release: the same file by checksum, or for a .bpmod its data and file list.
  .index.json         goes with its package
  manager zips        all but the newest, if GitHub has the same file
  build logs          all but the newest two
  *.part              left by a stopped run
Release notes, checksums, file lists (.parts.json) and anything it doesn't know are never touched. Nor is GitHub:
newer releases download parts from older ones.
"""
import glob, hashlib, json, os, re, sys, urllib.request

OUT = os.path.join(os.path.dirname(os.path.dirname(os.path.abspath(__file__))), "out")
API = "https://api.github.com/repos/AustinZM/blank-project-mods/releases?per_page=100"


def number(text):
    return tuple(int(x) for x in re.search(r"\d+(?:\.\d+)+", text)[0].split("."))


def sha256(path):
    h = hashlib.sha256()
    with open(path, "rb") as f:
        while chunk := f.read(1 << 22):
            h.update(chunk)
    return h.hexdigest()


def main():
    request = urllib.request.Request(API, headers={"User-Agent": "bp-mod-tools"})
    releases = [r for r in json.load(urllib.request.urlopen(request, timeout=60)) if not r["draft"]]
    assets = {a["name"]: a for r in releases for a in r["assets"]}
    beta = lambda r: r["prerelease"] or "(beta)" in r["name"].lower()
    newest = [max((r for r in releases if beta(r) == kind), key=lambda r: number(r["tag_name"]), default=None) for kind in (False, True)]

    keep = set()
    for release in filter(None, newest):
        lists = [n for n in (a["name"] for a in release["assets"]) if n.endswith(".parts.json")]
        if not lists or not os.path.exists(os.path.join(OUT, lists[0])):
            sys.exit("No local file list for %s: nothing checked." % release["tag_name"])
        with open(os.path.join(OUT, lists[0]), encoding="utf-8-sig") as f:
            keep.update(s["Name"] for s in json.load(f)["Sources"])
        stem = lists[0][:-len(".parts.json")]
        keep.update((stem + ".bpmod", stem + ".index.json"))

    def published(name):
        """The same file is on GitHub, by its checksum."""
        asset, path = assets.get(name), os.path.join(OUT, name)
        return bool(asset and asset["size"] == os.path.getsize(path) and asset.get("digest") == "sha256:" + sha256(path))

    names = [n for n in os.listdir(OUT) if os.path.isfile(os.path.join(OUT, n))]
    newest_built = max((number(n) for n in names if re.search(r"-Mod-[\d.]+-game-.*\.bpmod$", n)), default=(0,))
    zips = sorted((n for n in names if re.match(r"Blank\.Project\.Mod\.Manager-\d+\.\d+\.\d+\.zip$", n)), key=number)
    logs = sorted((n for n in names if re.match(r"build-.*\.log$", n)), key=lambda n: os.path.getmtime(os.path.join(OUT, n)))
    go, unsure = {}, []
    for name in sorted(names):
        if name in keep:
            continue
        if name.endswith(".part"):
            go[name] = "left by a stopped run"
        elif match := re.match(r"(.+-Mod-([\d.]+)-game-[\d.]+)\.(bpmod|index\.json|bpdata\d*)$", name):
            stem, version, kind = match.groups()
            if number(version) >= min(newest_built, max(number(r["tag_name"]) for r in releases) + (1,)) and "v" + version not in [r["tag_name"] for r in releases]:
                continue   # being made, not published yet
            parts = stem + ".parts.json"
            if kind != "index.json" and published(name):
                go[name] = "same file on GitHub"
            elif kind != "bpdata" and stem + ".bpdata" in assets and os.path.exists(os.path.join(OUT, parts)) and published(parts):
                go[name] = "same contents on GitHub, as small upload"
            else:
                unsure.append(name)
        elif name in zips[:-1]:
            if published(name): go[name] = "older manager, on GitHub"
            else: unsure.append(name)
        elif name in logs[:-2]:
            go[name] = "older build log"

    delete = "--delete" in sys.argv[1:]
    total = 0
    for name, why in go.items():
        size = os.path.getsize(os.path.join(OUT, name))
        total += size
        if delete:
            os.remove(os.path.join(OUT, name))
        print("%s %8.1f MB  %s (%s)" % ("deleted" if delete else "unneeded", size / 1048576, name, why))
    for name in unsure:
        print("kept, not safely on GitHub: " + name)
    print("%d files, %.1f GB%s" % (len(go), total / 2**30, "" if delete else ". Nothing deleted: add --delete"))


if __name__ == "__main__":
    main()
