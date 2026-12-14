"""Install the selected dependencies and apply migrations without resetting data."""
import argparse
import os
from pathlib import Path
import subprocess
import sys
import venv


def default_tools_root():
    if os.environ.get("TICKET_TOOLS_DIR"):
        return Path(os.environ["TICKET_TOOLS_DIR"]).expanduser().resolve()
    return Path("D:/TicketSystemTools") if os.name == "nt" and Path("D:/").exists() else Path.home() / "TicketSystemTools"


def environment_python(tools_root):
    return tools_root / "Environments" / "team-ticket" / ("Scripts/python.exe" if os.name == "nt" else "bin/python")


def main():
    parser = argparse.ArgumentParser(description="Prepare the team ticket system without resetting existing data.")
    parser.add_argument("--tools-root", type=Path, default=default_tools_root())
    parser.add_argument("--demo", action="store_true", help="Create disposable local demo accounts and examples.")
    args = parser.parse_args()
    if sys.version_info[:2] != (3, 14):
        raise SystemExit("Please run this setup with Python 3.14.")
    root = Path(__file__).resolve().parents[1]
    tools = args.tools_root.resolve()
    python = environment_python(tools)
    if not python.exists():
        print(f"Creating project environment: {python.parent.parent}", flush=True)
        venv.EnvBuilder(with_pip=True).create(python.parent.parent)
    subprocess.run([str(python), "-m", "pip", "install", "--disable-pip-version-check", "-r", str(root / "requirements.txt")], check=True)
    subprocess.run([str(python), "-m", "pip", "check"], check=True)
    env = {**os.environ, "TICKET_DATA_DIR": os.environ.get("TICKET_DATA_DIR", str(tools / "Data")), "PYTHONUTF8": "1"}
    subprocess.run([str(python), str(root / "manage.py"), "migrate", "--noinput"], cwd=root, env=env, check=True)
    if args.demo:
        subprocess.run([str(python), str(root / "manage.py"), "seed_demo"], cwd=root, env=env, check=True)
    print("Setup complete. Run start.cmd on Windows, or scripts/start.py with the same tools root.")


if __name__ == "__main__":
    try:
        main()
    except subprocess.CalledProcessError as error:
        raise SystemExit(error.returncode) from None
