"""
Seed quotes for Day 11 profiling THROUGH THE API (POST /api/quotes), so every
row passes the same auth, validation and domain rules as real traffic.

Data shape: --authors distinct authors, quotes spread evenly across them
(default 1,000 authors x 50 quotes = 50,000 rows). Author names and texts are
deterministic, so a run is repeatable; texts are unique (they end in #<index>).

Usage (API must be running, e.g. on http://localhost:5130):
    python scripts/seed-quotes.py
    python scripts/seed-quotes.py --total 50000 --authors 1000 --workers 16
    python scripts/seed-quotes.py --start-index 30000   # resume after a stop

Only the Python standard library is used.
"""
import argparse
import http.client
import json
import sys
import threading
import time
from concurrent.futures import ThreadPoolExecutor
from urllib.parse import urlparse

FIRST_NAMES = [
    "Ada", "Alan", "Amara", "Anika", "Arjun", "Beatrice", "Bilal", "Carmen",
    "Chen", "Dara", "Diego", "Elif", "Emeka", "Farah", "Felix", "Grace",
    "Hana", "Ibrahim", "Ines", "Ivan", "Jonas", "Kavya", "Kenji", "Lena",
    "Luca", "Maya", "Mateo", "Nadia", "Noah", "Olga", "Omar", "Priya",
    "Ravi", "Rosa", "Sana", "Soren", "Tariq", "Uma", "Yara", "Zoe",
]
LAST_NAMES = [
    "Achebe", "Barros", "Costa", "Dubois", "Eriksen", "Fischer", "Gupta",
    "Haddad", "Ivanova", "Jensen", "Kowalski", "Lindqvist", "Mehta", "Nakamura",
    "Okafor", "Petrov", "Quinn", "Rossi", "Sato", "Tanaka", "Umarov", "Varga",
    "Weber", "Xu", "Yilmaz",
]
OPENINGS = [
    "Patience is", "Every small step is", "Curiosity remains", "A quiet mind is",
    "Kindness becomes", "Courage is", "Honest work is", "Learning stays",
    "Simplicity is", "Hope remains",
]
ENDINGS = [
    "the beginning of wisdom", "a lamp in the dark", "stronger than any wall",
    "the root of every good habit", "worth more than gold",
    "the bridge between today and tomorrow", "a seed that grows in silence",
    "the art of seeing clearly", "a gift we give ourselves",
    "the shortest road to peace",
]


def author_name(index: int) -> str:
    # 40 first x 25 last = 1,000 unique names before a numeric suffix is needed.
    first = FIRST_NAMES[index % len(FIRST_NAMES)]
    last = LAST_NAMES[(index // len(FIRST_NAMES)) % len(LAST_NAMES)]
    cycle = index // (len(FIRST_NAMES) * len(LAST_NAMES))
    return f"{first} {last}" if cycle == 0 else f"{first} {last} {cycle + 1}"


def quote_for(i: int, authors: int) -> dict:
    author = author_name(i % authors)
    text = f"{OPENINGS[i % len(OPENINGS)]} {ENDINGS[(i // len(OPENINGS)) % len(ENDINGS)]}. #{i}"
    return {"author": author, "text": text}


class Api:
    """One keep-alive connection per thread; a shared token refreshed on 401."""

    def __init__(self, base_url: str, email: str, password: str):
        parsed = urlparse(base_url)
        self.host, self.port = parsed.hostname, parsed.port or 80
        self.email, self.password = email, password
        self.local = threading.local()
        self.token_lock = threading.Lock()
        self.token = None

    def _conn(self) -> http.client.HTTPConnection:
        conn = getattr(self.local, "conn", None)
        if conn is None:
            conn = http.client.HTTPConnection(self.host, self.port, timeout=30)
            self.local.conn = conn
        return conn

    def _send(self, method, path, body, token=None):
        headers = {"Content-Type": "application/json"}
        if token:
            headers["Authorization"] = f"Bearer {token}"
        for attempt in range(2):
            conn = self._conn()
            try:
                conn.request(method, path, json.dumps(body), headers)
                response = conn.getresponse()
                return response.status, response.read()
            except (http.client.HTTPException, OSError):
                conn.close()
                self.local.conn = None
                if attempt == 1:
                    raise
        raise RuntimeError("unreachable")

    def login(self, stale_token=None) -> str:
        with self.token_lock:
            # Another thread may already have refreshed it.
            if self.token and self.token != stale_token:
                return self.token
            status, body = self._send("POST", "/api/auth/login",
                                      {"email": self.email, "password": self.password})
            if status != 200:
                raise SystemExit(f"Login failed ({status}): {body[:200]!r}")
            self.token = json.loads(body)["access_token"]
            return self.token

    def create_quote(self, payload: dict) -> int:
        token = self.token or self.login()
        status, _ = self._send("POST", "/api/quotes", payload, token)
        if status == 401:  # access token expired mid-run
            status, _ = self._send("POST", "/api/quotes", payload, self.login(token))
        return status


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__,
                                     formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--base-url", default="http://localhost:5130")
    parser.add_argument("--total", type=int, default=50_000)
    parser.add_argument("--authors", type=int, default=1_000)
    parser.add_argument("--workers", type=int, default=16)
    parser.add_argument("--start-index", type=int, default=0,
                        help="first quote index to send (resume a stopped run)")
    parser.add_argument("--email", default="test@example.com")
    parser.add_argument("--password", default="TestPassword123!",
                        help="the Development test user's password")
    args = parser.parse_args()

    api = Api(args.base_url, args.email, args.password)
    api.login()

    indexes = range(args.start_index, args.total)
    created = failed = 0
    failures: dict[int, int] = {}
    counter_lock = threading.Lock()
    started = time.perf_counter()

    def send(i: int):
        nonlocal created, failed
        status = api.create_quote(quote_for(i, args.authors))
        with counter_lock:
            if status == 201:
                created += 1
            else:
                failed += 1
                failures[status] = failures.get(status, 0) + 1
            done = created + failed
            if done % 5_000 == 0:
                rate = done / (time.perf_counter() - started)
                print(f"  {done:>6} / {len(indexes)} sent  ({rate:,.0f} req/s)", flush=True)

    print(f"Seeding {len(indexes)} quotes ({args.authors} authors) via {args.base_url} "
          f"with {args.workers} workers...")
    with ThreadPoolExecutor(max_workers=args.workers) as pool:
        list(pool.map(send, indexes))

    elapsed = time.perf_counter() - started
    print(f"Done in {elapsed:,.1f}s: {created} created, {failed} failed"
          + (f" {failures}" if failures else ""))
    return 0 if failed == 0 else 1


if __name__ == "__main__":
    sys.exit(main())
