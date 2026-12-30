"""Render captured demo output (logs + transcript) as terminal-style PNGs for Day-20/screenshots."""
import os, re, textwrap
from PIL import Image, ImageDraw, ImageFont

SCR = r"C:\Users\Prachi\AppData\Local\Temp\claude\s\644504581045\scratchpad"
OUT = r"C:\Users\Prachi\thinkschool\Day-20\screenshots"
os.makedirs(OUT, exist_ok=True)
FONT = ImageFont.truetype(r"C:\Windows\Fonts\consola.ttf", 15)
BOLD = ImageFont.truetype(r"C:\Windows\Fonts\consolab.ttf", 15)
WIDTH_CHARS = 150

def clean(line):
    line = re.sub(r' \{"(EventId|RequestId|Application|MessageId|Consumer|MessageCorrelationId)".*$', "", line)
    line = re.sub(r" span=[0-9a-f]+$", "", line)
    return line.rstrip()

def color(line):
    if "FTL]" in line or "SIMULATED" in line or "Process terminated" in line or line.startswith("Simulated"):
        return (255, 95, 95)
    if "is a duplicate" in line: return (255, 210, 90)
    if "published on attempt" in line or "status=Published" in line or '"Published"' in line: return (120, 230, 120)
    if "status=Processing" in line: return (255, 170, 60)
    if line.startswith("PS>") or line.startswith("==="): return (110, 180, 255)
    if line.startswith("#"): return (140, 140, 140)
    return (220, 220, 220)

def render(name, title, lines):
    wrapped = []
    for l in lines:
        l = clean(l)
        parts = textwrap.wrap(l, WIDTH_CHARS, subsequent_indent="      ", drop_whitespace=False) or [""]
        wrapped += [(p, color(l)) for p in parts]
    lh, pad, bar = 19, 14, 30
    w = int(FONT.getlength("x" * WIDTH_CHARS)) + 2 * pad
    footer = "Rendered from the captured console output of the live run (Day 20, 2026-12-30). Email masked, token not shown."
    h = bar + pad + lh * len(wrapped) + pad + 26
    img = Image.new("RGB", (w, h), (12, 12, 12))
    d = ImageDraw.Draw(img)
    d.rectangle([0, 0, w, bar], fill=(40, 40, 46))
    for i, c in enumerate([(255, 95, 86), (255, 189, 46), (39, 201, 63)]):
        d.ellipse([10 + i * 20, 9, 22 + i * 20, 21], fill=c)
    d.text((80, 7), title, font=BOLD, fill=(230, 230, 230))
    y = bar + pad
    for text, c in wrapped:
        d.text((pad, y), text, font=FONT, fill=c); y += lh
    d.line([0, h - 26, w, h - 26], fill=(50, 50, 50))
    d.text((pad, h - 21), footer, font=FONT, fill=(120, 120, 120))
    img.save(os.path.join(OUT, name))
    print("wrote", name, len(wrapped), "lines")

def log(mode, run):
    return open(os.path.join(SCR, f"demo-{mode}", f"{run}.log"), encoding="utf-8", errors="replace").read().splitlines()

def pick(lines, keys, exclude=(" DBG]",)):
    return [l for l in lines if any(k in l for k in keys) and not any(e in l for e in exclude)]

def transcript(mode):
    return open(os.path.join(SCR, f"demo-{mode}", "transcript.txt"), encoding="utf-8").read().splitlines()

def section(lines, start, stop=None):
    out, on = [], False
    for l in lines:
        if start in l: on = True
        elif stop and stop in l and on: break
        if on: out.append(l)
    return out

ENV1 = [
    "PS> $env:ASPNETCORE_ENVIRONMENT='Development'; $env:ConnectionStrings__QuotesDb='Data Source=%TEMP%\\quotes-day20-demo-{m}.db'",
    "PS> {transport}",
    "PS> $env:Outbox__SimulateCrashAfterPublish='true'; $env:Outbox__LockDuration='00:01:00'; $env:Outbox__PublishTimeout='00:00:10'",
    "PS> dotnet bin\\Debug\\net10.0\\QuotesApi.dll --urls http://localhost:{port}",
]
ENV2 = [
    "PS> Remove-Item Env:Outbox__SimulateCrashAfterPublish, Env:Outbox__LockDuration, Env:Outbox__PublishTimeout",
    "PS> $env:Outbox__PollInterval='00:00:05'",
    "PS> dotnet bin\\Debug\\net10.0\\QuotesApi.dll --urls http://localhost:{port}",
]

for mode, port, transport, title in [
    ("inmemory", 5231, "$env:Messaging__Transport='InMemory'      # email: Azure Communication Services (User Secrets)", "In-memory transport"),
    ("servicebus", 5232, "$env:Messaging__Transport='ServiceBus'; $env:Messaging__FullyQualifiedNamespace='sb-quotes-day19.servicebus.windows.net'; $env:Messaging__Credential='AzureCli'", "Azure Service Bus"),
]:
    n = 1 if mode == "inmemory" else 5
    r1, r2, t = log(mode, "run1"), log(mode, "run2"), transcript(mode)
    keys1 = ["listening on quote-events", "Outbox publisher started", "Now listening", "Created quote", "completed", "sent to", "SIMULATED", "Process terminated"]
    crash = [l.format(m=mode, port=port, transport=transport) for l in ENV1] + [""] + pick(r1, keys1)
    crash += [l for l in r1 if l.startswith("Simulated outbox relay crash")]
    crash += ["", "# window B (requests):"] + section(t, "API started", "API process exited") + [l for l in t if "API process exited" in l]
    render(f"0{n}-{mode}-1-crash-after-publish.png", f"Window A - {title} - RUN 1: crash switch ON", crash)

    after = section(t, "=== RUN 2", "after the lock expired")
    render(f"0{n+1}-{mode}-2-restart-row-still-processing.png", f"{title} - RUN 2: restarted, row waits for the lock (not lost)",
           [l.format(port=port) for l in ENV2] + [""] + after)

    keys2 = ["listening on quote-events", "Outbox publisher started", "Now listening", "completed", "sent to", "is a duplicate", "published on attempt"]
    rec = pick(r2, keys2)
    render(f"0{n+2}-{mode}-3-recovery-duplicate-skipped.png", f"Window A - {title} - RUN 2: republished with the same MessageId, consumers skip it", rec)

    final = section(t, "(after the lock expired)", "API stopped")
    render(f"0{n+3}-{mode}-4-final-state-and-relationship.png", f"Window B - {title} - final state + quote/events (EF relationship)", final)

az = [
    "PS> az servicebus topic subscription show ... --query \"{sub:name,active:...,dlq:...}\"     # before the demo",
    "email-notifications    0    2",
    "audit-log              0    2",
    "PS> az servicebus topic show ... --name quote-events --query duplicateDetectionHistoryTimeWindow",
    "PT10M",
    "# reduce for the test (so the republished copy reaches the consumers)",
    "PS> az servicebus topic update -g thinkschool-rg --namespace-name sb-quotes-day19 --name quote-events --duplicate-detection-history-time-window PT20S",
    "PT20S",
    "# ... Service Bus demo run ...",
    "# RESTORE",
    "PS> az servicebus topic update -g thinkschool-rg --namespace-name sb-quotes-day19 --name quote-events --duplicate-detection-history-time-window PT10M",
    "PT10M",
    "PS> az servicebus topic show -g thinkschool-rg --namespace-name sb-quotes-day19 --name quote-events --query duplicateDetectionHistoryTimeWindow -o tsv",
    "PT10M",
    "PS> az servicebus topic subscription show ...     # after the demo: nothing left behind",
    "email-notifications    0    2",
    "audit-log              0    2",
]
render("09-servicebus-duplicate-window-reduced-and-restored.png", "Azure CLI - duplicate detection window: reduced for the test, restored to 10 minutes", az)
