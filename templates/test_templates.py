"""Exercise the author journey in disposable folders, with no GitHub writes."""
import argparse
from hashlib import sha256
import json
from pathlib import Path
import shutil
import subprocess
import sys
from tempfile import TemporaryDirectory
from zipfile import ZipFile


def run(*args, reject=None, answers=""):
    result = subprocess.run([sys.executable, *args], input=answers, capture_output=True, text=True)
    output = result.stdout + result.stderr
    if (not reject and result.returncode) or (reject and (not result.returncode or reject not in output)):
        raise RuntimeError(f"Unexpected result for {args}:\n{output}")


def exercise(folder, server, archives, starters):
    # Copy the templates alone so accidental dependencies on the collection fail.
    templates = folder / "collection" / "templates"
    shutil.copytree(Path(__file__).resolve().parent, templates)
    rebuilt = folder / "rebuilt"
    run(templates / "build_starters.py", "--out", rebuilt)
    starters = starters or rebuilt
    checksums = (starters / "SHA256SUMS.txt").read_text().splitlines()
    create = templates / "create.py"
    identity = ["--name", 'Hello "World"', "--author", "Test Author"]
    for invalid in ["../escape", "con", "Upper"]:
        run(create, "script-mod", invalid, folder / "invalid", *identity, reject="non-reserved ID")
    run(create, "script-mod", "demo", folder / "invalid", "--name", " ", "--author", "Test", reject="printable")
    run(create, "script-mod", "demo", templates / "demo", *identity, reject="outside LocalExile-Mods")

    for kind in ["script-mod", "server-mod"]:
        root = folder / f"author {kind}"
        mod_id = f"hello-{kind}"
        command = [create, kind, mod_id, root, *identity]
        if kind == "script-mod":
            subprocess.run(["git", "init", "--quiet", str(root)], check=True)
        run(*command)
        if kind == "script-mod":
            assert (root / ".git/HEAD").is_file()
        run(*command, reject="choose a new folder")
        assert (root / ".github/workflows/release.yml").is_file()
        assert (root / "README.md").is_file() and (root / ".gitignore").is_file()
        # Exercise the actual downloadable project, including setup and a second release.
        cli = root
        root = folder / f"download {kind}"
        starter = starters / f"{kind}.zip"
        assert starter.read_bytes() == (rebuilt / starter.name).read_bytes()
        assert f"{sha256(starter.read_bytes()).hexdigest()}  {starter.name}" in checksums
        with ZipFile(starter) as z:
            assert {"Setup.cmd", "START-HERE.txt", "setup_mod.py"} <= set(z.namelist())
            z.extractall(root)
        setup = root / "setup_mod.py"
        run(root / "package.py", "--archives", archives, reject="personalize")
        run(setup, answers="Example\ncon\nTest\n", reject="non-reserved ID")
        run(setup, answers="Demo\n\nAuthor\n" + "x" * 4097 + "\n", reject="4096")
        stale = root / "mod.json.new"
        stale.write_text("preserve")
        project = root / ("tools" if kind == "script-mod" else "Server") / f"{mod_id}.csproj"
        project.write_text("preserve")
        run(setup, answers=f"Hello\n{mod_id}\nAuthor\n\n", reject="Move it outside")
        assert project.read_text() == "preserve"
        project.unlink()
        run(setup, answers=f'Hello "{kind}"\ncon\n\nTest Author\n\n')
        assert stale.read_text() == "preserve"
        run(setup, reject="Already configured")
        for file in ("Server/Greeting.cs", "package.py", "README.md", ".github/workflows/release.yml",
                     project.relative_to(root)):
            assert (root / file).read_text(encoding="utf-8") == (cli / file).read_text(encoding="utf-8")
        manifest = root / "mod.json"
        data = json.loads(manifest.read_bytes())
        assert data["name"] == f'Hello "{kind}"' and data["id"] == mod_id
        assert json.loads((cli / "mod.json").read_bytes()) == dict(data, name='Hello "World"')
        build = [root / "package.py", "--server", server, "--archives", archives]
        run(*build, "--tag", "other-v1.0.0", reject="expected tag")
        assert not (root / "out").exists()
        nested = root / "Server" / "Extras" / "Feature.cs"
        nested.parent.mkdir()
        nested.write_text("invalid code")
        run(*build, reject="directly into Server/")
        nested.unlink()
        payload = "Greeting.cs" if kind == "script-mod" else mod_id + ".dll"
        for version in ["1.0.0", "1.0.1"]:
            expected = {"mod.json", payload}
            if version == "1.0.1":
                data["version"] = version
                manifest.write_text(json.dumps(data), encoding="utf-8")
                (root / "settings.json").write_text("{}", encoding="utf-8")
                expected.add("settings.json")
            run(*build, "--tag", f"{mod_id}-v{version}")
            package = root / "out" / f"{mod_id}-{version}.zip"
            assert package.with_suffix(".zip.sha256").read_text().strip() == sha256(package.read_bytes()).hexdigest()
            with ZipFile(package) as z:
                assert sorted(z.namelist()) == sorted(expected)
                assert z.read("mod.json") == manifest.read_bytes()
            print(f"Verified {package.name}")
        # A failed second replace must leave the prior ZIP intact.
        sidecar = package.with_suffix(".zip.sha256")
        sidecar.unlink()
        sidecar.mkdir()
        package.write_bytes(b"previous")
        run(*build, reject=".zip.sha256")
        assert package.read_bytes() == b"previous"
        data["nativeClient"] = {}
        manifest.write_text(json.dumps(data), encoding="utf-8")
        run(*build, reject="nativeClient")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--server", type=Path, required=True)
    parser.add_argument("--archives", type=Path, required=True)
    parser.add_argument("--starters", type=Path, help="also verify the exact ZIPs to publish")
    args = parser.parse_args()
    with TemporaryDirectory() as work:
        exercise(Path(work), args.server.resolve(), args.archives.resolve(), args.starters)
