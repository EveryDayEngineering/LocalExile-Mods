# Host your own LocalExile server mod

Use these optional starters to publish one mod from your own public GitHub repository.
You keep control of releases. You can also follow the
[Archives author guide](https://github.com/LocalExile/Archives/blob/main/catalogue/AUTHORS.md)
directly. Neither a template nor a submission to the official collection is required.

## Start from a download

1. Download [Script Mod](https://github.com/LocalExile/LocalExile-Mods/releases/download/mod-starters/script-mod.zip)
   for loose scripts or [Server Mod](https://github.com/LocalExile/LocalExile-Mods/releases/download/mod-starters/server-mod.zip)
   for a compiled DLL. Extract the entire ZIP into a fresh folder.
2. Open `START-HERE.txt`. On Windows with Python installed, double-click `Setup.cmd`.
   On other systems use `python3 setup_mod.py`. You can also edit `mod.json` and rename
   the project by hand without installing Python. Keep the hidden `.github` directory.
3. Edit `Server/Greeting.cs`. Follow the [included README](common/README.md) to create
   an independent GitHub repository, try a build and publish your first stable release.
4. Add the GitHub **topic** `localexile-mod` when ready. Archives checks eligible public
   repositories hourly. Remove the topic to opt out.

## Alternative for command-line users

For the easiest GitHub Desktop setup, create an **empty public repository** on GitHub.
Leave README, license and .gitignore unchecked. Clone it with GitHub Desktop.
Use a fresh repository because Archives excludes ordinary forks, and a fork of this
collection would include every official mod and its maintenance workflows.

Install Python 3.12. If `python` is unavailable, substitute `py -3` on Windows or `python3` on macOS and Linux. Download and unpack LocalExile-Mods or clone it. Open a terminal in
the LocalExile-Mods folder and run **one** of these examples. Replace the ID, name and author.
Replace the destination (such as `../my-greeting`) with the path to your empty clone.
Quote paths containing spaces.

For a script that the Gateway compiles on load, run

```sh
python templates/create.py script-mod my-greeting ../my-greeting --name "My Greeting" --author "Your Name"
```

For a project that ships a compiled .NET DLL, run

```sh
python templates/create.py server-mod my-feature ../my-feature --name "My Feature" --author "Your Name"
```

Choose a permanent ID. The starter accepts 1–64 lowercase letters, digits, underscores or
hyphens, beginning with a letter or digit. Avoid reserved Windows names and built-in
LocalExile module names (such as `harvest`, `breach`, `delve`, `atlas`, `chat`, or `game`);
Gateway refuses mods whose ID matches a core module. The last positional
argument is a new or empty folder outside this checkout. The generator preserves
`.git` and refuses any other existing content.

Open the generated folder and follow its [README](common/README.md). Keep the hidden
`.github` folder when moving the project. Only the generated folder belongs in your repository.
The workflow under this template directory is inactive in LocalExile-Mods.

If creation stops midway, retry in a fresh folder. Preserve any files you edited.
After interrupted ZIP setup, keep just the configured project if `mod.json` already
has your ID, moving the leftover `replace-me.csproj` outside the project.

## Maintaining the starters

Both variants share the same example and packaging code. The generator places the build
project in `Server/` for a compiled mod or in `tools/` for a script compilation check.
When updating the target server, keep the manifest, workflow pin and author instructions in sync.
With the dependencies in the generated README installed, test both layouts from this checkout with

```sh
python templates/test_templates.py --server ../LocalExile --archives ../Archives
```

To build both downloads locally, run `python templates/build_starters.py`. The ZIPs and
`SHA256SUMS.txt` go to `out/starters/`. Pass `--starters out/starters` to the test command
above to verify those exact artifacts.

The Mod starter downloads workflow tests pull requests. Changes to templates or that
workflow on main refresh the assets on the dedicated `mod-starters` prerelease. Maintainers
can also run the workflow manually on main. This rolling prerelease keeps stable download
links and stays outside official mod version tags. Use the named ZIPs, since GitHub’s
automatic source archives contain the collection at the original tag.

Before enabling the rolling downloads, confirm that the repository permits mutable
releases. If the first upload stops with an unpublished draft, inspect it in Releases
and remove only the unfinished starter draft before retrying. `gh release upload --clobber`
deletes existing assets before re-uploading them, so download links briefly return 404
during a refresh. If an upload fails or a checksum differs, rerun **Mod starter downloads**
on main and verify both ZIPs against the new checksums before sharing.
