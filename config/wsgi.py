import os
os.environ.setdefault("DJANGO_SETTINGS_MODULE", "config.settings")
from django.core.wsgi import get_wsgi_application
from django.contrib.staticfiles.handlers import StaticFilesHandler

# This single-process static handler is for the course's local/LAN demonstration.
application = StaticFilesHandler(get_wsgi_application())
