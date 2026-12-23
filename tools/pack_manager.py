"""Build the player zip of the mod manager, named so running managers can update themselves from it.

    python -I pack_manager.py

Run after `dotnet build src -c Release`. Writes out/Blank.Project.Mod.Manager-<version>.zip (attach it to
EVERY release: managers look for a newer one on the latest release when they start). For a manager-only
update, raise <Version> in src/BPModManager.csproj, build, pack, and add the zip to the latest release.
"""
import os, re, shutil, sys, zipfile

root = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
version = re.search(r"<Version>(\d+\.\d+\.\d+)</Version>", open(os.path.join(root, "src/BPModManager.csproj"), encoding="utf-8").read())[1]
folder = "Blank Project Mod Manager"
player = os.path.join(root, "out", folder)
exe = os.path.join(root, "src/bin/Release/net48", folder + ".exe")
if (version + ".0").encode("utf-16-le") not in open(exe, "rb").read():
    sys.exit("The built program isn't version %s: run dotnet build src -c Release." % version)
for name in (folder + ".exe", folder + ".exe.config"):
    shutil.copy2(os.path.join(os.path.dirname(exe), name), player)
out = os.path.join(root, "out", "Blank.Project.Mod.Manager-%s.zip" % version)
with zipfile.ZipFile(out, "w", zipfile.ZIP_DEFLATED) as z:
    for name in (folder + ".exe", folder + ".exe.config", "How to use.txt"):
        z.write(os.path.join(player, name), folder + "/" + name)
print(out)
