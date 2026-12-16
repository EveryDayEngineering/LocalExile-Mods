"""Create a standalone author repository without copying the official collection."""
import argparse
import json
from pathlib import Path
import shutil

from setup_mod import validate

HERE = Path(__file__).resolve().parent


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("template", choices=["server-mod", "script-mod"])
    parser.add_argument("id", help="permanent lowercase mod ID")
    parser.add_argument("destination", type=Path, help="new folder or empty Git clone outside this collection")
    parser.add_argument("--name", required=True)
    parser.add_argument("--author", required=True)
    args = parser.parse_args()
    try:
        validate(args.id, args.name, args.author)
    except ValueError as error:
        parser.error(str(error))
    if args.destination.resolve().is_relative_to(HERE.parent):
        parser.error("choose a destination outside LocalExile-Mods")
    create(args.template, args.id, args.name.strip(), args.author.strip(), args.destination)
    print(f"Created {args.destination.resolve()}. Open README.md there to build and test your mod.")


def create(template, mod_id, name, author, destination):
    root = destination.resolve()
    if root.exists() and (not root.is_dir() or any(item.name != ".git" for item in root.iterdir())):
        raise SystemExit("choose a new folder or an empty clone so existing work stays intact")

    script = template == "script-mod"
    manifest = {
        "id": mod_id, "name": name, "author": author,
        "description": "Writes a greeting to the Gateway log when loaded.",
        "version": "1.0.0", "compatibleClientVersions": ["0.8.0-beta"],
        "kind": "script" if script else "feature", "depends": [],
    }
    root.mkdir(parents=True, exist_ok=True)
    for file in (".gitignore", "Directory.Build.props", "README.md", "package.py",
                 "Server/Greeting.cs", ".github/workflows/release.yml"):
        (root / file).parent.mkdir(parents=True, exist_ok=True)
        shutil.copyfile(HERE / "common" / file, root / file)
    (root / "mod.json").write_text(json.dumps(manifest, indent=2, ensure_ascii=False) + "\n", encoding="utf-8")
    # A project under Server would cause discovery to classify a script as a compiled mod.
    project = root / ("tools" if script else "Server") / f"{mod_id}.csproj"
    project.parent.mkdir(exist_ok=True)
    shutil.copyfile(HERE / "Mod.csproj.in", project)


if __name__ == "__main__":
    main()
