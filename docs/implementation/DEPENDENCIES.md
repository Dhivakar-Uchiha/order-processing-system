# Dependencies

Every version is fixed in one place: packages in `Directory.Packages.props`, the SDK in `global.json`, images in `compose.yaml` and `Dockerfile`.

## Tools

| Tool | Version | Needed for |
|---|---|---|
| Docker with Compose | tried with Docker 29.4.3 and Compose 5.1.3 | Start with containers, database of the tests, container tests, speed program |
| .NET SDK | 10.0.200 or a later 10.0 | Tests, and a start without Docker |
| PostgreSQL | 18 (tried with 18.7) | Only for a start without Docker. The container brings its own |
| Git | any current version | Clone; the test TC-127 |
| `dotnet-ef` | 10.0.16, local tool in `dotnet-tools.json` | Only to write a new migration |

## Images

| Image | Use |
|---|---|
| `mcr.microsoft.com/dotnet/sdk:10.0` | Builds the application |
| `mcr.microsoft.com/dotnet/aspnet:10.0-noble-chiseled` | Runs it. Small, without a shell and without root |
| `postgres:18.7` | Database of the application, of the tests and of the speed program |
| `ghcr.io/gitleaks/gitleaks:v8.30.1` | Searches the repository for secrets in TC-127 |

## Packages of the application

| Package | Version | Purpose |
|---|---|---|
| `Microsoft.AspNetCore.Authentication.JwtBearer` | 10.0.16 | Checks the token of a session |
| `Microsoft.AspNetCore.OpenApi` | 10.0.16 | Description of the interface. Used only in Development |
| `Swashbuckle.AspNetCore.SwaggerUI` | 11.0.1 | Page that shows it. Used only in Development |
| `Npgsql.EntityFrameworkCore.PostgreSQL` | 10.0.4 | Entity Framework Core for PostgreSQL |
| `NSec.Cryptography` | 26.4.0 | Argon2id for passwords |
| `Serilog.AspNetCore` | 11.0.1 | System log |
| `Serilog.Sinks.File` | 8.0.0 | Log files by the hour |
| `Microsoft.EntityFrameworkCore.Design` | 10.0.16 | Only for writing migrations; not part of the delivered program |

`Microsoft.EntityFrameworkCore`, `.Abstractions` and `.Relational` are fixed at 10.0.16, so that all parts use one version.

**Raised because of known vulnerabilities**: `Microsoft.Bcl.Cryptography` 10.0.16 and `System.Text.Json` 11.0.1 come in through other packages. Their original versions were
reported under GHSA-jhxf-6qff-p2jg and GHSA-mr7c-36pq-2g89.

## Packages of the tests

| Package | Version | Purpose |
|---|---|---|
| `xunit.v3`, `xunit.runner.visualstudio` | 4.0.4, 4.0.2 | Test framework and its runner |
| `Microsoft.NET.Test.Sdk` | 18.13.0 | `dotnet test` |
| `Microsoft.AspNetCore.Mvc.Testing` | 10.0.16 | Starts the real application inside a test |
| `Microsoft.Extensions.TimeProvider.Testing` | 10.11.1 | A clock that only the test moves |

`tests/Load` uses no package of its own.

## Check for vulnerabilities

Each restore checks all packages, also the indirect ones, and a finding stops the build. By hand:

```bash
dotnet list OrderProcessing.slnx package --vulnerable --include-transitive
```
