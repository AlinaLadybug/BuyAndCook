"""Polite cached page fetching: one browser session, one page at a time, 3 s apart."""
import hashlib
import re
import time
from pathlib import Path
from urllib.parse import urlsplit

from scrapling.fetchers import StealthySession

ROOT = Path(__file__).resolve().parents[2]
CACHE = ROOT / "artifacts" / "cache"
DELAY = 3.0

# "User-agent: *" Disallow rules of https://cookpad.com/robots.txt
DISALLOWED = [
    "/user/confirm_premium_navi", "/*?_pxhc=*", "/*/recipes/*/reactions",
    "/*/recipes/*/similar_recipes", "/*/recipes/*/newer_premium_recipes",
    "/*/recipes/*/cooksnaps_section", "/*/me/recipes/*/bookmark_folders",
    "/*/recipes/*/print", "/*/activity_logs", "/*/service_feedbacks",
]


class Blocked(RuntimeError):
    pass


class Gone(Blocked):
    """The page no longer exists; the site did answer."""


def allowed(url):
    parts = urlsplit(url)
    path = parts.path + (f"?{parts.query}" if parts.query else "")
    return not any(re.match(re.escape(rule).replace(r"\*", ".*"), path) for rule in DISALLOWED)


class Fetcher:
    def __init__(self):
        self.session = None
        self.last = 0.0

    def __enter__(self):
        return self

    def __exit__(self, *exc):
        if self.session:
            self.session.__exit__(*exc)

    def get(self, url):
        """Return the page HTML, from the cache when present."""
        if not allowed(url):
            raise Blocked(f"robots.txt disallows {url}")
        path = CACHE / f"{hashlib.sha1(url.encode()).hexdigest()}.html"
        if path.exists():
            return path.read_text(encoding="utf-8")
        if self.session is None:
            self.session = StealthySession(headless=True, locale="uk-UA", google_search=False,
                                           network_idle=True, disable_resources=True)
            self.session.__enter__()
        time.sleep(max(0.0, self.last + DELAY - time.monotonic()))
        page = self.session.fetch(url)
        self.last = time.monotonic()
        html = page.html_content
        if page.status in (404, 410):
            raise Gone(f"status {page.status} at {url}")
        if page.status != 200 or re.search(r"g-recaptcha|h-captcha|cf-turnstile|px-captcha|Client Challenge", html):
            title = page.css("title::text").get()
            raise Blocked(f"status {page.status}, title {title!r} at {url}")
        CACHE.mkdir(parents=True, exist_ok=True)
        path.write_text(html, encoding="utf-8")
        return html
