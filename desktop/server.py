"""Private worker owned by the Windows launcher; no global Python is needed."""
import argparse
import io
import ipaddress
import json
import logging
import os
from pathlib import Path
import sys
import threading


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--data-dir", type=Path, required=True)
    parser.add_argument("--host", default="127.0.0.1", type=ipaddress.IPv4Address)
    parser.add_argument("--port", default=8000, type=int)
    options = parser.parse_args()
    root = Path(__file__).resolve().parents[1]
    sys.path.insert(0, str(root))
    data = options.data_dir.resolve()
    data.mkdir(parents=True, exist_ok=True)
    os.environ["TICKET_DATA_DIR"] = str(data)
    os.environ["DJANGO_SETTINGS_MODULE"] = "config.settings"
    host = str(options.host)
    # Only the address selected in the launcher is exposed, never a wildcard.
    os.environ["TICKET_ALLOWED_HOSTS"] = "127.0.0.1,localhost," + host
    os.environ["TICKET_DEBUG"] = "0"
    log = data / "desktop.log"
    logging.basicConfig(filename=log, encoding="utf-8", level=logging.INFO,
                        format="%(asctime)s %(levelname)s %(message)s")
    stop = threading.Event()

    def watch_parent():
        # EOF also stops the service when the launcher exits unexpectedly.
        for line in sys.stdin:
            if line.strip() == "stop":
                break
        stop.set()

    threading.Thread(target=watch_parent, daemon=True).start()
    import msvcrt
    lock = (data / ".desktop.lock").open("a+b")
    # Reading the locked byte would itself fail on Windows before we could
    # provide the friendly duplicate-instance message.
    if os.fstat(lock.fileno()).st_size == 0:
        lock.write(b"0")
        lock.flush()
    lock.seek(0)
    try:
        msvcrt.locking(lock.fileno(), msvcrt.LK_NBLCK, 1)
    except OSError:
        raise RuntimeError("这个数据目录已有桌面服务运行，请回到原启动器窗口。") from None
    server = None
    try:
        import django
        django.setup()
        from django.core.management import call_command
        from django.db import connections
        output = io.StringIO()
        call_command("migrate", interactive=False, verbosity=0, stdout=output)
        call_command("seed_demo", stdout=output)
        if stop.is_set():
            return
        from config.wsgi import application
        from waitress import create_server, wasyncore
        # A fixed port keeps the shared address stable; 0 is for isolated tests.
        server = create_server(application, host=host, port=options.port, threads=4,
                               max_request_body_size=18 * 1024 * 1024)
        details = {"url": f"http://{host}:{server.effective_port}",
                   "data_dir": str(data), "python": sys.version.split()[0],
                   "runtime": sys.executable, "pid": os.getpid()}
        print("READY:" + json.dumps(details, ensure_ascii=False), flush=True)
        while not stop.is_set():
            wasyncore.loop(timeout=0.2, count=1, map=server._map)
    finally:
        if server is not None:
            server.close()
            server.task_dispatcher.shutdown(timeout=10)
            wasyncore.close_all(server._map)
        if "connections" in locals():
            connections.close_all()
        lock.seek(0)
        msvcrt.locking(lock.fileno(), msvcrt.LK_UNLCK, 1)
        lock.close()
    print("STOPPED", flush=True)


if __name__ == "__main__":
    try:
        main()
    except Exception as error:
        logging.exception("Desktop service failed")
        print("ERROR:" + str(error), flush=True)
        raise SystemExit(1) from None
