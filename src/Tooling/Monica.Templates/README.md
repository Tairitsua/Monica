# Monica Templates

Official `dotnet new` templates for the shortest path from an empty directory to a running Monica application.

Both templates restore packages on creation. For a local feed or another Monica build, pass `--framework-version <VERSION>` to `dotnet new` to select that version before restore.

## Create an order API

```bash
dotnet new install Monica.Templates@1.0.0-rc.16
dotnet new monica-orders --name Acme.Orders
cd Acme.Orders
dotnet run --project Acme.Orders.Api
```

Follow the generated README to create and read an order. This .NET 10 example keeps the in-memory store in the domain, the HTTP actions and DTOs in one role, and composition in the host. Restarting clears orders.

## Start with an observable host

```bash
dotnet new monica-api --name Acme.Service
cd Acme.Service
dotnet run
```

Open the URL printed by ASP.NET Core and visit the built-in endpoints.

- `/` for the starter discovery document
- `/health` for readiness and `/alive` for process liveness

The host collects OpenTelemetry metrics without exposing a scrape endpoint. Use `monica.AddOpenTelemetry().UseConsoleExporter()` in the existing registration to inspect them locally.

## Maintain the embedded version

The source template version should match `Directory.Build.props` during normal development:

```bash
python3 eng/sync-template-version.py --check
```

Synchronize it explicitly when preparing a versioned package:

```bash
python3 eng/sync-template-version.py --version 1.0.0
```

The release workflow runs the synchronization command with the resolved tag or dispatch version before building and packing.

## Test a local package

```bash
dotnet pack src/Tooling/Monica.Templates/Monica.Templates.csproj --configuration Release
dotnet new install src/Tooling/Monica.Templates/bin/Release/Monica.Templates.*.nupkg
```

## Package maturity

The orders template uses Stable-tier `Monica.ApplicationModel`, `Monica.Application`, `Monica.WebApi` and the private build dependency `Monica.Generators`.

The observable host also uses Stable-tier packages.

- `Monica.Core` for host-bound composition and module lifecycle
- `Monica.HealthCheck` for native readiness, liveness, and sanitized host health snapshots
- `Monica.OpenTelemetry` for production-compatible metrics

Provider integrations are opt-in after the application has a concrete infrastructure choice. Labs packages are excluded from the default template so experimental capabilities never become accidental production dependencies.
