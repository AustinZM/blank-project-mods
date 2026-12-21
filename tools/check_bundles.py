"""Checks built Addressables bundles for references that will break at runtime.

    python -I check_bundles.py <mod build folder or ServerData folder> [bundle ...]

Fails (exit 1) on:
  - a Material whose shader reference is empty: Unity draws it with its error shader, solid magenta.
    Idol Head and Mindflayer shipped like this in mods 0.2.0 to 0.3.1 (their _static bundles were
    built with no link to the shared shader bundle).
Warns (printed, not a failure) on a MonoBehaviour whose script reference is empty: the component does
nothing. The live game's own bundles have about 50 of these, so they are upstream content, not a build fault.
  - a reference into another bundle (an external CAB) that no bundle in the build provides: the
    object loads with that reference empty.

make_mod.py runs this on every bundle it packs and refuses to make the package if anything fails.
Needs UnityPy (pip install UnityPy).
"""
import os, sys
from concurrent.futures import ProcessPoolExecutor


def _provided(env):
    """The serialized files (CAB-...) inside a loaded bundle, lower case."""
    names = []
    for bundle in env.files.values():
        names += [n.lower() for n in getattr(bundle, "files", {}).keys() if not n.endswith((".resS", ".resource"))]
    return names


def _cabs(path):
    """The serialized files (CAB-...) a bundle provides."""
    import UnityPy
    env = UnityPy.load(path)
    return _provided(env)


def _check(path):
    """(provided CABs, needed CABs, problems, warnings) for one bundle."""
    import UnityPy
    problems, warnings, needed = [], [], set()
    try:
        env = UnityPy.load(path)
    except Exception as e:
        return [], [], ["can't be opened: %s" % e], []
    provided = _provided(env)
    for asset in env.assets:
        externals = [e.path.split("/")[-1].lower() for e in asset.externals]
        needed.update(x for x in externals if x.startswith("cab-"))
        for obj in asset.objects.values():
            kind = obj.type.name
            if kind not in ("Material", "MonoBehaviour"):
                continue
            try:
                data = obj.read_typetree()
            except Exception:
                continue
            if kind == "Material":
                shader = data.get("m_Shader") or {}
                if shader.get("m_PathID", 0) == 0:
                    problems.append("material %s has no shader (would draw magenta)" % data.get("m_Name", "?"))
            else:
                script = data.get("m_Script") or {}
                if script.get("m_PathID", 0) == 0:
                    owner = data.get("m_Name") or "path id %d" % obj.path_id
                    warnings.append("MonoBehaviour %s has no script" % owner)
    return provided, sorted(needed), problems, warnings


def check(all_bundles, to_check, workers=None):
    """Checks to_check against the CABs all_bundles provide. Returns (problems, warnings), lists of
    'bundle: text' lines; any problem means the bundle would break at runtime."""
    workers = workers or min(16, os.cpu_count() or 4)
    to_check = sorted(set(to_check))
    rest = sorted(set(all_bundles) - set(to_check))
    with ProcessPoolExecutor(workers) as pool:
        results = dict(zip(to_check, pool.map(_check, to_check, chunksize=4)))
        provided = set()
        for cabs in pool.map(_cabs, rest, chunksize=8):
            provided.update(cabs)
    for cabs, _, _, _ in results.values():
        provided.update(cabs)
    lines, notes = [], []
    for path, (_, needed, problems, warnings) in results.items():
        name = os.path.basename(path)
        lines += ["%s: %s" % (name, p) for p in problems]
        lines += ["%s: needs %s, which no bundle in the build provides" % (name, cab) for cab in needed if cab not in provided]
        notes += ["%s: %s" % (name, w) for w in warnings]
    return lines, notes


def bundles_under(root):
    for folder, _, files in os.walk(root):
        for f in files:
            if f.endswith(".bundle"):
                yield os.path.join(folder, f)


def main():
    if len(sys.argv) < 2:
        sys.exit(__doc__)
    every = [os.path.abspath(p) for p in bundles_under(sys.argv[1])]
    chosen = [os.path.abspath(p) for p in sys.argv[2:]] or every
    lines, notes = check(every, chosen)
    for line in lines:
        print(line)
    print("%d bundles checked, %d problems, %d warnings (MonoBehaviours without a script, as in the live game)"
          % (len(set(chosen)), len(lines), len(notes)))
    sys.exit(1 if lines else 0)


if __name__ == "__main__":
    main()
