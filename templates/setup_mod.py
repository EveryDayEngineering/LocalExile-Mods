"""Personalize an extracted starter once. Uses only the Python standard library."""
import json
from pathlib import Path
import re

PLACEHOLDER = "replace-me"


def validate(mod_id, name, author):
    if (not re.fullmatch(r"[a-z0-9][a-z0-9_-]{0,63}", mod_id)
            or re.fullmatch(r"con|prn|aux|nul|com[0-9]|lpt[0-9]", mod_id)
            or mod_id == PLACEHOLDER):
        raise ValueError("use a non-reserved ID of 1-64 lowercase letters, digits, _ or -, starting with a letter or digit")
    for label, value in (("name", name), ("author", author)):
        if not value.strip() or len(value.strip()) > 256 or not value.strip().isprintable():
            raise ValueError(f"{label} must be 1-256 printable characters")


def main():
    root = Path(__file__).resolve().parent
    manifest = root / "mod.json"
    data = json.loads(manifest.read_text(encoding="utf-8-sig"))
    if data["id"] != PLACEHOLDER:
        raise ValueError("Already configured. Edit mod.json directly to change the details.")
    project = root / ("tools" if data["kind"] == "script" else "Server") / f"{PLACEHOLDER}.csproj"
    if not project.is_file():
        raise ValueError(f"Missing {project.name}. Extract the complete starter into a new folder.")

    name = input("Mod name: ").strip()
    suggested = re.sub("[^a-z0-9]+", "-", name.lower())[:64].strip("-")
    mod_id = input(f"Permanent mod ID [{suggested}]: ").strip() or suggested
    author = input("Author credit: ").strip()
    validate(mod_id, name, author)
    description = input("Description (Enter keeps the greeting example): ").strip()
    data.update(id=mod_id, name=name, author=author, description=description or data["description"])
    target = project.with_name(mod_id + ".csproj")
    # Exclusive creation also protects a pre-existing project on case-insensitive filesystems.
    with target.open("xb") as new:
        new.write(project.read_bytes())
    try:
        with manifest.with_suffix(".json.new").open("x", encoding="utf-8") as temp:
            temp.write(json.dumps(data, indent=2, ensure_ascii=False) + "\n")
        Path(temp.name).replace(manifest)
    except OSError:
        target.unlink()
        raise
    project.unlink()
    print(f"Configured {name}. Open README.md for build and release instructions.")


if __name__ == "__main__":
    try:
        main()
    except (OSError, ValueError, KeyError, EOFError) as error:
        raise SystemExit(f"Setup stopped: {error}")
