"""Build the redistributable runtime and native launcher using developer tools."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import zipfile

PYTHON_URL = "https://www.python.org/ftp/python/3.14.6/python-3.14.6-embed-amd64.zip"
# Pinned artifact from python.org. Update together with the version and manifest.
PYTHON_SHA256 = "df901e84a896ff1ee720ad03377e0c8d8c2244fda79808aeeaff6316df1cb75c"


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--python-zip", type=Path, required=True)
    parser.add_argument("--wheels", type=Path, required=True)
    parser.add_argument("--build-dir", type=Path, required=True)
    options = parser.parse_args()
    if os.name != "nt" or sys.version_info[:2] != (3, 14):
        raise SystemExit("Build on Windows x64 with Python 3.14.")
    root = Path(__file__).resolve().parents[1]
    original = options.python_zip.read_bytes()
    if hashlib.sha256(original).hexdigest() != PYTHON_SHA256:
        raise SystemExit("The Python ZIP does not match the pinned checksum.")
    options.build_dir.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(prefix="ticket-portable-", dir=options.build_dir) as temp:
        staging = Path(temp).resolve()
        assert staging.is_relative_to(options.build_dir.resolve())
        runtime = staging / "runtime"
        with zipfile.ZipFile(options.python_zip) as archive:
            archive.extractall(runtime)
        (runtime / "python314._pth").write_text(
            "python314.zip\n.\nLib/site-packages\n", encoding="utf-8")
        subprocess.run([sys.executable, "-m", "pip", "install", "--no-compile", "--no-index",
            "--find-links", str(options.wheels.resolve()), "--target", str(runtime / "Lib/site-packages"),
            "-r", str(root / "requirements.txt")], check=True)
        # No pip, virtual environment, .pth execution or machine-specific paths.
        destination = root / "runtime"
        destination.mkdir(exist_ok=True)
        bundle = destination / "windows-x64.zip"
        with zipfile.ZipFile(bundle, "w", compression=zipfile.ZIP_DEFLATED, compresslevel=9) as archive:
            for path in sorted(runtime.rglob("*")):
                relative = path.relative_to(runtime)
                if path.is_file() and not any(part in ("Scripts", "bin", "__pycache__") for part in relative.parts):
                    entry = zipfile.ZipInfo(relative.as_posix(), date_time=(2026, 1, 1, 0, 0, 0))
                    entry.compress_type = zipfile.ZIP_DEFLATED
                    archive.writestr(entry, path.read_bytes(), compresslevel=9)
        dependencies = [line.strip() for line in (root / "requirements.txt").read_text().splitlines()
                        if line.strip() and not line.startswith("#")]
        manifest = {"python": "3.14.6", "platform": "Windows x64", "archive": bundle.name,
            "sha256": hashlib.sha256(bundle.read_bytes()).hexdigest(), "bytes": bundle.stat().st_size,
            "python_source": PYTHON_URL, "python_source_sha256": PYTHON_SHA256,
            "requirements_sha256": hashlib.sha256((root / "requirements.txt").read_bytes()).hexdigest(),
            "dependencies": dependencies,
            "licenses": "Python LICENSE.txt and each package's .dist-info license files are inside the archive."}
        (destination / "windows-x64.json").write_text(json.dumps(manifest, indent=2) + "\n", encoding="utf-8")
    compiler = Path(os.environ["WINDIR"]) / "Microsoft.NET/Framework64/v4.0.30319/csc.exe"
    common = [str(compiler), "/nologo", "/target:winexe", "/platform:anycpu", "/optimize+",
        "/r:System.Windows.Forms.dll", "/r:System.Drawing.dll", "/r:System.Web.Extensions.dll",
        "/r:System.IO.Compression.dll", "/r:System.IO.Compression.FileSystem.dll"]
    sources = [str(root / "desktop" / name) for name in
        ("Launcher.cs", "NetworkSupport.cs", "TailscaleInstaller.cs", "Uninstaller.cs", "Updater.cs")]
    for entry, name in (("Program", "小组工单.exe"), ("UninstallProgram", "卸载小组工单.exe"), ("UpdateProgram", "desktop/更新助手.exe")):
        subprocess.run(common + ["/main:" + entry, "/out:" + str(root / name)] + sources, check=True)
    print("Portable runtime and launcher built:", manifest["sha256"], manifest["bytes"], "bytes")


if __name__ == "__main__":
    main()
