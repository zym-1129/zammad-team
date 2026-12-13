"""Find the independent environment and start the application."""
import os
import argparse
from pathlib import Path
import subprocess
import sys
from setup_environment import default_tools_root, environment_python


if __name__ == "__main__":
    parser = argparse.ArgumentParser(add_help=False)
    parser.add_argument("--tools-root", type=Path, default=default_tools_root())
    options, server_args = parser.parse_known_args()
    tools = options.tools_root.resolve()
    python = environment_python(tools)
    if not python.exists():
        raise SystemExit("Project environment not found. Run setup.cmd first.")
    root = Path(__file__).resolve().parents[1]
    env = {**os.environ, "TICKET_DATA_DIR": os.environ.get("TICKET_DATA_DIR", str(tools / "Data")), "PYTHONUTF8": "1"}
    try:
        result = subprocess.run([str(python), "-u", str(root / "scripts/run_server.py"), *server_args], cwd=root, env=env)
        raise SystemExit(result.returncode)
    except KeyboardInterrupt:
        pass
