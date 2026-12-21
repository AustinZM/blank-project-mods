# Blank Project Mod Manager

Installs community mods over the official Blank Project client, and puts the original game back with one click.

## For players

1. Download **Blank Project Mod Manager.exe** from the latest release.
2. Run it. It finds the launcher in `C:\Games\Blank Project Launcher`; if yours is elsewhere, click **Browse...** and pick the folder that has `Blank Project Launcher.exe` and the `Game` folder.
3. Click **Install Latest Mod**. Start the game from the launcher as usual.

When a new mod version for your game version comes out, the button reads **Update Mod**: only the changed parts are downloaded.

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

3. Publish a GitHub release here with the `.bpmod` and the `.index.json` make_mod.py writes next to it attached (the manager picks the first `.bpmod` asset of the latest release).

Updates: files in a package are stored uncompressed, and the index lists where each one starts and its content-defined chunks (tools/cdc.py; src/ModUpdate.cs cuts the same way). When a newer release for the same game version is out, the manager's "Update Mod" keeps files that are already right, rebuilds changed ones from chunks of the installed files, and downloads only the missing byte ranges of the release's `.bpmod`.

Build the manager with `dotnet build src -c Release`.
