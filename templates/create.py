"""Create a standalone author repository without copying the official collection."""
import argparse
import json
from pathlib import Path
import re
import shutil

HERE = Path(__file__).resolve().parent


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("template", choices=["server-mod", "script-mod"])
    parser.add_argument("id", help="permanent lowercase mod ID")
    parser.add_argument("destination", type=Path, help="new folder or empty Git clone outside this collection")
    parser.add_argument("--name", required=True)
    parser.add_argument("--author", required=True)
    args = parser.parse_args()
    if (not re.fullmatch(r"[a-z0-9][a-z0-9_-]{0,63}", args.id)
            or re.fullmatch(r"con|prn|aux|nul|com[0-9]|lpt[0-9]", args.id)):
        parser.error("use a non-reserved ID of 1-64 lowercase letters, digits, _ or -, starting with a letter or digit")
    for label, value in (("name", args.name), ("author", args.author)):
        if not value.strip() or len(value.strip()) > 256 or not value.strip().isprintable():
            parser.error(f"{label} must be 1-256 printable characters")
    root = args.destination.resolve()
    if root.is_relative_to(HERE.parent):
        parser.error("choose a destination outside LocalExile-Mods")
    if root.exists() and (not root.is_dir() or any(item.name != ".git" for item in root.iterdir())):
        parser.error("choose a new folder or an empty clone so existing work stays intact")

    script = args.template == "script-mod"
    manifest = {
        "id": args.id, "name": args.name.strip(), "author": args.author.strip(),
        "description": "Writes a greeting to the Gateway log when loaded.",
        "version": "1.0.0", "compatibleClientVersions": ["0.8.0-beta"],
        "kind": "script" if script else "feature", "depends": [],
    }
    root.mkdir(parents=True, exist_ok=True)
    for file in (".gitignore", "README.md", "package.py", "Server/Greeting.cs", ".github/workflows/release.yml"):
        (root / file).parent.mkdir(parents=True, exist_ok=True)
        shutil.copyfile(HERE / "common" / file, root / file)
    (root / "mod.json").write_text(json.dumps(manifest, indent=2, ensure_ascii=False) + "\n", encoding="utf-8")
    # A project under Server would cause discovery to classify a script as a compiled mod.
    project = root / ("tools" if script else "Server") / f"{args.id}.csproj"
    project.parent.mkdir(exist_ok=True)
    shutil.copyfile(HERE / "Mod.csproj.in", project)
    print(f"Created {root}. Open README.md there to build and test your mod.")


if __name__ == "__main__":
    main()
