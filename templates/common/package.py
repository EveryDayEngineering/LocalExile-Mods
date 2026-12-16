"""Build and verify one standalone LocalExile server mod."""
import argparse
from contextlib import suppress
from hashlib import sha256
import json
from pathlib import Path
import shutil
import subprocess
import sys
from tempfile import TemporaryDirectory
from zipfile import ZipFile, ZIP_DEFLATED

ROOT = Path(__file__).resolve().parent


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--server", type=Path, default=ROOT.parent / "LocalExile")
    parser.add_argument("--archives", type=Path, default=ROOT.parent / "Archives")
    parser.add_argument("--tag", help="reject a release tag that differs from mod.json")
    args = parser.parse_args()
    checker = args.archives.resolve() / "catalogue" / "discover.py"
    if not checker.is_file():
        parser.error("point --archives at a checkout of LocalExile/Archives")
    check = [sys.executable, str(checker), "check", "--local", str(ROOT)]
    # Use the catalogue's own rules before using manifest values in file paths.
    subprocess.run(check, check=True)
    manifest = ROOT / "mod.json"
    data = json.loads(manifest.read_text(encoding="utf-8-sig"))
    mod_id, version = data["id"], data["version"]
    if mod_id == "replace-me":
        parser.error("personalize your starter first. See START-HERE.txt")
    if args.tag is not None and args.tag != f"{mod_id}-v{version}":
        parser.error(f"expected tag {mod_id}-v{version}")

    root_projects = sorted(p.name for p in ROOT.glob("*.csproj") if p.is_file())
    if root_projects:
        parser.error(f"move {', '.join(root_projects)} into Server/ (or tools/ for a script mod)")
    root_scripts = sorted(p.name for p in ROOT.iterdir() if p.is_file() and p.suffix.lower() == ".cs")
    if root_scripts:
        parser.error(f"move {', '.join(root_scripts)} directly into Server/")

    server = ROOT / "Server"
    if not server.is_dir():
        parser.error("put your C# files directly in Server/")
    server_projects = sorted(p for p in server.glob("*.csproj") if p.is_file())
    if len(server_projects) > 1:
        names = ", ".join(p.name for p in server_projects)
        parser.error(f"keep only one .csproj in Server/ (found {names}; remove any leftover replace-me.csproj)")
    if len(server_projects) == 1:
        script = False
        project = server_projects[0]
        if project.name != f"{mod_id}.csproj":
            parser.error(f"rename Server/{project.name} to Server/{mod_id}.csproj to match the mod ID")
    else:
        script = True
        project = ROOT / "tools" / f"{mod_id}.csproj"
        if not project.is_file():
            parser.error(f"missing {project}. Keep the project filename aligned with the mod ID")

    # Match the project's flat compile glob on both Windows and Linux.
    sources = []
    for path in server.rglob("*"):
        relative = path.relative_to(server)
        if relative.parts[0] in {"bin", "obj"} or path.suffix.lower() != ".cs" or not path.is_file():
            continue
        if path.parent != server or path.suffix != ".cs":
            parser.error(f"move {relative} directly into Server/ with a lowercase .cs extension")
        sources.append(path)
    sources.sort()
    if not sources:
        parser.error("put your C# files directly in Server/")

    try:
        subprocess.run(["dotnet", "build", str(project), "-c", "Release", "-p:Precompile=false",
                        f"-p:LocalExileRoot={args.server.resolve()}"], check=True)
    except FileNotFoundError:
        parser.error("dotnet was not found. Install the .NET 10 SDK to build locally.")

    files = [manifest]
    settings = ROOT / "settings.json"
    if settings.is_file():
        files.append(settings)
    if script:
        files.extend(sources)
    else:
        assembly = data.get("assembly") or f"{mod_id}.dll"
        bin_dir = server / "bin" / "Release" / "net10.0"
        built_dll = bin_dir / assembly
        if not built_dll.is_file():
            found = sorted(p.name for p in bin_dir.glob("*.dll")) if bin_dir.is_dir() else []
            detail = f" (found: {', '.join(found)})" if found else ""
            parser.error(f"expected compiled assembly {built_dll} was not produced{detail}. "
                         "Check AssemblyName and mod.json assembly.")
        files.append(built_dll)

    output = ROOT / "out"
    output.mkdir(exist_ok=True)
    with TemporaryDirectory(dir=output) as temp:
        package = Path(temp) / f"{mod_id}-{version}.zip"
        with ZipFile(package, "w", ZIP_DEFLATED) as archive:
            for path in files:
                archive.write(path, path.name)
        subprocess.run([*check, "--zip", str(package)], check=True)
        digest = sha256(package.read_bytes()).hexdigest()
        checksum = package.with_suffix(".zip.sha256")
        checksum.write_text(digest + "\n", encoding="ascii")
        # Preserve the old ZIP if the sidecar cannot be replaced (e.g. a locked file).
        destination = output / package.name
        previous = Path(temp) / "previous.zip"
        if destination.exists():
            shutil.copyfile(destination, previous)
        package.replace(destination)
        try:
            checksum.replace(output / checksum.name)
        except OSError:
            with suppress(OSError):
                if previous.exists():
                    previous.replace(destination)
                else:
                    destination.unlink()
            raise
        print(f"Verified {output / package.name} and {checksum.name}")


if __name__ == "__main__":
    try:
        main()
    except subprocess.CalledProcessError as error:
        sys.exit(error.returncode)
