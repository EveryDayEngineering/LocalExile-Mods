"""Personalize an extracted starter once. Uses only the Python standard library."""
from contextlib import suppress
import json
from pathlib import Path
import re
from tempfile import TemporaryDirectory

PLACEHOLDER = "replace-me"
# Built-in LocalExile core module folder names (Gateway rejects colliding mod IDs case-insensitively).
BUILTIN_MODULES = frozenset({
    "abyss", "anarchy", "atlas", "bench", "bestiary", "betrayal", "blight", "breach",
    "chat", "commands", "cosmetics", "currencyexchange", "deepwater", "delirium", "delve",
    "expedition", "game", "harvest", "heist", "heistcache", "hideoutediting", "incursion",
    "legion", "mercenary", "npcdialogue", "pantheon", "portals", "questobjects", "ritual",
    "ruthless", "sanctum", "settlers", "shrines", "social", "tattoos", "ultimatum",
    "uniquebelts", "vendors",
})


def validate_id(mod_id):
    if (not re.fullmatch(r"[a-z0-9][a-z0-9_-]{0,63}", mod_id)
            or re.fullmatch(r"con|prn|aux|nul|com[0-9]|lpt[0-9]", mod_id)
            or mod_id == PLACEHOLDER):
        raise ValueError("use a non-reserved ID of 1-64 lowercase letters, digits, _ or -, starting with a letter or digit")
    if mod_id in BUILTIN_MODULES:
        raise ValueError(f"'{mod_id}' is a built-in LocalExile module ID; choose a different ID (for example my-{mod_id})")


def validate_label(label, value):
    text = value.strip()
    if not text or len(text) > 256 or not text.isprintable():
        raise ValueError(f"{label} must be 1-256 printable characters")
    return text


def validate(mod_id, name, author):
    validate_id(mod_id)
    validate_label("name", name)
    validate_label("author", author)


def suggest_id(name):
    slug = re.sub("[^a-z0-9]+", "-", name.lower())[:64].strip("-") or "my-mod"
    for candidate in (slug, f"my-{slug}"[:64].strip("-"), "my-mod"):
        try:
            validate_id(candidate)
            return candidate
        except ValueError:
            continue
    return "my-mod"


def _prompt(label, validator, default=""):
    while True:
        value = input(label).strip() or default
        try:
            return validator(value)
        except ValueError as error:
            print(error)


def _validate_description(value):
    if len(value) > 4096:
        raise ValueError("Use at most 4096 characters for the description.")
    return value


def main():
    root = Path(__file__).resolve().parent
    manifest = root / "mod.json"
    data = json.loads(manifest.read_text(encoding="utf-8-sig"))
    if (not isinstance(data, dict) or not isinstance(data.get("id"), str)
            or data.get("kind") not in {"script", "feature"}):
        raise ValueError("mod.json is not an unmodified starter manifest. Extract the starter into a new folder.")
    if data["id"] != PLACEHOLDER:
        raise ValueError("Already configured. Edit mod.json directly to change the details.")
    project = root / ("tools" if data["kind"] == "script" else "Server") / f"{PLACEHOLDER}.csproj"
    if not project.is_file():
        raise ValueError(f"Missing {project.name}. Extract the complete starter into a new folder.")

    name = _prompt("Mod name: ", lambda v: validate_label("name", v))
    suggested = suggest_id(name)
    mod_id = _prompt(f"Permanent mod ID [{suggested}]: ", lambda v: (validate_id(v), v)[1], default=suggested)
    author = _prompt("Author credit: ", lambda v: validate_label("author", v))
    description = _prompt("Description (Enter keeps the greeting example): ", _validate_description)
    default_desc = data.get("description") if isinstance(data.get("description"), str) else ""
    data.update(id=mod_id, name=name, author=author, description=description or default_desc)
    target = project.with_name(mod_id + ".csproj")
    with TemporaryDirectory(dir=root, prefix=".setup-") as work:
        temp = Path(work) / "mod.json"
        temp.write_text(json.dumps(data, indent=2, ensure_ascii=False) + "\n", encoding="utf-8")
        content = project.read_bytes()
        try:
            new = target.open("xb")
        except FileExistsError:
            raise ValueError(f"{target} already exists. Move it outside the starter before retrying.") from None
        try:
            with new:
                new.write(content)
            temp.replace(manifest)
        except OSError:
            with suppress(OSError):
                target.unlink()
            raise
    try:
        project.unlink()
    except OSError as error:
        rel = project.relative_to(root).as_posix()
        print(f"Configured {name}, but could not remove {rel} ({error}).")
        print(f"Delete or move {rel} outside the folder before committing.")
        return
    print(f"Configured {name}. Open README.md for build and release instructions.")


if __name__ == "__main__":
    try:
        main()
    except (OSError, ValueError, KeyError, TypeError, EOFError) as error:
        raise SystemExit(f"Setup stopped: {error}")
