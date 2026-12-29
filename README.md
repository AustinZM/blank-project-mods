# Blank Project Mod Manager

Installs community mods over the official Blank Project client, and puts the original game back with one click.

**Stable** versions are for everyone. **Beta** versions have newer features with little testing.

## For players

1. Download **Blank.Project.Mod.Manager-(version).zip** from the latest release and unpack it. From 1.2 on it updates itself when it starts.
2. Run **Blank Project Mod Manager.exe**. It finds the launcher in `C:\Games\Blank Project Launcher`; if yours is elsewhere, click **Browse...** and pick the folder that has `Blank Project Launcher.exe` and the `Game` folder.
3. Click **Install Latest Mod**. Start the game from the launcher as usual.

When a new mod version for your game version comes out, the button reads **Update Mod**: only the changed parts are downloaded.

**Mod version** lists every version made for the live game version. Right after a game update there are none until a new mod is out. Pick any of them to install it, update to it or go back to it, whichever mod you have now, as long as it is for your game version. Picking the one you have reinstalls it, which puts right any missing or changed files.

**Show beta versions** has the betas in that list too. It is on by default; untick it to see stable versions only. The newest stable version is still the one offered first, unless you have a beta installed.

When a game update comes out, the game tells you on start-up. Open the mod manager, click **Restore Original Game**, then update with the launcher. Install the mod again once a version for the new update is out.

Needs Windows 10 or 11 (it uses .NET Framework 4.8, which Windows already has).

## How it works

- A mod package (`.bpmod`) is a zip with `mod.json` (name, version, the game version it was made for, and every file with its size and SHA-256) and the files under `files/`.
- **Install** checks that the game is the version the mod was made for and that every file it replaces is the official one (against the launcher's own `game.version` list). It backs those files up to `Blank Project Launcher\Mod Backup`, copies the mod in, and sets the launcher's game version to `999.999.999` so the launcher never patches over the mod. If anything fails, it puts everything back.
- **Restore** copies the backed-up files back, deletes the files the mod added, restores the launcher's version file, then checks every restored file against the launcher's list before deleting the backup. If the launcher repaired or updated the game in the meantime, it keeps the launcher's files and only removes the mod's extra files.
- The modded game uses the live patch id. When a new patch goes live the server rejects it, and the modded game's "Update Required" box tells the player to restore first.
- The modded game never downloads content. Bundles the mod changed ship in the package; the unchanged ones are downloaded once by the manager at install, from the official patch server, and checked against the package's checksums. Restore removes them again.

## Making a mod package (maintainers)

1. In the Mevius project, run `HeadlessBuild.BuildMod` (or `BuildModPlayerOnly` after script-only changes, about 2 minutes) (personal editor script) with the editor closed. It builds Addressables content with the official server address, then the player with BuildInfo profile `mod`, into `C:\Claude Workspace\BP Mod Build`.
2. Package it against a clean live install:

   ```
   python -I tools/make_mod.py "<BP Mod Build>" "<Launcher>\Game" "<Launcher>\Blank Project Launcher_Data\Patching\game.version" out\<name>.bpmod --name "..." --version X.Y.Z --notes notes.md
   ```

   Add `--base vA.B.C` (the latest published release) to also write the small upload; `tools/make_parts.py` does it for a package that already exists. The published files it builds on must be in `out` too: the result is checked against them.

3. Publish a GitHub release here with the `.bpdata` and the `.parts.json` attached, and not the `.bpmod`. (A full release has the `.bpmod` and its `.index.json` instead.)
   - Versions have two numbers: the feature set, then one more with every release (3.13, 4.1). A beta has "Beta" at the end of its title and GitHub's pre-release mark.
   - A small stable fix is published with `--latest=false`, so the game's "Update Available" window stays closed. The manager offers it all the same. Anything players should be told about has to be marked as the latest. Betas never are.

### Small releases

- Files in a `.bpmod` are stored uncompressed, and its index lists where each one starts and its content-defined chunks (`tools/cdc.py`; `src/ModUpdate.cs` cuts the same way).
- A `.bpdata` holds only the chunks no release it builds on has. Its `.parts.json` says, for every file, which release each stretch is in and where. **Every release named in its `Sources` must stay published**, or new installs break.
- **Switching versions** (`ModUpdater.Update`, newer or older alike) keeps files that are already right, rebuilds the others from chunks of the installed files, downloads only the missing ranges, and removes what the chosen version doesn't have. `tools/test/switchtest.sh` checks every way between the versions on a test copy. A first install downloads the big release whole (kept in `%LocalAppData%\Blank Project Mod Manager\Downloads`) and the rest on top. Everything is built and checked in a staging folder before the game is touched.
- New chunks over 1.5 GB are split over `.bpdata`, `.bpdata2` and so on: publish them all. No newer manager is needed.
- Small releases need manager 1.2 or newer; older ones say "No published mod found". Publish a full release now and then to stop relying on old ones.
- Downloads are kept in `%LocalAppData%\Blank Project Mod Manager`: published files in `Downloads`, the official server's content in `Game Content`. After an install, whatever no mod for the live game version needs is deleted (`src/ModCache.cs`); older releases that such a mod has parts in stay.
- The `.bpmod` is still made locally, for testing and **Install From File**.

### The manager itself

The list shows every release that has a mod for the live game version, highest version number first, and no drafts or pre-releases. The live version comes from the address the launcher asks (`ModSource.CheckLive`), again before every install; if it can't be reached, the newest game version there is a mod for counts as live. The game version is read from the file name, so keep `-game-X.Y.Z` in it. GitHub's own order isn't used: it goes by commit date, which our releases share.

At start the manager looks for a newer `Blank.Project.Mod.Manager-<version>.zip` on the latest release, checks it against GitHub's checksum, swaps itself and restarts. So:

- Attach that zip to **every** release.
- For a manager-only update: raise `<Version>` in `src/BPModManager.csproj`, run `dotnet build src -c Release` and `python -I tools/pack_manager.py`, then add the zip to the latest release.
