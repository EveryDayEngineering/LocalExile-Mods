"""Exercise the author journey in disposable folders, with no GitHub writes."""
import argparse
from hashlib import sha256
import json
import os
from pathlib import Path
import shutil
import subprocess
import sys
from tempfile import TemporaryDirectory
from zipfile import ZipFile

from setup_mod import BUILTIN_MODULES


def run(*args, reject=None, answers=""):
    result = subprocess.run([sys.executable, *args], input=answers, capture_output=True, text=True)
    output = result.stdout + result.stderr
    if (not reject and result.returncode) or (reject and (not result.returncode or reject not in output)):
        raise RuntimeError(f"Unexpected result for {args}:\n{output}")


def exercise(folder, server, archives, starters):
    modules_dir = server / "Modules"
    if modules_dir.is_dir():
        actual = {p.parent.name.lower() for p in modules_dir.rglob("module.json")}
        assert actual <= BUILTIN_MODULES, f"Update BUILTIN_MODULES with: {sorted(actual - BUILTIN_MODULES)}"

    # Copy the templates alone so accidental dependencies on the collection fail.
    templates = folder / "collection" / "templates"
    shutil.copytree(Path(__file__).resolve().parent, templates)
    rebuilt = folder / "rebuilt"
    run(templates / "build_starters.py", "--out", rebuilt)
    if starters is None:
        starters = folder / "rebuilt-second"
        run(templates / "build_starters.py", "--out", starters)
    checksums = (starters / "SHA256SUMS.txt").read_text().splitlines()
    create = templates / "create.py"
    identity = ["--name", 'Hello "World"', "--author", "Test Author"]
    for invalid in ["../escape", "con", "Upper"]:
        run(create, "script-mod", invalid, folder / "invalid", *identity, reject="non-reserved ID")
    run(create, "script-mod", "harvest", folder / "invalid", *identity, reject="built-in LocalExile module ID")
    run(create, "script-mod", "demo", folder / "invalid", "--name", " ", "--author", "Test", reject="printable")
    run(create, "script-mod", "demo", templates / "demo", *identity, reject="outside LocalExile-Mods")

    # Place a hostile Directory.Build.props above the downloaded projects to prove build isolation.
    hosted_root = folder / "isolated-host"
    hosted_root.mkdir()
    (hosted_root / "Directory.Build.props").write_text(
        "<Project><PropertyGroup><OutputPath>../../escaped/</OutputPath>"
        "<AppendTargetFrameworkToOutputPath>false</AppendTargetFrameworkToOutputPath>"
        "</PropertyGroup></Project>\n",
        encoding="utf-8",
    )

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
        assert (root / "Directory.Build.props").is_file()
        assert (root / "README.md").is_file() and (root / ".gitignore").is_file()
        # Exercise the actual downloadable project, including setup and a second release.
        cli = root
        root = hosted_root / f"download {kind}"
        starter = starters / f"{kind}.zip"
        assert starter.read_bytes() == (rebuilt / starter.name).read_bytes()
        assert f"{sha256(starter.read_bytes()).hexdigest()}  {starter.name}" in checksums
        with ZipFile(starter) as z:
            assert {"Setup.cmd", "START-HERE.txt", "setup_mod.py", "Directory.Build.props"} <= set(z.namelist())
            z.extractall(root)
        setup = root / "setup_mod.py"
        run(root / "package.py", "--archives", archives, reject="personalize")
        run(setup, answers="Example\ncon\nTest\n", reject="non-reserved ID")
        run(setup, answers="Harvest\nharvest\n", reject="built-in LocalExile module ID")
        run(setup, answers="Demo\n\nAuthor\n" + "x" * 4097 + "\n", reject="4096")

        # Non-object mod.json must stop cleanly without a TypeError traceback.
        bad_manifest = folder / f"bad-manifest-{kind}"
        with ZipFile(starter) as z:
            z.extractall(bad_manifest)
        (bad_manifest / "mod.json").write_text("[]", encoding="utf-8")
        run(bad_manifest / "setup_mod.py", reject="unmodified starter manifest")

        # Entering a built-in module name such as "Harvest" suggests a non-colliding ID.
        harvest_suggest = folder / f"harvest-suggest-{kind}"
        with ZipFile(starter) as z:
            z.extractall(harvest_suggest)
        run(harvest_suggest / "setup_mod.py", answers="Harvest\n\nTest Author\nCustom summary\n")
        hdata = json.loads((harvest_suggest / "mod.json").read_bytes())
        assert hdata["id"] == "my-harvest" and hdata["description"] == "Custom summary"
        placeholder_dir = harvest_suggest / ("tools" if kind == "script-mod" else "Server")
        assert not (placeholder_dir / "replace-me.csproj").exists()
        assert (placeholder_dir / "my-harvest.csproj").is_file()

        # Verify Setup.cmd works in a path with spaces and propagates non-zero exit codes on Windows.
        if os.name == "nt":
            cmd_dir = folder / f"cmd path {kind}"
            with ZipFile(starter) as z:
                z.extractall(cmd_dir)
            cmd_fail = subprocess.run(
                ["cmd", "/c", str(cmd_dir / "Setup.cmd")],
                input="Example\ncon\n\n",
                capture_output=True,
                text=True,
            )
            assert cmd_fail.returncode != 0, f"Expected Setup.cmd failure exit code, got 0:\n{cmd_fail.stdout}"

        stale = root / "mod.json.new"
        stale.write_text("preserve")
        project = root / ("tools" if kind == "script-mod" else "Server") / f"{mod_id}.csproj"
        project.write_text("preserve")
        run(setup, answers=f"Hello\n{mod_id}\nAuthor\n\n", reject="Move it outside")
        assert project.read_text() == "preserve"
        project.unlink()
        # Blank name re-prompts cleanly; invalid ID retries; Enter accepts suggested ID.
        run(setup, answers=f' \nHello "{kind}"\ncon\n\nTest Author\n\n')
        assert stale.read_text() == "preserve"
        assert not project.with_name("replace-me.csproj").exists()
        run(setup, reject="Already configured")

        # Verify downloaded .gitignore excludes setup files without hiding user files.
        subprocess.run(["git", "init", "--quiet", str(root)], check=True)
        for ignored in ("Setup.cmd", "setup_mod.py", "START-HERE.txt", ".setup-tmp/mod.json"):
            chk = subprocess.run(["git", "-C", str(root), "check-ignore", "-q", ignored])
            assert chk.returncode == 0, f"Expected {ignored} to be git-ignored"
        assert subprocess.run(["git", "-C", str(root), "check-ignore", "-q", "mod.json.new"]).returncode != 0

        for file in ("Server/Greeting.cs", "package.py", "README.md", "Directory.Build.props",
                     ".github/workflows/release.yml", project.relative_to(root)):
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
        stray_root_cs = root / "Stray.cs"
        stray_root_cs.write_text("// stray")
        run(*build, reject="directly into Server/")
        stray_root_cs.unlink()
        if kind == "server-mod":
            leftover = root / "Server" / "replace-me.csproj"
            leftover.write_text("<Project />")
            run(*build, reject="keep only one .csproj in Server/")
            leftover.unlink()

        payload = "Greeting.cs" if kind == "script-mod" else mod_id + ".dll"
        for version in ["1.0.0", "1.0.1"]:
            expected = {"mod.json", payload}
            if version == "1.0.1":
                data["version"] = version
                manifest.write_text(json.dumps(data), encoding="utf-8")
                (root / "settings.json").write_text(
                    json.dumps({"settings": {"greeting": {"type": "string", "label": "Greeting", "default": "Hello"}}}),
                    encoding="utf-8",
                )
                expected.add("settings.json")
            run(*build, "--tag", f"{mod_id}-v{version}")
            package = root / "out" / f"{mod_id}-{version}.zip"
            assert package.with_suffix(".zip.sha256").read_text().strip() == sha256(package.read_bytes()).hexdigest()
            with ZipFile(package) as z:
                assert sorted(z.namelist()) == sorted(expected)
                assert z.read("mod.json") == manifest.read_bytes()
            print(f"Verified {package.name}")
        assert not (hosted_root / "escaped").exists(), "Ancestor Directory.Build.props escaped output!"

        # Verify the verbatim /ping example from Agents/docs/dev/modding.md compiles in both starters.
        greeting_path = root / "Server" / "Greeting.cs"
        original_greeting = greeting_path.read_text(encoding="utf-8")
        greeting_path.write_text(
            'public sealed class Ping : IMod\n'
            '{\n'
            '    public void Load(IModContext mod) => GameEvents.Command(\n'
            '        mod.Manifest.Id, "ping", "/ping", (conn, args) => conn.Commands!.Reply("pong"));\n'
            '}\n',
            encoding="utf-8",
        )
        run(*build, "--tag", f"{mod_id}-v1.0.1")
        greeting_path.write_text(original_greeting, encoding="utf-8")

        if kind == "server-mod":
            bad_asm = dict(data, assembly="WrongName.dll")
            manifest.write_text(json.dumps(bad_asm), encoding="utf-8")
            run(*build, reject="expected compiled assembly")
            manifest.write_text(json.dumps(data), encoding="utf-8")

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
