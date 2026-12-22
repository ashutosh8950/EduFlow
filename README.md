# EduFlow

[![CI](https://github.com/ashutosh8950/EduFlow/actions/workflows/ci.yml/badge.svg?branch=main)](https://github.com/ashutosh8950/EduFlow/actions/workflows/ci.yml)

EduFlow is an admissions workflow application built with ASP.NET Core MVC. Students can explore courses and manage applications, while admissions staff can review decisions and administrators can manage courses.

This repository is a portfolio project. It includes a web application, a SQL Server data layer, and automated tests.

## Features

### Student

- Register, sign in, and sign out.
- View and update a student profile.
- Browse active courses and view course details.
- Save an application as a draft, continue editing it, and submit it.
- View application status and public status history.

### Admissions Officer

- Search and filter the application queue by status, course, and submission date.
- Sort and page through results.
- Move submitted applications into review.
- Approve or reject applications under review.
- Add a message for the student and an internal note.

Admissions Officer accounts are created from configured bootstrap settings. There is no public staff registration page.

### Administrator

- View application totals, status counts, active course counts, and recent activity.
- Review applications across all statuses.
- Create, edit, activate, and deactivate courses.

### Course API

- `GET /api/v1/courses` returns active courses for signed-in students.
- `GET /api/v1/courses/{id}` returns an active course for signed-in students.

## Technology

| Area | Technology |
|---|---|
| Runtime | .NET 10 |
| Web | ASP.NET Core MVC and Razor Views |
| Data | Entity Framework Core 10.0.16 and SQL Server |
| Authentication | ASP.NET Core Identity 10.0.16 |
| API description | ASP.NET Core OpenAPI 10.0.16 |
| UI assets | Bootstrap, jQuery, and jQuery Validation |
| Tests | xUnit 2.9.3, Microsoft.NET.Test.Sdk 17.14.1, EF Core InMemory 10.0.16 |
| EF command-line tool | dotnet-ef 10.0.16 |

## Architecture

EduFlow is a modular monolith. The Web project handles MVC pages, the course API, and Identity setup. Application services contain course and admission rules. Infrastructure provides EF Core repositories, Identity storage, and SQL Server access.

```mermaid
flowchart LR
    Browser[Browser]
    Web[ASP.NET Core MVC and Course API]
    Views[Razor Views]
    Services[Application Services and Domain]
    Repositories[Infrastructure Repositories]
    Context[EF Core ApplicationDbContext]
    Identity[ASP.NET Core Identity]
    Database[(SQL Server)]
    Bootstrap[Bootstrap Account Initializer]

    Browser --> Web
    Web --> Views
    Views --> Browser
    Web --> Services
    Services --> Repositories
    Repositories --> Context
    Web --> Identity
    Identity --> Context
    Bootstrap --> Identity
    Bootstrap --> Context
    Context --> Database
```

## Setup

### Requirements

- .NET 10 SDK
- SQL Server
- A connection string for a development database

### Configure local settings

From the repository root, store configuration in .NET User Secrets. Replace each placeholder with values for your own development environment. Do not commit real connection details or account credentials.

```powershell
dotnet user-secrets --project src/EduFlow.Web set "ConnectionStrings:DefaultConnection" "<YOUR_SQL_SERVER_CONNECTION_STRING>"
dotnet user-secrets --project src/EduFlow.Web set "AdminBootstrap:Email" "<ADMIN_EMAIL>"
dotnet user-secrets --project src/EduFlow.Web set "AdminBootstrap:Password" "<ADMIN_PASSWORD>"
dotnet user-secrets --project src/EduFlow.Web set "AdmissionsOfficerBootstrap:Email" "<OFFICER_EMAIL>"
dotnet user-secrets --project src/EduFlow.Web set "AdmissionsOfficerBootstrap:Password" "<OFFICER_PASSWORD>"
```

The account settings are optional. In Development, the initializer creates configured bootstrap accounts when they do not already exist. Normal Production startup never provisions these accounts. To provision them once, supply the bootstrap credentials and database connection through the production host's secret/configuration provider, set `BootstrapAccounts__RunOnce=true` for a one-off process, and run:

```powershell
$env:ASPNETCORE_ENVIRONMENT = "Production"
$env:BootstrapAccounts__RunOnce = "true"
dotnet run --no-launch-profile --project src/EduFlow.Web/EduFlow.Web.csproj
Remove-Item Env:BootstrapAccounts__RunOnce
```

That process exits after provisioning. Remove the one-shot setting immediately and do not leave bootstrap credentials in the normal web process. Bootstrap passwords are used only when creating a missing account; changing a configured password does not rotate an existing account's password. Use the organization's approved operator process for password rotation and emergency account disablement. Public student registration is available in the application.

### Restore and prepare the database

```powershell
dotnet tool restore
dotnet restore EduFlow.sln
dotnet ef database update --project src/EduFlow.Infrastructure/EduFlow.Infrastructure.csproj --startup-project src/EduFlow.Web/EduFlow.Web.csproj
```

Use a development database when applying migrations locally.

### Production SQL Server configuration

Provide `ConnectionStrings__DefaultConnection` through the hosting platform's secret or configuration provider; do not commit production connection strings. Production startup requires SQL encryption and server-certificate validation, for example `Encrypt=True;TrustServerCertificate=False`, with a certificate chain trusted by the host. Use a least-privilege SQL identity. `TrustServerCertificate=True` is suitable only for local development.

### Run the web application

```powershell
dotnet run --project src/EduFlow.Web/EduFlow.Web.csproj --launch-profile https
```

Open the HTTPS address printed by the application.

## Run Tests

Run all tests from the repository root:

```powershell
dotnet test EduFlow.sln
```

The test project uses EF Core InMemory for many data tests. It does not replace tests against a real SQL Server database or browser-based end-to-end tests.

## Screenshots

![Student course catalog](docs/screenshots/student-course-catalog.png)

![Student application details](docs/screenshots/student-application-details.png)

![Admissions review queue](docs/screenshots/admissions-review-queue.png)

![Administrator dashboard](docs/screenshots/administrator-dashboard.png)

## Future Improvements (Not Built Yet)

- Student withdrawal workflow.
- Email confirmation, password recovery, and application status notifications.
- Document uploads for applications.
- Reviewer assignment and workload views.
- Configurable application questions and admission cycles.
- SQL Server integration tests and browser end-to-end tests.
- Expanded API endpoints beyond course reads.

## Project Structure

```text
src/
  EduFlow.Application/      Domain models and application services
  EduFlow.Infrastructure/   EF Core, repositories, Identity, and migrations
  EduFlow.Web/              MVC controllers, API, Razor views, and startup
tests/
  EduFlow.Tests/            Authentication, workflow, course, profile, and integrity tests
```

## Author

[Ashutosh Gupta](https://github.com/ashutosh8950)
