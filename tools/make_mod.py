"""Make a Blank Project mod package (.bpmod) from a mod build.

    python -I make_mod.py <mod build folder> <live Game folder> <launcher game.version> <out.bpmod>
                          --name "..." --version 1.0.0 [--notes notes.md]

Compares every file of the mod build (HeadlessBuild.BuildMod output) with the live game. Files that
differ go in as replacements, files the live game lacks go in as additions; identical files are left
out. Content bundles the official patch server has under the same name aren't packed: they're listed
in OfficialFiles and the mod manager downloads them at install, so the modded game never downloads. Live-only files are never touched. The base version is the launcher's game version, which the
mod manager checks before installing.
"""
import argparse, hashlib, json, os, sys, zipfile, urllib.request
from concurrent.futures import ThreadPoolExecutor

SKIP_DIRS = ("_BurstDebugInformation_DoNotShip",)
# Remote bundles: the mod's catalog keeps the official server address (ModBundleRedirect loads a local
# copy only when the mod ships one), so a bundle the official server has under the same name - the
# name carries its content hash - is left out.
SERVER_DATA = "BlankProject_Data/StreamingAssets/ServerData/StandaloneWindows64/"
OFFICIAL = "https://patch.blankproject.dev/downloads/assets/StandaloneWindows64/"


def official_size(name):
    req = urllib.request.Request(OFFICIAL + name, method="HEAD", headers={"User-Agent": "BPModMaker"})
    try:
        with urllib.request.urlopen(req, timeout=30) as r:
            return int(r.headers.get("Content-Length", -1))
    except Exception:
        return None
STORED = (".bundle", ".resS", ".resource", ".assets", ".hash")


def sha256(path):
    h = hashlib.sha256()
    with open(path, "rb") as f:
        for chunk in iter(lambda: f.read(1 << 20), b""):
            h.update(chunk)
    return h.hexdigest()


def walk(root):
    for folder, dirs, files in os.walk(root):
        dirs[:] = [d for d in dirs if not d.endswith(SKIP_DIRS)]
        for name in files:
            full = os.path.join(folder, name)
            yield os.path.relpath(full, root).replace("\\", "/"), full


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("mod_build")
    ap.add_argument("live_game")
    ap.add_argument("game_version")
    ap.add_argument("out")
    ap.add_argument("--name", required=True)
    ap.add_argument("--version", required=True)
    ap.add_argument("--notes")
    a = ap.parse_args()

    base = json.load(open(a.game_version, encoding="utf-8-sig"))["Version"]
    if base == "999.999.999":
        sys.exit("The launcher's game version is pinned (a mod is installed): restore the original game first.")

    entries = sorted(walk(a.mod_build))
    bundles = [rel for rel, _ in entries if rel.startswith(SERVER_DATA) and rel.endswith(".bundle")]
    with ThreadPoolExecutor(16) as pool:
        served = dict(zip(bundles, pool.map(lambda r: official_size(r[len(SERVER_DATA):]), bundles)))
    files, official_files, replaced, added, same, official = [], [], 0, 0, 0, 0
    for rel, full in entries:
        if served.get(rel) is not None and served[rel] == os.path.getsize(full):
            # The mod manager fetches these from the official server at install (the game never downloads).
            official += 1
            official_files.append(dict(Path=rel, Size=os.path.getsize(full), Sha256=sha256(full), Added=True))
            continue
        live = os.path.join(a.live_game, rel)
        size = os.path.getsize(full)
        digest = sha256(full)
        if os.path.exists(live):
            if os.path.getsize(live) == size and sha256(live) == digest:
                same += 1
                continue
            replaced += 1
            files.append(dict(Path=rel, Size=size, Sha256=digest, Added=False))
        else:
            added += 1
            files.append(dict(Path=rel, Size=size, Sha256=digest, Added=True))

    manifest = dict(Name=a.name, ModVersion=a.version, BaseVersion=base,
                    Notes=open(a.notes, encoding="utf-8").read() if a.notes else "", Files=files,
                    OfficialBaseUrl=OFFICIAL, OfficialFiles=official_files)
    tmp = a.out + ".part"
    with zipfile.ZipFile(tmp, "w", allowZip64=True) as z:
        z.writestr("mod.json", json.dumps(manifest, indent=1), zipfile.ZIP_DEFLATED)
        for f in files:
            method = zipfile.ZIP_STORED if f["Path"].endswith(STORED) else zipfile.ZIP_DEFLATED
            z.write(os.path.join(a.mod_build, f["Path"]), "files/" + f["Path"], method)
    os.replace(tmp, a.out)
    total = sum(f["Size"] for f in files)
    print(f"base {base}: {replaced} replaced, {added} added, {same} unchanged, {official} bundles from the official server; "
          f"{total / 1048576:.0f} MB of files, package {os.path.getsize(a.out) / 1048576:.0f} MB -> {a.out}")


if __name__ == "__main__":
    main()
