# LocalExile server mod

The example logs a greeting on load. It adds no commands and changes no gameplay.
Edit `Server/Greeting.cs` and the description in `mod.json`. Keep your ID and project filename
aligned. After release, keep the ID permanent. Replace this introduction with what players
need to know about your mod, its commands and any settings.

## Build and test

For a GitHub-only build, skip to **Publish from your own repository** and use the
practice build before tagging. You do not need a local server checkout to package the mod.

To build locally, install Git, Python 3.12 and the .NET 10 SDK. If `python` is
unavailable, use `py -3` on Windows or `python3` on macOS and Linux. In a terminal **inside this mod folder**, run the following once if you
do not already have the two source checkouts alongside it.

```sh
git clone --depth 1 --branch v0.8.0-beta https://github.com/LocalExile/LocalExile.git ../LocalExile
git clone https://github.com/LocalExile/Archives.git ../Archives
git -C ../Archives checkout --detach 84752afcfb8c4eda1a137a25355130846a119ae2
python -m pip install -r ../Archives/catalogue/requirements.txt
```

Run `python package.py` after each change. To use other checkout locations, run
`python package.py --server "path/to/LocalExile" --archives "path/to/Archives"`.
The script compiles against LocalExile's server libraries (`GameServer.Modding`,
`GameServer.Gateway`, and `GameServer.Core`) and runs the Archives checker on both the
folder and ZIP. Use the new files in `out/` only after the command succeeds.
If a compiled mod also calls types in `Modules/Core/Game`, add a `ProjectReference` to
`$(LocalExileRoot)/Modules/Core/Game/Game.csproj` (`Private="false"`), list `"Game"` in
`mod.json`'s `depends`, and remove `sparse-checkout` from `.github/workflows/release.yml`.

- Keep C# files directly under `Server/`. A project there produces a DLL. A project under
  `tools/` only checks compilation and the ZIP ships the loose scripts instead.
- The ZIP contains root-level `mod.json`, optional root-level `settings.json` and the DLL
  or scripts. Extend the packager if your mod needs other files. Keep client code out.
- Extract the ZIP into a new folder named after your ID, then install that folder with
  Waypoint (uninstall any previous test copy of the same ID first). In a local game, check `/mod`, the Gateway log for the greeting and
  `/mod_reload <id>` for reload errors. Test each version you list in
  `compatibleClientVersions`. The starter targets LocalExile 0.8.0-beta. To change the
  build target, update the LocalExile checkout ref in `.github/workflows/release.yml` too.

## Publish from your own repository

1. For a downloaded starter, create an empty public repository on GitHub with no
   README, license or .gitignore. Clone it with GitHub Desktop. Copy the contents of
   your configured starter into the clone, including `.github` and `.gitignore` (on macOS
   Finder, press `Cmd+Shift+.` first so hidden files are visible and selected).
   Keep `mod.json` at the repository root.

   In GitHub Desktop, check that the changes include `.github/workflows/release.yml`, enter a summary, choose **Commit to main**
   and **Publish branch** or **Push origin**. Continue at step 2.

   For a new local folder, create an empty public GitHub repository. In the mod folder,
   replace OWNER and REPO and run

   ```sh
   git init -b main
   git add .
   git commit -m "feat(mod): add first version"
   git remote add origin https://github.com/OWNER/REPO.git
   git push -u origin main
   ```

2. On GitHub open **Actions → Check and draft mod release → Run workflow** for a practice
   build. Download the `package` artifact and unpack it to find the mod ZIP and checksum.
   Pull requests also run the checks. Neither creates a release.
3. Confirm the committed version in `mod.json`. The tag is `<id>-v<version>`.
   In GitHub Desktop, open **History**, right-click the tested commit, select **Create Tag**,
   enter the tag and push it to origin. Alternatively, replace the example ID and version
   below and run these commands in the mod folder.

   ```sh
   git tag my-greeting-v1.0.0
   git push origin my-greeting-v1.0.0
   ```

4. The tag workflow creates a **draft** using GitHub’s built-in token. Under **Releases**,
   test the attached `<id>-<version>.zip`, keep its `.zip.sha256` companion, edit the notes
   to include tested versions and publish a stable release. Drafts and prereleases stay hidden.
5. On the repository home page, click the gear beside **About**, add the topic
   `localexile-mod` and save. For GitHub-only builds, check the Actions log and the
   discovery guide below. If you installed Archives locally, you can also run
   `python ../Archives/catalogue/discover.py check OWNER/REPO` and review skipped entries.
   Discovery runs hourly and GitHub indexing can take time. Listing is public and does
   not imply endorsement.

For updates, increase the three-part version, commit, push and tag again. Never move a
published tag or replace its ZIP. To opt out, remove the topic. Allow a successful scan and
cache refresh. Existing installations and historical snapshots remain.

[Modding API](https://github.com/LocalExile/LocalExile/blob/main/Agents/docs/dev/modding.md) ·
[Discovery rules and troubleshooting](https://github.com/LocalExile/Archives/blob/main/catalogue/AUTHORS.md)
