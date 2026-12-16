# Host your own LocalExile server mod

Use these optional starters to publish one mod from your own public GitHub repository.
You keep control of releases. You can also follow the
[Archives author guide](https://github.com/LocalExile/Archives/blob/main/catalogue/AUTHORS.md)
directly. Neither a template nor a submission to the official collection is required.

## Create a mod

For the easiest GitHub Desktop setup, create an **empty public repository** on GitHub.
Leave README, license and .gitignore unchecked. Clone it with GitHub Desktop.
Use a fresh repository because Archives excludes ordinary forks, and a fork of this
collection would include every official mod and its maintenance workflows.

Install Python 3.12. Download and unpack LocalExile-Mods or clone it. Open a terminal in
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
hyphens, beginning with a letter or digit. Avoid reserved Windows names. The last positional
argument is a new or empty folder outside this checkout. The generator preserves
`.git` and refuses any other existing content.

Open the generated folder and follow its [README](common/README.md). Keep the hidden
`.github` folder when moving the project. Only the generated folder belongs in your repository.
The workflow under this template directory is inactive in LocalExile-Mods.

## Maintaining the starters

Both variants share the same example and packaging code. The generator places the build
project in `Server/` for a compiled mod or in `tools/` for a script compilation check.
When updating the target server, keep the manifest, workflow pin and author instructions in sync.
With the dependencies in the generated README installed, test both layouts from this checkout with

```sh
python templates/test_templates.py --server ../LocalExile --archives ../Archives
```
