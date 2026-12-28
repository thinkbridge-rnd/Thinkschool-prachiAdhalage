# Day 18: Background jobs, new-quote email notifications

When a quote is added, its owner gets an email. The email is not sent inside
`POST /api/quotes`: the request writes an **outbox** row in the same database
transaction as the quote, and a **`BackgroundService`** drains the outbox and
sends the email through **Azure Communication Services (ACS) Email**, signed in
with Microsoft Entra (no key or password stored).

- Branch: `day-18`, created from `organization/main` (nothing committed or pushed)
- Folder: `Day-18/QuotesApi`, a copy of `Day-17/QuotesApi`
- Scope: steps 0 to 8 of the plan. Not done yet: Entra-token owners (email from
  the token claim) and deploying to the Container App.

---

## 1. How it works

```
POST /api/quotes (request thread)
  validate -> Quote.Create
  IOwnerEmailResolver: ownerId "7" -> Users.Email     (Entra "sub" -> null, skipped)
  repository.AddAsync(quote, notification)
     one SaveChanges = one transaction:
       INSERT Quotes ...            (quote gets its Id)
       INSERT QuoteNotifications    (QuoteId, Recipient, Status = Pending)
  signal.Notify()                   (in-memory Channel, never blocks)
  201 Created                       (unchanged response)

QuoteNotificationWorker : BackgroundService (background thread)
  loop:
    new DI scope -> QuoteNotificationProcessor.ProcessDueAsync
      SELECT due rows (Pending and NextAttemptAt <= now, or Processing with expired lock)
      for each: claim with a conditional UPDATE (Pending -> Processing, LockedUntil)
                build email (HTML-encoded) -> IEmailSender.SendAsync
                success: Sent, SentAt, ProviderMessageId
                failure: Pending again with backoff 30s, 60s, 120s ... ; Failed after 5 attempts
    wait for the Channel signal OR PollInterval (30 s), whichever is first
```

Why an outbox instead of sending in the request:

| Concern | Send in the request | Outbox + BackgroundService |
|---|---|---|
| Request time | waits for ACS | unchanged |
| ACS down | request fails or email lost | quote saved, `201`, email retried |
| App restarts before sending | email lost | row still `Pending`, sent on next start |
| Quote save fails | email may still go out | row rolled back with the quote |

Delivery is **at least once**: if the process dies after ACS accepted the email
but before `Sent` is saved, the row is sent again when its lock expires.

### 1.1 Full flowchart: login → add quote → outbox → worker → Azure → inbox

```mermaid
flowchart TD
    %% ---------- Startup ----------
    subgraph START["API startup (Program.cs, Development)"]
        S1["Apply SQLite migrations<br/>(creates QuoteNotifications table)"]
        S2["Seed test@example.com<br/>(TestPassword123!)"]
        S3{"User Secrets has<br/>DevUser:Email + Password?"}
        S4["Create dev user<br/>prachiadhalage@gmail.com<br/>password stored as BCrypt hash"]
        S5["Start QuoteNotificationWorker<br/>(BackgroundService)"]
        S1 --> S2 --> S3
        S3 -- yes, not in Users yet --> S4 --> S5
        S3 -- no --> S5
    end

    %% ---------- Login ----------
    subgraph LOGIN["1. Login: POST /api/auth/login"]
        L1["Angular sign-in form<br/>email + password"]
        L2["AuthService: find user by email<br/>BCrypt.Verify(password, hash)"]
        L3{"Valid?"}
        L4["401 Unauthorized"]
        L5["JwtTokenService issues access token<br/>NameIdentifier = Users.Id (e.g. 2)<br/>Email claim, scope quotes.write<br/>+ refresh token"]
        L1 --> L2 --> L3
        L3 -- no --> L4
        L3 -- yes --> L5
    end

    %% ---------- Add quote ----------
    subgraph POST["2. Add quote: POST /api/quotes (request thread)"]
        P1["Authorization: Bearer token<br/>DynamicBearer → InternalJwt<br/>policy can-edit-quotes"]
        P2{"Token valid +<br/>quotes.write?"}
        P3["401 / 403"]
        P4["ownerId = NameIdentifier claim"]
        P5["QuoteRequestValidator + Quote.Create"]
        P6{"Valid?"}
        P7["400 ValidationProblem<br/>(nothing saved, no email)"]
        P8{"Email:Enabled?"}
        P9["OwnerEmailResolver<br/>ownerId numeric? → SELECT Email FROM Users WHERE Id = ownerId"]
        P10{"Email found?"}
        P11["Log: no local email<br/>(Entra 'sub' owner) → no notification"]
        P12["QuoteNotification.ForNewQuote<br/>Recipient = owner email<br/>Status = Pending, NextAttemptAt = now"]
        P13["QuoteRepository.AddAsync(quote, notification)<br/><b>one SaveChanges = one transaction</b><br/>INSERT Quotes → Id<br/>INSERT QuoteNotifications (QuoteId)"]
        P14["QuoteNotificationSignal.Notify()<br/>Channel, capacity 1, never blocks"]
        P15["201 Created + quote JSON<br/>(about 0.1 s, response unchanged)"]
        P1 --> P2
        P2 -- no --> P3
        P2 -- yes --> P4 --> P5 --> P6
        P6 -- no --> P7
        P6 -- yes --> P8
        P8 -- no --> P13
        P8 -- yes --> P9 --> P10
        P10 -- no --> P11 --> P13
        P10 -- yes --> P12 --> P13
        P13 --> P14 --> P15
    end

    %% ---------- Database ----------
    DB[("Database<br/>Quotes + QuoteNotifications<br/>(SQLite local, Azure SQL in Azure)")]

    %% ---------- Worker ----------
    subgraph WORKER["3. QuoteNotificationWorker (background thread)"]
        W1["Wait: Channel signal<br/>OR PollInterval 30 s<br/>OR stoppingToken (shutdown)"]
        W2["New DI scope + DbContext<br/>QuoteNotificationProcessor.ProcessDueAsync"]
        W3["SELECT due rows:<br/>Pending and NextAttemptAt ≤ now<br/>OR Processing and LockedUntil ≤ now"]
        W4{"Shutdown<br/>requested?"}
        W5["Claim: UPDATE ... SET Status = Processing,<br/>LockedUntil = now + 5 min<br/>WHERE Id = x AND still due"]
        W6{"1 row updated?"}
        W7["Skip: another worker has it"]
        W8["Load row + Quote<br/>QuoteNotificationEmailFactory:<br/>subject, HTML (encoded), plain text"]
        W1 --> W2 --> W3 --> W4
        W4 -- yes --> WEXIT["Stop: claim nothing new<br/>remaining rows stay Pending"]
        W4 -- no --> W5 --> W6
        W6 -- no --> W7
        W6 -- yes --> W8
    end

    %% ---------- Azure ----------
    subgraph AZ["4. Send through Azure (AcsEmailSender, SendTimeout 20 s)"]
        A1["Get Entra token<br/>local: AzureCliCredential (az login)<br/>Azure: ManagedIdentityCredential<br/>(no key, no password)"]
        A2["EmailClient.SendAsync(WaitUntil.Started)<br/>acs-quotes-day18.india.communication.azure.com<br/>from DoNotReply@59b78781-...azurecomm.net"]
        A3{"Accepted?"}
        A1 --> A2 --> A3
    end

    R1["MarkSent: Status = Sent, SentAt,<br/>ProviderMessageId = ACS operation id<br/>log: sent to p***@gmail.com"]
    R2["RecordFailure: Attempts + 1, LastError<br/>Pending again, NextAttemptAt = now + 30 s × 2^(n-1)"]
    R3{"Attempts ≥ 5?"}
    R4["Status = Failed<br/>(stops retrying, logged as error)"]
    INBOX["5. Owner's Gmail inbox<br/>'New quote added (quote id)'<br/>(may land in Spam at first)"]

    START --> LOGIN
    L5 -- "Angular stores token" --> P1
    P13 <--> DB
    P14 -. "wake up" .-> W1
    W3 <--> DB
    W5 <--> DB
    W8 --> A1
    A3 -- yes --> R1 --> INBOX
    A3 -- "no / timeout" --> R2 --> R3
    R3 -- yes --> R4
    R3 -- no --> W1
    R1 --> DB
    R2 --> DB
    R1 --> W1
```

### 1.2 Sequence view (what happens in time)

```mermaid
sequenceDiagram
    autonumber
    actor U as User (Angular)
    participant API as QuotesApi (request thread)
    participant DB as Database
    participant CH as Signal (Channel)
    participant WK as QuoteNotificationWorker
    participant ENT as Microsoft Entra
    participant ACS as Azure Communication Services
    participant MB as Gmail inbox

    U->>API: POST /api/auth/login {email, password}
    API->>DB: SELECT user by email
    API->>API: BCrypt.Verify
    API-->>U: 200 {access_token (NameIdentifier = Users.Id), refresh_token}

    U->>API: POST /api/quotes {author, text} + Bearer token
    API->>API: validate token, policy, request, Quote.Create
    API->>DB: SELECT Email FROM Users WHERE Id = ownerId
    API->>DB: one transaction: INSERT Quote + INSERT QuoteNotification (Pending)
    API->>CH: Notify()
    API-->>U: 201 Created (about 0.1 s)

    CH-->>WK: wake up (or 30 s poll)
    WK->>DB: SELECT due rows
    WK->>DB: UPDATE ... SET Status = Processing (claim)
    WK->>DB: load notification + quote
    WK->>ENT: get token (az login / Managed Identity)
    ENT-->>WK: access token for communication.azure.com
    WK->>ACS: send email (WaitUntil.Started)
    ACS-->>WK: accepted, operation id
    WK->>DB: Status = Sent, SentAt, ProviderMessageId
    ACS->>MB: deliver "New quote added (quote id)"

    Note over WK,ACS: If ACS fails or times out: Pending again with backoff<br/>(30 s, 60 s, 120 s, ...), Failed after 5 attempts.
    Note over API,WK: On shutdown: the email being sent finishes, nothing new is claimed,<br/>unsent rows stay in the database and go out after restart.
```

### 1.3 Who owns which email

```mermaid
flowchart LR
    T["Token's NameIdentifier (ownerId)"] --> Q{"Is it a number?"}
    Q -- "yes: local login (/api/auth/login)" --> U["Users table → Email<br/>test@example.com / prachiadhalage@gmail.com"]
    Q -- "no: Entra token ('sub')" --> N["No local user<br/>quote saved, no email (for now)<br/>later: token's email claim"]
    U --> O["Outbox row → worker → ACS → inbox"]
```

---

## 2. Azure setup (done from the terminal)

All in tenant `a5cfd5f8-e99d-41c7-915e-fb012deb6b8f` (prachiadhalage account),
subscription `Azure subscription 1` (`428c8d92-2f47-4080-9739-5b97144b008e`),
resource group `thinkschool-rg`.

```bash
# 0. Log in to the subscription tenant (the CLI was on the college tenant)
az login --tenant a5cfd5f8-e99d-41c7-915e-fb012deb6b8f
az account show --query "{tenant:tenantId,sub:name,user:user.name}" -o json

# 1. CLI extension + resource provider
az extension add --name communication
az provider register --namespace Microsoft.Communication --wait
az provider show -n Microsoft.Communication --query registrationState -o tsv   # Registered

# 2. Email Communication Services resource (data stays in India)
az communication email create \
  --name ecs-quotes-day18 --resource-group thinkschool-rg \
  --location global --data-location India

# 3. Azure managed domain (free, no DNS to verify) -> sender DoNotReply@<guid>.azurecomm.net
az communication email domain create \
  --domain-name AzureManagedDomain --email-service-name ecs-quotes-day18 \
  --resource-group thinkschool-rg --location global --domain-management AzureManaged

# 4. Communication Services resource, linked to that domain
#    (Git Bash: MSYS_NO_PATHCONV=1 stops it rewriting "/subscriptions/..." into a Windows path)
export MSYS_NO_PATHCONV=1
DOMAIN_ID="/subscriptions/428c8d92-2f47-4080-9739-5b97144b008e/resourceGroups/thinkschool-rg/providers/Microsoft.Communication/emailServices/ecs-quotes-day18/domains/AzureManagedDomain"
az communication create \
  --name acs-quotes-day18 --resource-group thinkschool-rg \
  --location global --data-location India --linked-domains "$DOMAIN_ID"

# 5. Checks: who may send, and the sender user name
az role assignment list --assignee "$(az ad signed-in-user show --query id -o tsv)" --all \
  --query "[].{role:roleDefinitionName,scope:scope}" -o table
az communication email domain sender-username list \
  --domain-name AzureManagedDomain --email-service-name ecs-quotes-day18 -g thinkschool-rg -o table
```

Result:

| Item | Value |
|---|---|
| Email Communication Services | `ecs-quotes-day18` (global, data in India) |
| Domain | `AzureManagedDomain` = `59b78781-896f-48db-98ad-b5b6ee3d1ba7.azurecomm.net` |
| Communication Services | `acs-quotes-day18`, endpoint `https://acs-quotes-day18.india.communication.azure.com` |
| Sender | `DoNotReply@59b78781-896f-48db-98ad-b5b6ee3d1ba7.azurecomm.net` |
| Access for local dev | your account is **Owner** of the subscription, which includes sending; no new role was added |

Notes:
- An Azure managed domain has low sending limits and the first emails may land
  in **Spam**. Fine for testing; a custom domain is the production route.
- **For deployment later** (not done): give the Container App's Managed Identity
  a role on `acs-quotes-day18` (e.g. `Contributor`) and set the `Email__*`
  environment variables.

---

## 3. Local configuration (User Secrets, not in git)

```bash
cd Day-18/QuotesApi/QuotesApi
dotnet user-secrets set "Email:Provider"      "Acs"
dotnet user-secrets set "Email:Endpoint"      "https://acs-quotes-day18.india.communication.azure.com"
dotnet user-secrets set "Email:SenderAddress" "DoNotReply@59b78781-896f-48db-98ad-b5b6ee3d1ba7.azurecomm.net"
dotnet user-secrets set "Email:TenantId"      "a5cfd5f8-e99d-41c7-915e-fb012deb6b8f"
dotnet user-secrets set "Email:Credential"    "AzureCli"
dotnet user-secrets set "DevUser:Email"       "<your gmail>"
dotnet user-secrets set "DevUser:Password"    "<your password>"
```

- `appsettings.json` keeps `Email:Provider = Log` (sends nothing, only logs), so
  anyone without Azure access can still run the app.
- `Email:Credential = AzureCli` signs in with your `az login`, and `Email:TenantId`
  picks the right tenant. The first run used `DefaultAzureCredential`, which
  tries several sources in turn; the send timed out after 20 s (see section 8).
  In Azure, use `Email:Credential = ManagedIdentity`.
- Day 18 shares its User Secrets id with Day 17 (the project was copied). Day 17
  ignores the new keys.
- The dev user is created on startup in Development only, with a BCrypt hash.
  The password is never written to a committed file.

---

## 4. Code changes

All paths are under `Day-18/QuotesApi/`.

### New files

| File | What it does |
|---|---|
| `QuotesApi/Notifications/QuoteNotification.cs` | Outbox entity and status enum (`Pending`, `Processing`, `Sent`, `Failed`). `ForNewQuote`, `MarkSent`, `RecordFailure` (exponential backoff, gives up after `MaxAttempts`) |
| `QuotesApi/Notifications/QuoteNotificationWorker.cs` | **The `BackgroundService`**: loop, wait on signal or poll, graceful shutdown |
| `QuotesApi/Notifications/QuoteNotificationProcessor.cs` | One pass: select due rows, claim with a conditional `UPDATE`, send, save result, span and logs |
| `QuotesApi/Notifications/QuoteNotificationSignal.cs` | `Channel<bool>` (capacity 1, DropWrite) that wakes the worker |
| `QuotesApi/Notifications/IEmailSender.cs` | `IEmailSender`, `EmailMessage`, `EmailSendResult` |
| `QuotesApi/Notifications/AcsEmailSender.cs` | ACS `EmailClient.SendAsync(WaitUntil.Started, ...)` |
| `QuotesApi/Notifications/LoggingEmailSender.cs` | `Provider = Log`: logs the masked recipient and subject only |
| `QuotesApi/Notifications/OwnerEmailResolver.cs` | `ownerId` → `Users.Email` (numeric ids only) |
| `QuotesApi/Notifications/QuoteNotificationEmailFactory.cs` | Subject, HTML and plain-text body; author and text **HTML-encoded** |
| `QuotesApi/Notifications/EmailAddressMask.cs` | `prachi@gmail.com` → `p***@gmail.com` for logs |
| `QuotesApi/Notifications/NotificationServiceCollectionExtensions.cs` | DI registration, options validation, `EmailClient` with the credential chosen by `Email:Credential` (`AzureCliCredential`, `ManagedIdentityCredential` or `DefaultAzureCredential`), worker only when `Email:Enabled`, `HostOptions.ShutdownTimeout` |
| `QuotesApi/Configuration/EmailOptions.cs` | `Email` section (validated on start), `EmailProvider` (`Log`/`Acs`), `EmailCredential` (`Default`/`AzureCli`/`ManagedIdentity`) |
| `QuotesApi/Migrations/20261228070101_AddQuoteNotifications*.cs` | SQLite migration |
| `QuotesApi.Tests/SqlServerMigrations/20261228070205_AddQuoteNotifications*.cs` | SQL Server migration |
| `QuotesApi.Tests/QuoteNotificationTests.cs` | Integration tests (real login, SQL Server) |
| `QuotesApi.Tests/RecordingEmailSender.cs` | Test senders: recording and always failing |
| `Quotes.Tests.Unit/Notifications/QuoteNotificationTests.cs` | Entity, backoff, mask, HTML encoding, signal |
| `Quotes.Tests.Unit/Notifications/QuoteNotificationWorkerTests.cs` | Processor and worker on in-memory SQLite, including **graceful shutdown** |

### Changed files

| File | Change |
|---|---|
| `QuotesApi/QuotesApi.csproj` | `Azure.Communication.Email` 1.1.0, `Azure.Identity` 1.21.0 |
| `QuotesApi/QuotesDbContext.cs` | `DbSet<QuoteNotification>`, table config (FK to `Quotes`, status as text, UTC dates, index `Status, NextAttemptAt`, query filter matching the quote soft delete) |
| `QuotesApi/IQuoteRepository.cs`, `QuoteRepository.cs` | `AddAsync(quote, notification, ct)`: both rows in one `SaveChanges` |
| `QuotesApi/QuoteExtensions.cs` | `POST /api/quotes`: resolve owner email, build outbox row, signal the worker. Response unchanged |
| `QuotesApi/Program.cs` | `AddQuoteNotifications(...)`; Development-only dev user from `DevUser:*` secrets |
| `QuotesApi/Diagnostics/QuotesTelemetry.cs` | Span `quote_notification.send`, tags `quotes.notification.id/attempt/outcome` |
| `QuotesApi/appsettings.json` | `Email` section (`Provider: Log` by default) |
| `QuotesApi/Migrations/QuotesDbContextModelSnapshot.cs` | Updated automatically by the SQLite migration |
| `QuotesApi.Tests/SqlServerMigrations/QuotesDbContextModelSnapshot.cs` | Updated automatically by the SQL Server migration |
| `QuotesApi.Tests/TestWebApplicationFactory.cs` | Tests never send real email: `Email:Provider=Log`, `DevUser` blank, `IEmailSender` replaced by `RecordingEmailSender` (or one passed in) |
| `QuotesApi.Tests/CorrelationLoggingTests.cs`, `CorsTests.cs`, `TracingIntegrationTests.cs` | Their throwing repository stubs implement the new `AddAsync` overload |
| `QuotesApi.Tests/QuoteExtensionsTests.cs` | `TestHostStartup_AppliesEfCoreMigrations` now expects 4 SQL Server migrations (adds `_AddQuoteNotifications`) |

### Database table `QuoteNotifications`

| Column | Type (SQL Server) | Notes |
|---|---|---|
| `Id` | int identity | PK |
| `QuoteId` | int | FK → `Quotes.Id`, cascade |
| `Recipient` | nvarchar(320) | owner's email |
| `Status` | nvarchar(20) | `Pending` / `Processing` / `Sent` / `Failed` |
| `Attempts` | int | |
| `CreatedAt`, `NextAttemptAt` | datetime2 | UTC |
| `LockedUntil`, `SentAt` | datetime2 null | UTC |
| `ProviderMessageId` | nvarchar(200) null | ACS operation id |
| `LastError` | nvarchar(1000) null | |

Indexes: `IX_QuoteNotifications_Status_NextAttemptAt`, `IX_QuoteNotifications_QuoteId`.

Commands used:

```bash
cd Day-18/QuotesApi/QuotesApi
dotnet add package Azure.Communication.Email
dotnet add package Azure.Identity
dotnet ef migrations add AddQuoteNotifications            # SQLite (applied on startup)

cd ..
dotnet ef migrations add AddQuoteNotifications \
  --project QuotesApi.Tests --startup-project QuotesApi.Tests \
  --output-dir SqlServerMigrations                          # SQL Server (applied with dotnet ef)
```

---

## 5. The BackgroundService and how it shuts down cleanly

`QuotesApi/Notifications/QuoteNotificationWorker.cs`:

```csharp
protected override async Task ExecuteAsync(CancellationToken stoppingToken)
{
    try
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            var handled = await RunPassAsync(stoppingToken);   // new scope + DbContext per pass

            if (handled >= _options.BatchSize)
                continue;                                       // more may be waiting

            await WaitForWorkAsync(stoppingToken);              // signal OR PollInterval
        }
    }
    catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
    {
        // Normal shutdown while waiting or querying.
    }
    _logger.LogInformation("Quote notification worker stopped");
}

private async Task WaitForWorkAsync(CancellationToken stoppingToken)
{
    using var pollTimeout = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
    pollTimeout.CancelAfter(_options.PollInterval);
    try { await _signal.WaitAsync(pollTimeout.Token); }
    catch (OperationCanceledException) when (!stoppingToken.IsCancellationRequested) { /* poll */ }
}
```

In the processor:

```csharp
foreach (var id in dueIds)
{
    if (stoppingToken.IsCancellationRequested) break;       // claim nothing new
    if (!await TryClaimAsync(id, stoppingToken)) continue;
    await SendClaimedAsync(id);                              // NOT cancelled by stoppingToken
}
// inside SendClaimedAsync:
using var sendTimeout = new CancellationTokenSource(_options.SendTimeout);   // 20 s
var result = await _sender.SendAsync(email, sendTimeout.Token);
notification.MarkSent(...);
await _db.SaveChangesAsync(CancellationToken.None);       // result always saved
```

What happens on Ctrl+C, `SIGTERM` from Container Apps, or a new revision:

1. The host calls `StopAsync`, which cancels `stoppingToken`.
2. If the worker is waiting, the wait ends at once and the loop exits.
3. If it is sending, the email in progress **finishes** (bounded by `SendTimeout`)
   and its result is saved. Cancelling half way would leave us not knowing if
   the email went out.
4. No new row is claimed once the token is cancelled.
5. The host waits up to `HostOptions.ShutdownTimeout`, raised to
   `SendTimeout + 10 s` (30 s) so step 3 fits.
6. Rows not reached stay `Pending` (or `Processing` with an expiring lock) and
   are sent on the next start. Nothing is lost.

Other safety points:
- One failing pass (database down) is logged and retried after the poll
  interval; it never stops the worker or the host.
- A new DI scope per pass: `DbContext` is scoped and not thread-safe, the worker
  is a singleton.
- The conditional `UPDATE` claim means two API instances never send the same row
  at once.

Proven by `Worker_GracefulShutdown_FinishesInFlightEmail_AndLeavesTheRestPending`:
two rows, a sender that takes 500 ms, `StopAsync` called during the first send
→ first row `Sent`, second row still `Pending` with 0 attempts, `ExecuteAsync`
completed without error.

---

## 6. BackgroundService vs IHostedService vs Hangfire

| | `IHostedService` | `BackgroundService` | Hangfire |
|---|---|---|---|
| What | Interface: `StartAsync` / `StopAsync` | Base class implementing `IHostedService` with one long `ExecuteAsync(stoppingToken)` | Library: persistent job storage, workers, dashboard |
| Good for | Short start/stop work (warm a cache, open a connection) | Long-running loops: queue consumers, pollers (this outbox worker) | Fire-and-forget, delayed and **recurring (cron)** jobs that must survive restarts |
| Persistence | none | none (we added the outbox table ourselves) | built in (SQL Server, Redis ...) |
| Retries | write your own | write your own (backoff in `RecordFailure`) | automatic, configurable |
| Scheduling | no | `Task.Delay` / `PeriodicTimer` only | cron expressions, delays |
| Multiple instances | each runs its own | each runs its own (we use claim + lock) | distributed locks, one run per job |
| Visibility | logs | logs, traces | dashboard with history and manual retry |
| Cost | nothing | nothing | extra package, storage tables, dashboard to secure |

**One line: use Hangfire when you need persisted, scheduled or recurring jobs
with automatic retries, a dashboard and safe execution across several instances;
use a hosted service for simple in-process background work like draining a queue.**

---

## 7. Tests

```bash
cd Day-18/QuotesApi
dotnet test Quotes.Tests.Unit     # no Docker needed
dotnet test QuotesApi.Tests       # needs Docker (Testcontainers SQL Server)
```

New tests:

| Test | Proves |
|---|---|
| `CreateQuote_QueuesOutboxRow_AndWorkerEmailsTheOwner` | real login → `201` → one row → worker sends to `test@example.com` → `Sent` |
| `CreateQuote_EncodesUserTextInTheHtmlBody` | `<script>` in a quote is encoded in the email |
| `CreateQuote_WhenEmailProviderIsDown_StillReturns201_AndKeepsTheRowForRetry` | ACS down never fails the request; row back to `Pending` with backoff |
| `CreateQuote_WithInvalidBody_QueuesNothing` / `_WithoutToken_` | `400` and `401` add no row |
| `CreateQuote_ForOwnerWithoutLocalUser_...` | Entra-style owner: quote saved, no row (for now) |
| `RecordFailure_BacksOffExponentially_ThenFails` | 30 s, 60 s, then `Failed` |
| `Processor_RetriesWithBackoff_ThenGivesUp` | not retried before its time; 3 attempts then `Failed` |
| `Processor_TakesOverRowWhoseLockExpired` | crash recovery |
| `Processor_WhenStoppingBeforeAPass_ClaimsNothing` | cancelled token → nothing claimed |
| `Worker_SendsAsSoonAsItIsSignalled` | signal wakes it long before the 10-minute poll |
| `Worker_GracefulShutdown_FinishesInFlightEmail_AndLeavesTheRestPending` | clean shutdown |
| `Worker_SurvivesAFailingPass` | database error does not stop the worker |
| `Signal_CollapsesManyNotifiesIntoOneWakeUp` | channel never grows, request never blocks |
| `EmailAddressMask_*`, `EmailFactory_*`, `MarkSent_*` | helpers |

Tests never send real email: `TestWebApplicationFactory` forces `Email:Provider = Log`,
clears `DevUser`, and replaces `IEmailSender`.

Results: see section 8 (all passing).

---

## 8. Verification results

### Automated tests (final code)

| Suite | Result |
|---|---|
| `Quotes.Tests.Unit` | **170 / 170 passed** (4 s) |
| `QuotesApi.Tests` (SQL Server in Docker) | **159 / 159 passed** (11 min 38 s) |

The first full integration run had 1 failure: `TestHostStartup_AppliesEfCoreMigrations`
expected exactly 3 SQL Server migrations and there are now 4. The test was
updated; everything above is from the final run after all code changes.

### Live run with a real email (2026-12-28, local API, scratch SQLite database)

```bash
# API on a database file outside the repo
ASPNETCORE_ENVIRONMENT=Development dotnet run --no-launch-profile --urls http://localhost:5218 --   --ConnectionStrings:QuotesDb="Data Source=<scratchpad>/quotes-day18-e2e.db"

# Log in as the dev user, add a quote
TOKEN=$(curl -s -X POST http://localhost:5218/api/auth/login -H "Content-Type: application/json"   -d '{"email":"<your gmail>","password":"<your password>"}' | sed -E 's/.*"access_token":"([^"]+)".*//')
curl -s -X POST http://localhost:5218/api/quotes -H "Authorization: Bearer $TOKEN"   -H "Content-Type: application/json" -d '{"author":"Day 18 test","text":"..."}'
```

| Time | What happened | Evidence (API log) |
|---|---|---|
| 12:48:43 | Startup: dev user created, worker started | `Dev user p***@gmail.com created`, `Quote notification worker started (provider Acs, poll every 00:00:30)` |
| 12:48:52 | Quote 1 added: `201` in **0.11 s** | `Created quote with ID 1; notification queued: True` |
| 12:49:12 | Send **failed**: timed out after 20 s (`DefaultAzureCredential` tried several sign-in sources first). Quote still saved, row back to `Pending` | `failed on attempt 1; retrying at ...` |
| 12:49 | **Fix**: `Email:Credential = AzureCli` (direct `az login`, token in about 2.7 s); timeout errors now say "Timed out after ..." | |
| 12:50:06 | API restarted on the same database | worker started |
| 12:50:10 | The row left from before the restart was **sent** (nothing lost) | `Quote notification 1 for quote 1 sent to p***@gmail.com on attempt 2 in 3549 ms (provider id 8c6bcb1f-...)` |
| 12:50:17 | Quote 2 added: `201` in **0.10 s** (author with `<b>` to check encoding) | `Created quote with ID 2; notification queued: True` |
| 12:50:18 | Sent about 1 s later, woken by the signal (not the 30 s poll), token cached | `Quote notification 2 for quote 2 sent to p***@gmail.com on attempt 1 in 397 ms (provider id c98d3424-...)` |

Delivery status checked with Azure:

```bash
export MSYS_NO_PATHCONV=1
az rest --method get   --url "https://acs-quotes-day18.india.communication.azure.com/emails/operations/<operation id>?api-version=2023-03-31"   --resource https://communication.azure.com --query "{id:id,status:status,error:error}"
```

| Operation id | Status |
|---|---|
| `8c6bcb1f-773b-4681-83e9-acfaa862c627` | `Succeeded` |
| `c98d3424-1eb2-4d89-a326-72451e4da19c` | `Succeeded` |

Both emails arrived in the Gmail inbox at about 12:50.

This run also showed, in practice, three outbox guarantees: a failed send did
not fail the request, the row survived an app restart, and the signal made the
email go out within a second.

---

## 9. Not done yet

- **Entra-token owners**: `ownerId` is the Entra `sub`, not a `Users.Id`, so no
  email is queued. Next: read the `email` claim (optional claim on the
  `quotes-api-day17` app registration), fall back to `preferred_username`, skip
  `onmicrosoft.com` / `#EXT#` addresses.
- **Deploy**: Managed Identity role on `acs-quotes-day18`; env vars
  `Email__Provider=Acs`, `Email__Endpoint`, `Email__SenderAddress`; apply the SQL
  Server migration to Azure SQL with `dotnet ef database update`.
- Nothing committed or pushed.
