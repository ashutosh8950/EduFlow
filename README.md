# EduFlow

[![CI](https://github.com/ashutosh8950/EduFlow/actions/workflows/ci.yml/badge.svg?branch=main)](https://github.com/ashutosh8950/EduFlow/actions/workflows/ci.yml)

EduFlow is an ASP.NET Core admissions workflow application for course applications, review, merit-based allocation, and student offer management.

## Screenshots

Screenshots show the Docker demo stack with fake data only (example.test addresses).

**Home**

<img src="docs/screenshots/home.png" alt="EduFlow home page" width="800">

**Student: course catalog**

<img src="docs/screenshots/student-course-catalog.png" alt="Student course catalog" width="800">

**Student: my applications**

<img src="docs/screenshots/student-my-applications.png" alt="Student my applications page" width="800">

**Student: allocation offer with countdown**

<img src="docs/screenshots/student-my-allocation.png" alt="Student allocation offer with countdown" width="800">

**Student: mobile (360px)**

<img src="docs/screenshots/student-my-allocation-mobile.png" alt="Student allocation page on a 360 pixel mobile screen" width="260">

**Admissions officer: application queue**

<img src="docs/screenshots/officer-application-queue.png" alt="Admissions officer application queue" width="800">

**Admissions officer: application details**

<img src="docs/screenshots/officer-application-details.png" alt="Admissions officer application details" width="800">

**Administrator: analytics**

<img src="docs/screenshots/admin-analytics.png" alt="Administrator admissions analytics" width="800">

## Features

| User | Capabilities |
|---|---|
| Student | Register, sign in, manage a profile, browse courses, save draft applications and submit them, view status history, recover a password, and accept or decline allocation offers. |
| Admissions Officer | Work the review queue, review applications, verify merit/category information, view analytics, preview allocations, publish allocations, and process expired offers. |
| Administrator | Manage courses, manage seat plans and allocations, review applications across statuses, and view analytics. |

### Email notifications

- Password recovery sends a reset message when an active account requests a password reset.
- Publishing an allocation sends offer messages to allocated students.
- A waitlist promotion sends a message to the promoted student.
- Offer expiry sends an expiry message, and expiry processing can also send a promotion message when a waitlisted student receives the released seat.
- Email delivery is configurable with `Email:Provider`: SMTP for deployed environments or file-based delivery for local and demo use.

## Course API

- `GET /api/v1/courses` returns active courses for signed-in students.
- `GET /api/v1/courses/{id}` returns an active course for signed-in students.

## Tech stack

- .NET 10 and ASP.NET Core MVC with Razor Views.
- Entity Framework Core 10.0.16 with SQL Server.
- ASP.NET Core Identity 10.0.16.
- xUnit 2.9.3 and Microsoft.NET.Test.Sdk for automated tests.
- EF Core InMemory for application-level tests.
- Testcontainers.MsSql 4.17.0 for SQL Server integration tests.
- MailKit 4.16.0 for SMTP email delivery.

## Architecture

EduFlow is organized as a layered application. Application contains domain models and application services. Infrastructure contains EF Core repositories, SQL Server access, Identity persistence, and email delivery. Web contains MVC controllers, Razor views, startup, and HTTP concerns. The test projects exercise the application and infrastructure layers.

```mermaid
flowchart LR
    Browser["Browser"] --> Web["EduFlow.Web"]
    Web --> Application["EduFlow.Application"]
    Web --> Infrastructure["EduFlow.Infrastructure"]
    Infrastructure --> Application
    Infrastructure --> SQL[("SQL Server")]
```

## Security

- Content Security Policy is enforced in production. The policy restricts scripts and styles to the application itself and disallows framing and unsafe object content.
- Security headers include `X-Content-Type-Options`, `X-Frame-Options`, `Referrer-Policy`, and a restrictive `Permissions-Policy`.
- ASP.NET Core rate limiting is enabled, including a separate authentication policy. The anonymous `/healthz` endpoint is excluded from rate limiting.
- ASP.NET Core Identity enables lockout for new users after repeated failed sign-in attempts.
- State-changing MVC actions use antiforgery validation and antiforgery tokens.
- Role policies separate administrator, admissions-review, and student access.
- Production SQL configuration rejects `TrustServerCertificate=True` and requires encrypted connections with certificate validation.
- The Docker Compose demo provisions a demo CA and SQL Server certificate. The web container trusts that CA and connects with `Encrypt=True;TrustServerCertificate=False`.

## Testing

The solution has 200+ automated tests, including 31 SQL Server integration tests run against real SQL Server containers.

The solution contains xUnit tests for application behavior, MVC/controller behavior, Identity and security behavior, and persistence rules. SQL Server integration tests use Testcontainers to start an isolated SQL Server container.

Run the solution tests from the repository root:

```powershell
dotnet test EduFlow.sln
```

When Docker is unavailable, SQL Server integration tests skip locally. They fail instead when running with `CI=true` or `EDUFLOW_REQUIRE_DOCKER=true`. To require Docker explicitly, set `EDUFLOW_REQUIRE_DOCKER` before running the SQL test project:

```powershell
$env:EDUFLOW_REQUIRE_DOCKER = "true"
dotnet test tests/EduFlow.SqlServer.Tests/EduFlow.SqlServer.Tests.csproj
```

## Quick start with Docker Compose

1. Copy `.env.example` to `.env`.
2. Replace the example values with your own strong local values. Keep `.env` private; it is not committed.
3. Start the stack:

   ```powershell
   docker compose up -d
   ```

4. Open [http://localhost:8081](http://localhost:8081). The health endpoint is [http://localhost:8081/healthz](http://localhost:8081/healthz) and returns `Healthy` when the web container is ready.

`DEMO_DATA_SEED=true` opts into the idempotent fake-data seeder. It creates demo courses and applications, including reviewable applications and a published allocation with a pending offer. Demo student addresses use the `@example.test` domain and are fake. The seeder is disabled by default.

The following `.env` variable names are used by the Compose demo:

- `MSSQL_SA_PASSWORD`
- `ADMIN_BOOTSTRAP_EMAIL`
- `ADMIN_BOOTSTRAP_PASSWORD`
- `ADMISSIONS_OFFICER_BOOTSTRAP_EMAIL`
- `ADMISSIONS_OFFICER_BOOTSTRAP_PASSWORD`
- `DEMO_DATA_SEED`
- `DEMO_DATA_STUDENT_PASSWORD`
- `BOOTSTRAP_ACCOUNTS_RUN_ONCE`

Keep `BOOTSTRAP_ACCOUNTS_RUN_ONCE=false` for a long-running stack; `true` makes the app exit after bootstrapping.

## Local development without Docker

### Requirements

- .NET 10 SDK
- SQL Server

Use the .NET User Secrets provider for local connection details and credentials, then run the web project with the .NET 10 SDK:

```powershell
dotnet user-secrets init --project src/EduFlow.Web/EduFlow.Web.csproj
dotnet run --project src/EduFlow.Web/EduFlow.Web.csproj
```

For a local database, restore the tool and solution, then apply migrations to a development database only:

```powershell
dotnet tool restore
dotnet restore EduFlow.sln
dotnet ef database update --project src/EduFlow.Infrastructure/EduFlow.Infrastructure.csproj --startup-project src/EduFlow.Web/EduFlow.Web.csproj
```

The Docker stack applies migrations itself when `DATABASE_APPLY_MIGRATIONS_ON_STARTUP` is enabled.

Supply values locally for these configuration keys; do not commit them:

- `ConnectionStrings:DefaultConnection`
- `BootstrapAccounts:RunOnce`
- `AdminBootstrap:Email`
- `AdminBootstrap:Password`
- `AdmissionsOfficerBootstrap:Email`
- `AdmissionsOfficerBootstrap:Password`
- `Email:Provider`
- `Email:Smtp:Host`
- `Email:Smtp:Port`
- `Email:Smtp:UseStartTls`
- `Email:Smtp:Username`
- `Email:Smtp:Password`
- `Email:Smtp:FromAddress`
- `Email:Smtp:FromName`
- `Database:ApplyMigrationsOnStartup`
- `DemoData:Seed`
- `DemoData:StudentPassword`

There is no public staff registration page. Staff accounts come from configured bootstrap settings. Bootstrap passwords are used only when a missing account is created; changing the configured password does not rotate an existing account's password.

## Design decisions

- The officer review queue shows only `Submitted` and `UnderReview` applications; administrators can review all statuses.
- User-facing timestamps are labelled UTC and are displayed without local-time conversion.
- CSP is enforced in production.
- Demo data is opt-in and idempotent.
- Detailed decision records are in [docs/adr](docs/adr/README.md).

## Project structure

```text
src/
  EduFlow.Application/      Domain models and application services
  EduFlow.Infrastructure/   EF Core, repositories, Identity, email, and migrations
  EduFlow.Web/              MVC controllers, API, Razor views, and startup
tests/
  EduFlow.Tests/            Application, MVC, Identity, security, and workflow tests
  EduFlow.SqlServer.Tests/  SQL Server integration tests using Testcontainers
```

## Future improvements (not built yet)

- Student withdrawal workflow.
- Email confirmation at registration.
- Email notifications for review-status changes.
- Document uploads.
- Browser end-to-end tests.
- Azure deployment with CI/CD.

## Author

Ashutosh Gupta - [GitHub](https://github.com/ashutosh8950)
