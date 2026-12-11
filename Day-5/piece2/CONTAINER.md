# QuotesApi as a container image (no Dockerfile)

Day 5, Piece 2. The image is built by the .NET SDK from `dotnet publish`, with no Dockerfile.

The result is `quotes-api:0.1.0`. It runs on `mcr.microsoft.com/dotnet/aspnet:10.0-alpine` as the non-root user `app` (UID 1654) and listens on port 8080.

---

## 1. Container image concepts

| Term | Meaning here |
|---|---|
| **Image** | A read-only, layered filesystem plus metadata (entrypoint, user, ports, env). `quotes-api:0.1.0` is one image. |
| **Base image** | The layers we build on top of. `aspnet:10.0-alpine` provides Alpine Linux and the ASP.NET Core runtime, but no SDK. |
| **Repository : tag** | The image name (`quotes-api`) and version (`0.1.0`). |
| **Container** | A running instance of an image. It has its own writable layer, which is lost when the container is removed. |
| **Named volume** | Storage managed by Docker that lives outside the container, so data survives container restarts and removal. |
| **Port mapping** | `-p 8080:8080` sends host port 8080 to container port 8080. |

## 2. Why no Dockerfile is required

The .NET SDK (8+) has a built-in `PublishContainer` target. When you run `dotnet publish /t:PublishContainer`, the SDK:

1. Publishes the app for the requested runtime (here `linux-musl-x64`).
2. Downloads the base image's layers directly from the registry (`mcr.microsoft.com`).
3. Adds one new layer containing the publish output at `/app`.
4. Writes the image metadata from MSBuild properties:
   - Entrypoint: `dotnet /app/QuotesApi.dll`
   - Working directory: `/app/`
   - User: `1654`
   - Exposed port: `8080/tcp`
5. Loads the finished image into the local Docker daemon.

A Dockerfile would just repeat these steps. The SDK already knows the runtime, the publish output and the entrypoint, so it can produce the same image itself.

## 3. Container properties in `QuotesApi/QuotesApi.csproj`

```xml
<PropertyGroup>
  <ContainerRepository>quotes-api</ContainerRepository>
  <ContainerImageTag>0.1.0</ContainerImageTag>
  <ContainerBaseImage>mcr.microsoft.com/dotnet/aspnet:10.0-alpine</ContainerBaseImage>
</PropertyGroup>

<ItemGroup>
  <ContainerPort Include="8080" Type="tcp" />
</ItemGroup>
```

- **`ContainerUser` is not set on purpose.** The .NET 8+ base images default to the non-root user `app` (UID 1654), and we keep that.
- **The project file contains no secrets or environment-specific values.** The signing key and the database path are supplied when the container runs.

## 4. Why `--os linux-musl --arch x64`

Alpine Linux uses the **musl** C library. Most other Linux distributions use **glibc**.

- `--os linux` publishes for `linux-x64`, which is glibc.
- `--os linux-musl` publishes for `linux-musl-x64`.

The managed .NET code runs on either one. Native libraries are different: they're built for one C library only. The SQLite provider ships a native `libe_sqlite3.so` for each runtime. With `--os linux`, the glibc build is copied into the image, and it fails on Alpine:

```
Error relocating /app/libe_sqlite3.so: fcntl64: symbol not found
System.DllNotFoundException: Unable to load shared library 'e_sqlite3'
```

With `--os linux-musl`, the SDK copies the musl build of SQLite instead, and it loads correctly. Rule of thumb: **an Alpine base image needs the `linux-musl-*` runtime**.

## 5. Publish (build the image)

Run from `Day-5/piece2/QuotesApi` in **PowerShell**:

```powershell
dotnet publish --os linux-musl --arch x64 /t:PublishContainer
```

- `dotnet publish` uses the Release configuration by default (.NET 8+), so `-c Release` isn't needed.
- Expected output:
  ```
  Building image 'quotes-api' with tags '0.1.0' on top of base image 'mcr.microsoft.com/dotnet/aspnet:10.0-alpine'.
  Pushed image 'quotes-api:0.1.0' to local registry via 'docker'.
  ```
- In **Git Bash**, `/t:PublishContainer` gets rewritten as a Windows path, which causes `MSB1009: Project file does not exist`. Use `-t:PublishContainer` there, or run the command in PowerShell.

To check the image:

```powershell
docker images quotes-api
docker image inspect quotes-api:0.1.0 --format "User={{.Config.User}} Ports={{json .Config.ExposedPorts}} Entrypoint={{json .Config.Entrypoint}}"
# User=1654 Ports={"8080/tcp":{}} Entrypoint=["dotnet","/app/QuotesApi.dll"]
```

## 6. One-time volume ownership (before the first run)

```powershell
docker run --rm -u 0 -v quotes-data:/data mcr.microsoft.com/dotnet/aspnet:10.0-alpine chown 1654:1654 /data
```

**Why this is needed:**
- When a new named volume is mounted, Docker copies the ownership of the matching folder in the image.
- Our image has no `/app/data` folder, so the volume root is created as `root:root` with mode `755`.
- The non-root `app` user then can't create `quotes.db`.

This command creates the `quotes-data` volume if it doesn't exist yet, and gives its root folder to UID 1654.

**Only this setup container runs as root (`-u 0`).** It exits and is removed straight away (`--rm`). The application container never runs as root; it always runs as UID 1654.

The ownership is stored in the volume itself, so this is needed only once per volume. Run it again only if the volume is deleted and recreated.

To check the ownership:

```powershell
docker run --rm -v quotes-data:/app/data --entrypoint sh quotes-api:0.1.0 -c "ls -ldn /app/data"
# drwxr-xr-x    2 1654     1654   ...  /app/data
```

## 7. Run

Provide a signing key of at least 32 bytes **at runtime only**. Keep it out of `appsettings*.json`, the project file, the image, shell history and documentation.

```powershell
# Generate a random key into an environment variable for this session only (never echo it).
# Works in Windows PowerShell 5.1 and PowerShell 7.
$bytes = New-Object byte[] 48
[Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($bytes)
$env:Jwt__SigningKey = [Convert]::ToBase64String($bytes)

docker run -d --name quotes-api -p 8080:8080 `
  -e ASPNETCORE_ENVIRONMENT=Production `
  -e Jwt__SigningKey `
  -e "ConnectionStrings__QuotesDb=Data Source=/app/data/quotes.db" `
  -v quotes-data:/app/data `
  quotes-api:0.1.0
```

- `-e Jwt__SigningKey` gives only the **name**. Docker copies the value from your shell's environment, so the secret never appears in the command line.
- If you need to type the value directly, use `-e Jwt__SigningKey=<your-32+-byte-secret>`. That puts it in shell history and in `docker inspect`, so prefer the name-only form.
- Restarting with a different key invalidates all tokens issued with the old key.

### Environment variables

| Variable | Required | Value | Purpose |
|---|---|---|---|
| `Jwt__SigningKey` | **yes** | at least 32 bytes, secret | Signs and validates the API's own JWTs. If it's missing or too short, startup validation stops the app. |
| `ConnectionStrings__QuotesDb` | yes, in a container | `Data Source=/app/data/quotes.db` | Overrides the default relative path `quotes.db`. That default resolves to `/app/quotes.db`, which is owned by root, can't be written, and isn't persisted. |
| `ASPNETCORE_ENVIRONMENT` | no | `Production` (default) | Production skips the demo user seeding and removes SQL text from traces. |
| `OTEL_EXPORTER_OTLP_ENDPOINT` | no | `http://host.docker.internal:4317` | Sends traces to Jaeger running on the host (`../docker-compose.observability.yml`). If unset, no traces are exported. |

`__` (double underscore) is how .NET configuration writes a nested key as an environment variable. For example, `Jwt__SigningKey` becomes `Jwt:SigningKey`.

Optional **Development demo mode** (local demos only): add `-e ASPNETCORE_ENVIRONMENT=Development`.
- On startup, the app seeds the user `test@example.com` (password `TestPassword123!`), so `POST /api/auth/login` works straight away.
- It also logs SQL commands and keeps the access token lifetime at 1 hour.
- Never use it for anything that's actually deployed.

Optional **tracing**: add `-e OTEL_EXPORTER_OTLP_ENDPOINT=http://host.docker.internal:4317`, then view traces at http://localhost:16686.

### Port mapping

The .NET 8+ images listen on `http://+:8080` by default (`ASPNETCORE_HTTP_PORTS=8080`). `-p 8080:8080` maps host port 8080 to container port 8080.

If host port 8080 is taken, change only the host side, e.g. `-p 5080:8080`.

## 8. Verify

### Health endpoint (anonymous)

```powershell
curl.exe -i http://localhost:8080/health
# HTTP/1.1 200 OK ... Healthy
```

`/health` is mapped with `.AllowAnonymous()`, so it works without a token. The integration test `QuotesApi.Tests/HealthEndpointTests.cs` checks this.

### API

```powershell
curl.exe -i http://localhost:8080/api/quotes
# HTTP/1.1 200 OK ... []   (an empty list on a fresh database)
```

### SQLite: migrations and persistence

```powershell
docker exec quotes-api ls -ln /app/data
# quotes.db, quotes.db-shm, quotes.db-wal, all owned by 1654:1654

docker inspect quotes-api --format "{{range .Mounts}}{{.Type}} {{.Name}} -> {{.Destination}}{{end}}"
# volume quotes-data -> /app/data
```

**Migrations:**
- `MigrateAsync()` runs at startup and creates and migrates the database automatically.
- `appsettings.json` sets the EF Core log level to Warning, so the migration messages don't appear in Production logs.
- A clean startup with no `ERR` or `FTL` lines, plus a `200` from `/api/quotes`, shows the schema exists.
- To read the history table directly, copy the **whole folder**. SQLite uses WAL mode, so recent changes are in `quotes.db-wal`.
  ```powershell
  docker cp quotes-api:/app/data .\dbcopy
  # then query dbcopy\quotes.db: SELECT MigrationId FROM __EFMigrationsHistory;  -> 7 rows
  ```

**Persistence across restart:**

```powershell
docker exec quotes-api stat -c "inode=%i" /app/data/quotes.db
docker restart quotes-api
docker exec quotes-api stat -c "inode=%i" /app/data/quotes.db   # same inode, so the same file
curl.exe http://localhost:8080/api/quotes                        # still 200
```

The data also survives `docker rm -f quotes-api` followed by a new `docker run` with the same `-v quotes-data:/app/data`. Only `docker volume rm quotes-data` deletes it.

### Non-root user

```powershell
docker exec quotes-api id
# uid=1654(app) gid=1654(app) groups=1654(app)
```

## 9. Troubleshooting

| Symptom | Cause | Fix |
|---|---|---|
| `Error relocating /app/libe_sqlite3.so: fcntl64: symbol not found` / `DllNotFoundException: e_sqlite3` | Published for `linux-x64` (glibc) but running on Alpine (musl) | Republish with `--os linux-musl --arch x64` (section 4) |
| `SQLite Error 14: 'unable to open database file'` | The volume root is owned by root, and the app runs as UID 1654 | Run the one-time `chown 1654:1654` (section 6). Check with `ls -ldn /app/data`. |
| `OptionsValidationException ... Jwt:SigningKey` at startup | `Jwt__SigningKey` is missing or under 32 bytes | Set the variable in your shell before `docker run -e Jwt__SigningKey` |
| `Configuration error: 'ConnectionStrings:QuotesDb' is missing` | Connection string set to empty | Pass `ConnectionStrings__QuotesDb=Data Source=/app/data/quotes.db` |
| `MSB1009: Project file does not exist. Switch: t:PublishContainer` | Git Bash rewrote `/t:...` as a path | Use PowerShell, or `-t:PublishContainer` |
| `Bind for 0.0.0.0:8080 failed: port is already allocated` | Something else is using host port 8080 | Stop it, or map another host port (`-p 5080:8080`) |
| `Conflict. The container name "/quotes-api" is already in use` | An old container still exists | `docker rm -f quotes-api` (the volume and its data are kept) |
| Container exits immediately | Startup failure | `docker logs quotes-api` shows the exception |
| Traces don't appear in Jaeger | `localhost` inside a container means the container itself | Use `http://host.docker.internal:4317` and make sure the Jaeger compose stack is running |

## 10. Cleanup

```powershell
docker rm -f quotes-api          # removes the container; the data stays in the volume
docker volume rm quotes-data     # deletes the database permanently
docker rmi quotes-api:0.1.0      # removes the image
```
