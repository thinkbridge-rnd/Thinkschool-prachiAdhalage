# Day 4 - Piece 1: Authentication Test Coverage

## Objective

Drive the copied Day 3 authentication code to at least 80% line coverage using meaningful unit and SQL Server integration tests.

## Architecture

The relevant projects are:

- `QuotesApi/`: production API.
- `Quotes.Tests.Unit/`: xUnit unit tests.
- `QuotesApi.Tests/`: xUnit integration tests using SQL Server Testcontainers.
- `QuotesApi.Tests.Domain/`: test-domain project.

Authentication code includes `Auth/AuthExtensions.cs`, `Auth/AuthService.cs`, `Auth/JwtTokenService.cs`, `Auth/RefreshTokenService.cs`, login and refresh request types, refresh-token/user models, the delete-own-quote authorization handler, JWT/auth configuration in `Program.cs`, `ExceptionMiddleware`, and `IClock`/`SystemClock`.

EF Core migration classes are excluded from coverage reporting.

## Execution Flow

Login validates credentials and returns a signed access token plus a hashed-and-persisted refresh token. Refresh rotates an active token, revokes the old token, and creates a replacement in the same family. Reuse revokes every token in the family. Logout revokes the presented token. JWT and authorization middleware enforce issuer, audience, signature, lifetime, scope, authentication, and resource ownership.

## Configuration Fix

`Jwt:RefreshTokenDays` was missing from `appsettings.json`. The real configuration now sets it to `7`, matching the existing unit-test and integration-test expiry expectation. A real configuration-loading unit test prevents the setting from being removed again.

## Test Strategy

- Unit tests cover auth services, JWT generation, refresh-token lifecycle, configuration, clocks, and middleware behavior.
- Integration tests cover HTTP endpoints, real SQL Server persistence, JWT validation, authorization, and concurrent refresh rotation.
- Two real SQL Server transactions competing for the same refresh token are covered. SQL Server uses a serializable transaction and `UPDLOCK, HOLDLOCK`; SQLite and unit tests retain their existing provider behavior.

## Existing and New Tests

Existing tests already covered login, refresh, logout, reuse, expiry, JWT basics, authorization, scopes, and ownership. New tests add:

- Real `appsettings.json` refresh expiry configuration.
- System clock UTC behavior.
- Exception middleware 500/ProblemDetails behavior and cancellation handling.
- ProblemDetails `application/problem+json` content type.
- Wrong JWT signing key, issuer, and audience.
- Exactly-one-success concurrent SQL Server refresh rotation.
- Authenticated principal with no `NameIdentifier` claim does not satisfy quote ownership.
- Exception after the HTTP response starts rethrows instead of replacing the started response.

## Bugs Fixed

- Added the missing `Jwt:RefreshTokenDays: 7` setting.
- Fixed concurrent refresh rotation by locking the SQL Server refresh-token row and using a serializable transaction.
- Preserved the requested ProblemDetails content type instead of allowing JSON serialization to replace it.

## Coverage

Migrations and test assemblies are excluded. Combined unit and integration coverlet results were merged with ReportGenerator; source lines are not double-counted.

| Metric | Baseline | Final |
|---|---:|---:|
| Authentication-only line coverage | 91.4% (277/303) | 99.7% (311/312) |
| Authentication-only branch coverage | 90.6% (29/32) | 94.4% (34/36) |
| Whole API line coverage | 93.9% (804/856) | 96.8% (838/865) |
| Whole API branch coverage | 90.2% (83/92) | 91.6% (88/96) |

Authentication-only means `QuotesApi.Auth.*`, `QuotesApi.Authorization.*`, `QuotesApi.ExceptionMiddleware`, clock classes, `QuotesApi.Models.User`, and `QuotesApi.Models.RefreshToken`.

## Verification

Baseline: 60 unit tests and 54 integration tests passed.

Final: 66 unit tests and 58 integration tests passed; 124 total, 0 failed, 0 skipped.

Release build succeeded with 0 errors. The build reports existing NU1903 warnings for `Microsoft.Bcl.Cryptography` 10.0.2.

## Reproduce

```powershell
dotnet build "Day-4/piece1/QuotesApi.Tests/Quotes.Tests.Integration.csproj" -c Release

dotnet test "Day-4/piece1/Quotes.Tests.Unit/Quotes.Tests.Unit.csproj" -c Release --collect:"XPlat Code Coverage" --results-directory "$env:TEMP\day4-coverage\final-unit"

dotnet test "Day-4/piece1/QuotesApi.Tests/Quotes.Tests.Integration.csproj" -c Release --collect:"XPlat Code Coverage" --results-directory "$env:TEMP\day4-coverage\final-integration"

reportgenerator "-reports=$env:TEMP\day4-coverage\final-unit\*\coverage.cobertura.xml;$env:TEMP\day4-coverage\final-integration\*\coverage.cobertura.xml" "-targetdir=$env:TEMP\day4-coverage\final-html" "-reporttypes:Html;TextSummary;Cobertura"
```
