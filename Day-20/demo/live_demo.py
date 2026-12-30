"""Day 20 live demo driver: crash the outbox relay after publish, restart, prove recovery.
Usage: python demo.py <inmemory|servicebus> <port> <outdir>
Writes: run1.log, run2.log (API console output), transcript.txt (requests/responses).
Secrets (dev user password, tokens) are never written; the dev user's email is masked."""
import json, os, subprocess, sys, time, urllib.request, urllib.error, datetime

MODE, PORT, OUT = sys.argv[1], sys.argv[2], sys.argv[3]
APP = r"C:\Users\Prachi\thinkschool\Day-20\QuotesApi\QuotesApi"
BASE = f"http://localhost:{PORT}"
os.makedirs(OUT, exist_ok=True)

secrets = json.load(open(os.path.join(os.environ["APPDATA"], r"Microsoft\UserSecrets\5bf40f17-368c-46a9-9cf7-e0dcef44ed1c\secrets.json"), encoding="utf-8-sig"))
EMAIL, PASSWORD = secrets["DevUser:Email"], secrets["DevUser:Password"]
MASKED = EMAIL[:2] + "***@" + EMAIL.split("@")[1]

def mask(s: str) -> str:
    return s.replace(EMAIL, MASKED).replace(PASSWORD, "********")

transcript = open(os.path.join(OUT, "transcript.txt"), "w", encoding="utf-8")
def note(s=""):
    line = mask(s)
    print(line, flush=True)
    transcript.write(line + "\n"); transcript.flush()

def now(): return datetime.datetime.now().strftime("%H:%M:%S")

db = os.path.join(os.environ["TEMP"], f"quotes-day20-demo-{MODE}.db")
for suffix in ("", "-shm", "-wal"):
    try: os.remove(db + suffix)
    except FileNotFoundError: pass

base_env = dict(os.environ)
base_env.update({
    "ASPNETCORE_ENVIRONMENT": "Development",
    "ConnectionStrings__QuotesDb": f"Data Source={db}",
})
if MODE == "servicebus":
    base_env.update({
        "Messaging__Transport": "ServiceBus",
        "Messaging__FullyQualifiedNamespace": "sb-quotes-day19.servicebus.windows.net",
        "Messaging__Credential": "AzureCli",
        "Messaging__TenantId": "a5cfd5f8-e99d-41c7-915e-fb012deb6b8f",
        "Messaging__InstanceName": "day20-demo",
    })
else:
    base_env["Messaging__Transport"] = "InMemory"

def start(name, extra):
    env = dict(base_env); env.update(extra)
    log = open(os.path.join(OUT, f"{name}.log"), "w", encoding="utf-8")
    p = subprocess.Popen(["dotnet", r"bin\Debug\net10.0\QuotesApi.dll", "--urls", BASE],
                         cwd=APP, env=env, stdout=log, stderr=subprocess.STDOUT)
    return p, os.path.join(OUT, f"{name}.log")

def read(path): return open(path, encoding="utf-8", errors="replace").read()

def wait_for(path, text, timeout=120, count=1):
    end = time.time() + timeout
    while time.time() < end:
        if read(path).count(text) >= count: return True
        time.sleep(0.5)
    return False

def http(method, path, body=None, token=None):
    data = json.dumps(body).encode() if body is not None else None
    req = urllib.request.Request(BASE + path, data=data, method=method)
    req.add_header("Content-Type", "application/json")
    if token: req.add_header("Authorization", f"Bearer {token}")
    try:
        with urllib.request.urlopen(req, timeout=30) as r:
            return r.status, json.loads(r.read() or b"null")
    except urllib.error.HTTPError as e:
        return e.code, e.read().decode(errors="replace")
    except Exception as e:  # connection reset when the process dies mid-request
        return None, f"{type(e).__name__}: {e}"

def login():
    status, body = http("POST", "/api/auth/login", {"email": EMAIL, "password": PASSWORD})
    assert status == 200, (status, body)
    return body["access_token"]

def show_state(token, title):
    status, s = http("GET", "/api/dev/messaging/state", token=token)
    note(f"[{now()}] GET /api/dev/messaging/state  -> {status}   ({title})")
    for m in s["outbox"]:
        note(f"  outbox    id={m['id']} quoteId={m['quoteId']} status={m['status']} attempts={m['attempts']}")
        note(f"            lockedUntil={m['lockedUntil']} publishedAt={m['publishedAt']} lastError={m['lastError']}")
    for a in s["audit"]:
        note(f"  audit     id={a['id']} messageId={a['messageId']} quoteId={a['quoteId']} handledBy={a['handledBy']}")
    for p in s["processed"]:
        note(f"  processed messageId={p['messageId']} consumer={p['consumer']} handledBy={p['handledBy']}")
    return s

# ---------------- RUN 1: crash switch ON ----------------
note(f"=== RUN 1 ({MODE}): Outbox:SimulateCrashAfterPublish=true, LockDuration=00:01:00, PublishTimeout=00:00:10 ===")
p1, log1 = start("run1", {
    "Outbox__SimulateCrashAfterPublish": "true",
    "Outbox__LockDuration": "00:01:00",
    "Outbox__PublishTimeout": "00:00:10",
})
assert wait_for(log1, "Now listening"), "run1 did not start"
if MODE == "servicebus":
    assert wait_for(log1, "listening on quote-events/subscriptions/", count=2, timeout=60), "consumers did not start"
note(f"[{now()}] API started (pid {p1.pid})")

token = login()
note(f"[{now()}] POST /api/auth/login  as {MASKED}  -> 200 (access_token received)")
status, body = http("POST", "/api/quotes", {"author": "Day 20", "text": "Survives a relay crash"}, token)
note(f"[{now()}] POST /api/quotes  -> {status}")
note(f"  {json.dumps(body) if not isinstance(body, str) else body}")

try:
    code = p1.wait(timeout=60)
except subprocess.TimeoutExpired:
    p1.kill(); raise SystemExit("run1 did not crash")
crash_time = time.time()
note(f"[{now()}] API process exited with code {code} (FailFast = simulated crash)")

# ---------------- RUN 2: crash switch OFF ----------------
note("")
note(f"=== RUN 2 ({MODE}): restart WITHOUT the crash switch, PollInterval=00:00:05 ===")
p2, log2 = start("run2", {"Outbox__PollInterval": "00:00:05"})
try:
    assert wait_for(log2, "Now listening"), "run2 did not start"
    note(f"[{now()}] API restarted (pid {p2.pid}), {time.time() - crash_time:.0f} s after the crash")
    token = login()
    note(f"[{now()}] POST /api/auth/login  as {MASKED}  -> 200")

    s = show_state(token, "right after the restart")
    msg_id = s["outbox"][0]["id"]; quote_id = s["outbox"][0]["quoteId"]

    end = time.time() + 150
    while time.time() < end:
        s = http("GET", "/api/dev/messaging/state", token=token)[1]
        if s["outbox"][0]["status"] == "Published": break
        time.sleep(2)

    # The consumers log the redelivered copy as a duplicate (in memory: during the publish;
    # Service Bus: shortly after, once the republished message arrives).
    wait_for(log2, "is a duplicate", count=2, timeout=60)
    time.sleep(2)

    note("")
    show_state(token, "after the lock expired")
    status, events = http("GET", f"/api/dev/messaging/quotes/{quote_id}/events", token=token)
    note(f"[{now()}] GET /api/dev/messaging/quotes/{quote_id}/events  -> {status}")
    note("  " + json.dumps(events, indent=2).replace("\n", "\n  "))
finally:
    p2.terminate()
    p2.wait(timeout=30)
    note(f"[{now()}] API stopped")

note("")
note("=== log lines for message " + msg_id + " ===")
for name, path in (("run1", log1), ("run2", log2)):
    for line in read(path).splitlines():
        if msg_id in line or "SIMULATED" in line or "Process terminated" in line:
            note(f"{name}| {line}")
