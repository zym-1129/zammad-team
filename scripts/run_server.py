"""Run the course demonstration server, with local static assets and private uploads."""
import argparse
import os
from pathlib import Path
import sys


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--host", default="127.0.0.1")
    parser.add_argument("--port", type=int, default=8000)
    parser.add_argument("--data-dir", type=Path)
    args = parser.parse_args()
    if args.data_dir:
        os.environ["TICKET_DATA_DIR"] = str(args.data_dir.resolve())
    sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
    os.environ.setdefault("DJANGO_SETTINGS_MODULE", "config.settings")
    from config.wsgi import application
    from waitress import serve
    from django.core.management import call_command
    call_command("check")
    print(f"工单系统：http://{args.host}:{args.port}（按 Ctrl+C 停止）", flush=True)
    serve(application, host=args.host, port=args.port, threads=4, max_request_body_size=18 * 1024 * 1024)


if __name__ == "__main__":
    main()
