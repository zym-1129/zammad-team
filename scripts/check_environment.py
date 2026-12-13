"""Check dependencies without creating project users, tickets or a database file."""

import hashlib
import io
import json
import secrets
import sqlite3
import sys
import threading
import urllib.request
from importlib.metadata import version
from pathlib import Path


def check_environment():
    import django
    from django.conf import settings
    from django.core.checks import run_checks
    from django.core.wsgi import get_wsgi_application
    from django.db import connection
    from django.http import JsonResponse
    from django.template import Context, Engine
    from django.urls import path
    from PIL import Image
    from waitress.server import create_server

    print(f"Python: {sys.version.split()[0]}")
    for package in ("Django", "waitress", "Pillow"):
        print(f"{package}: {version(package)}")
    print(f"SQLite: {sqlite3.sqlite_version}")

    settings.configure(
        SECRET_KEY=secrets.token_urlsafe(32),
        DEBUG=False,
        ALLOWED_HOSTS=["127.0.0.1"],
        ROOT_URLCONF=__name__,
        INSTALLED_APPS=[],
        MIDDLEWARE=[],
        DATABASES={"default": {"ENGINE": "django.db.backends.sqlite3", "NAME": ":memory:"}},
    )
    global urlpatterns
    urlpatterns = [path("health/", lambda request: JsonResponse({"status": "ok"}))]
    django.setup()
    errors = [item for item in run_checks() if item.is_serious()]
    if errors:
        raise RuntimeError("Django checks failed: " + "; ".join(str(item) for item in errors))

    try:
        with connection.cursor() as cursor:
            cursor.execute("CREATE TABLE environment_check (value TEXT)")
            cursor.execute("INSERT INTO environment_check (value) VALUES (%s)", ["saved"])
            cursor.execute("SELECT value FROM environment_check")
            if cursor.fetchone() != ("saved",):
                raise RuntimeError("SQLite read/write check failed")
    finally:
        connection.close()
    print("PASS: Django checks and SQLite in-memory read/write")

    rendered = Engine().from_string("Hello {{ name }}").render(Context({"name": "team"}))
    if rendered != "Hello team":
        raise RuntimeError("Django template rendering failed")
    print("PASS: Django template rendering")

    for image_format in ("PNG", "JPEG"):
        buffer = io.BytesIO()
        Image.new("RGB", (2, 2), "white").save(buffer, format=image_format)
        buffer.seek(0)
        with Image.open(buffer) as image:
            image.verify()
    print("PASS: PNG/JPEG image handling")

    vendor = Path(__file__).resolve().parents[1] / "static" / "vendor" / "bootstrap"
    manifest = json.loads((vendor / "manifest.json").read_text(encoding="utf-8"))
    for entry in manifest["files"]:
        digest = hashlib.sha256((vendor / entry["path"]).read_bytes()).hexdigest()
        if digest != entry["sha256"]:
            raise RuntimeError("Bootstrap asset checksum mismatch: " + entry["path"])
    print(f"PASS: Bootstrap {manifest['version']} local asset checksums")

    server = create_server(get_wsgi_application(), host="127.0.0.1", port=0,
                           threads=1, asyncore_loop_timeout=0.1)
    thread = threading.Thread(target=server.run, daemon=True)
    thread.start()
    try:
        opener = urllib.request.build_opener(urllib.request.ProxyHandler({}))
        request = urllib.request.Request(
            f"http://127.0.0.1:{server.effective_port}/health/",
            headers={"Connection": "close"},
        )
        with opener.open(request, timeout=10) as response:
            if response.status != 200 or json.load(response) != {"status": "ok"}:
                raise RuntimeError("Waitress/Django HTTP check failed")
        print("PASS: Waitress served Django HTTP 200 on loopback")
    finally:
        server.task_dispatcher.shutdown()
        server.close()
        thread.join(timeout=2)
    if thread.is_alive():
        raise RuntimeError("Temporary HTTP server did not stop")
    print("Environment checks passed. Temporary server stopped; no business data created.")


if __name__ == "__main__":
    try:
        check_environment()
    except Exception as error:
        print(f"FAIL: {error}", file=sys.stderr)
        raise SystemExit(1) from None
