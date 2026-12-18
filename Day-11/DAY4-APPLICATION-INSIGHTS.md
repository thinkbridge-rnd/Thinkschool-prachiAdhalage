# Application Insights

The existing OpenTelemetry tracer exports ASP.NET Core, EF Core, HTTP client,
and `QuotesApi` custom activities to Azure Monitor when
`APPLICATIONINSIGHTS_CONNECTION_STRING` is set. The optional OTLP exporter
still sends traces to Jaeger when `OpenTelemetry:Otlp:Endpoint` or
`OTEL_EXPORTER_OTLP_ENDPOINT` is configured.

The same OpenTelemetry setup collects ASP.NET Core request, HTTP client, and
.NET runtime metrics. When the connection string is set, it exports metrics and
Serilog events to Azure Monitor as well. Serilog's console sink remains enabled.
Without the connection string, the API still starts and no Azure exporter is
configured. The existing parent-based tracing sampler is preserved. The Azure
exporter's trace-based log filter is disabled because version 1.10.0 drops
sampled logs with .NET 10's additional `RandomTraceId` flag; logs from
unsampled traces can therefore be exported without a corresponding trace.

Telemetry is batched, so allow time for ingestion. Exported data can incur
Azure Monitor charges. Review sampling, retention, access controls, and
Application Insights data collection limits for your environment. Never log
connection strings, tokens, passwords, or other sensitive values. In
Development, the existing configuration can include sanitized SQL text in
traces and EF command logs; do not use Development in production.

## Local development

Run PowerShell from this directory. To opt in to a development Application
Insights resource, provide its connection string through the process environment
without adding it to a file or command history:

```powershell
$secret = Read-Host 'Application Insights connection string' -AsSecureString
$env:APPLICATIONINSIGHTS_CONNECTION_STRING = [System.Net.NetworkCredential]::new('', $secret).Password
dotnet run --project '.\QuotesApi\QuotesApi.csproj'
```

After stopping the application, remove the value from the shell:

```powershell
Remove-Item Env:\APPLICATIONINSIGHTS_CONNECTION_STRING
Remove-Variable secret
```

To run without Azure export, leave the environment variable unset. For local
Jaeger, run `docker compose -f .\docker-compose.observability.yml up -d` and use
the existing launch profile; its OTLP endpoint is `http://localhost:4317`.
Jaeger's UI is at `http://localhost:16686`. Both exporters may be enabled
together; they send each trace to different destinations.

## Azure setup

No Azure deployment is performed by this project automatically. The existing
repository-level deployment targets a different copy, so ensure the container
image deployed to Container Apps is built from this copy.

1. Create or select a workspace-based Application Insights resource and a Key
   Vault. Store the resource's connection string as a Key Vault secret using
   the Azure Portal; do not paste it into source files, command history, or logs.
2. Enable a system-assigned identity on the Container App, or attach a
   user-assigned managed identity. This is separate from application JWT/Entra
   authentication; no new Entra application or client secret is needed.
3. Give that identity permission to read the secret. With Key Vault's Azure
   RBAC permission model, assign **Key Vault Secrets User** at the narrowest
   appropriate scope. With the vault access-policy model, grant secret **Get**.
   Ensure Container Apps can reach Key Vault and the identity endpoint under
   the vault's networking rules.
4. In Container App **Secrets**, add a Key Vault reference to the secret URI
   and select the managed identity. In the container revision's environment
   variables, add `APPLICATIONINSIGHTS_CONNECTION_STRING` as a reference to
   that Container Apps secret. Do not enter the secret value as a plain variable.
5. Deploy or restart the appropriate revision and generate a request. Confirm
   that request, dependency, log, and metric telemetry arrives in the intended
   Application Insights resource. Ensure outbound connectivity to the Azure
   Monitor ingestion endpoint.

A versionless Key Vault secret URI tracks the latest secret version. Container
Apps checks for updates within approximately 30 minutes and restarts active
revisions referencing that secret through environment variables. A
versioned URI pins a specific version. Secret updates made directly in
Container Apps may require a new revision or restart. Restrict permission to
read Container Apps secrets and do not print the resolved environment value.
See [Container Apps secret references](https://learn.microsoft.com/azure/container-apps/manage-secrets).

## Verify in Application Insights Logs

Run these queries in the Application Insights **Logs** blade. Data may take a
few minutes to appear. Table and column names below are for the
Application Insights resource context.

```kusto
requests
| where timestamp > ago(1h)
| summarize requests = count(), failures = countif(success == false),
            p95_ms = percentile(duration, 95) by name
| order by failures desc
```

```kusto
let operation = toscalar(requests
    | where timestamp > ago(1h)
    | top 1 by timestamp desc
    | project operation_Id);
union requests, dependencies, traces, exceptions
| where timestamp > ago(1h) and operation_Id == operation
| order by timestamp asc
```

```kusto
customMetrics
| where timestamp > ago(1h)
| summarize samples = count() by name
| order by samples desc
```

Use the Application Insights **Metrics** blade as well: metric availability and
names depend on Azure Monitor's mapping and ingestion. For example, inspect
HTTP request duration and .NET runtime metrics after producing traffic.

## Example alert

Configure an email alert when the average response time of `POST /api/quotes`
exceeds 500 milliseconds over a five-minute window. In the Application Insights
resource, select **Alerts > Create > Alert rule** and use this query:

```kusto
requests
| where timestamp > ago(5m)
| where name has "POST /api/quotes"
| summarize request_count = count(),
            average_response_ms = avg(duration / 1ms)
| where request_count > 0
```

Dividing `duration` by `1ms` converts the timespan to milliseconds. The final
filter prevents the alert from evaluating an empty request set.

Configure the alert as follows:

1. **Scope:** The Application Insights resource.
2. **Condition:** Custom log search.
3. **Measurement type:** Numeric measurement.
4. **Measure column:** `average_response_ms`.
5. **Aggregation:** Average.
6. **Operator:** Greater than.
7. **Threshold:** 500.
8. **Evaluation frequency:** Every 5 minutes.
9. **Lookback period:** 5 minutes.
10. **Action Group:** Email notification to the intended recipient.

Monitor exporter diagnostics and missing data separately: no telemetry is not
proof that the API is healthy. Avoid putting credentials or request bodies in
alert queries or notification payloads.

## Build and tests

There is no solution file in this copy. From this directory:

```powershell
dotnet restore .\QuotesApi\QuotesApi.csproj
dotnet restore .\Quotes.Tests.Unit\Quotes.Tests.Unit.csproj
dotnet restore .\QuotesApi.Tests.Domain\QuotesApi.Tests.Domain.csproj
dotnet restore .\QuotesApi.Tests\Quotes.Tests.Integration.csproj
dotnet build .\QuotesApi\QuotesApi.csproj --no-restore
dotnet build .\Quotes.Tests.Unit\Quotes.Tests.Unit.csproj --no-restore
dotnet build .\QuotesApi.Tests.Domain\QuotesApi.Tests.Domain.csproj --no-restore
dotnet build .\QuotesApi.Tests\Quotes.Tests.Integration.csproj --no-restore
dotnet test .\Quotes.Tests.Unit\Quotes.Tests.Unit.csproj --no-build
dotnet test .\QuotesApi.Tests.Domain\QuotesApi.Tests.Domain.csproj --no-build
dotnet test .\QuotesApi.Tests\Quotes.Tests.Integration.csproj --no-build
```

The integration suite requires a working Docker daemon and uses a SQL Server
Testcontainers fixture. The Application Insights tests use a generated test
connection string and an in-process mock Azure transport; they do not require
an Azure resource. Existing in-memory trace exporter tests remain in place.
