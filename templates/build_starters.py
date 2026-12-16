"""Build two reproducible starter downloads from the same files as the CLI."""
import argparse
from hashlib import sha256
from pathlib import Path
from tempfile import TemporaryDirectory
from zipfile import ZipFile, ZipInfo, ZIP_DEFLATED

from create import HERE, create
from setup_mod import PLACEHOLDER

KINDS = ("script-mod", "server-mod")
SETUP = ("START-HERE.txt", "Setup.cmd", "setup_mod.py")


def build(output):
    output.mkdir(parents=True, exist_ok=True)
    sums = []
    with TemporaryDirectory() as temp:
        for kind in KINDS:
            root = Path(temp) / kind
            create(kind, PLACEHOLDER, "My Mod", "Your Name", root)
            files = {p.relative_to(root).as_posix(): p for p in root.rglob("*") if p.is_file()}
            files.update({name: HERE / name for name in SETUP})
            package = output / f"{kind}.zip"
            with ZipFile(package, "w") as archive:
                for name, path in sorted(files.items()):
                    text = path.read_text(encoding="utf-8")
                    if name == ".gitignore":
                        if text and not text.endswith("\n"):
                            text += "\n"
                        text += "/.setup-*/\n" + "".join(f"/{file}\n" for file in SETUP)
                    if name == "Setup.cmd":
                        text = text.replace("\n", "\r\n")
                    info = ZipInfo(name)
                    info.create_system = 3
                    info.external_attr = 0o100644 << 16
                    archive.writestr(info, text.encode(), compress_type=ZIP_DEFLATED)
            sums.append(f"{sha256(package.read_bytes()).hexdigest()}  {package.name}\n")
    (output / "SHA256SUMS.txt").write_text("".join(sums), encoding="ascii", newline="\n")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--out", type=Path, default=HERE.parent / "out" / "starters")
    build(parser.parse_args().out)
