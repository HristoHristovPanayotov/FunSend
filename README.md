# FunSend

An online platform for sharing short videos — diploma project, stage 1.

Registered users upload short vertical videos; everybody else watches them in
a continuous feed, likes them, follows the authors and reports what breaks the
rules. Administrators moderate the content and read the statistics.

## Documentation

The written part of the project lives in [`docs/`](docs/README.md), in
Bulgarian, as the diploma requires:

- [Увод](docs/01-uvod.md) — subject, concept, roles, goal, tasks, expected
  results, scope of stage 1
- [Глава 1. Проучвателна част](docs/02-prouchvatelna-chast.md) — the research
  into TikTok, YouTube Shorts and Instagram Reels, and what follows from it
- [Глава 2. Проектиране](docs/03-proektirane.md) — technology choices, the
  layered architecture, design patterns, security and the UI design
- [Глава 3. Реализация](docs/04-realizatsiya.md) — how the three layers are
  built, the upload checks, and security in the pipeline
- [Глава 4. Тестване](docs/05-testvane.md) — the two test suites, coverage,
  the security checks, and what is not tested
- [Ръководство](docs/06-rakovodstvo.md) — installing, running, every setting,
  and troubleshooting
- [Публикуване](docs/07-publikuvane.md) — choosing the host, the deployment
  steps, and troubleshooting a published site
- [Проект на базата данни](docs/database/README.md) — ER diagram and the
  design decisions, with [schema.sql](docs/database/schema.sql) beside it
- [Отчет за Етап 2](docs/etap-2.md) — what is implemented, what remains, and
  how to demonstrate the main flow

The rest of this file describes the code: how it is built and how to run it.

## How it is put together

Three layers with one direction of dependencies, `Web -> Services -> Data`:

| Project | What is in it |
| --- | --- |
| `src/FunSend.Web` | ASP.NET Core 8 MVC: controllers, Razor views, view models, start-up and security configuration |
| `src/FunSend.Services` | the business logic: visibility, uploads, likes, follows, notifications, statistics |
| `src/FunSend.Data` | EF Core 8 Code First: entities, `FunSendDbContext`, migrations, seeding |
| `tests/FunSend.Tests` | NUnit tests of the service layer |

A controller never touches the database directly. Everything that decides
something — who may see a video, who may delete it, what counts as a valid
upload — lives in the service layer, which is why it can be tested without a
web server.

Two design patterns carry weight here. **Strategy**: video storage sits behind
`IVideoStorage`, so the local-disk implementation used for the demo can be
replaced by cloud storage without touching anything else. **Dependency
injection**: every service is registered by its interface, which is also what
lets the tests put an in-memory storage in place of the real one.

## What is built so far

Stage 1 (concept, research, database, foundation) and part of stage 2
(registration, profiles, the working demo) are done; see
[the stage 2 report](docs/etap-2.md) for the full list and what remains.

- Identity with the three roles (Viewer, Creator, Admin), a secure
  authentication cookie and CSRF protection on every POST
- registration that asks for a display name and assigns the roles, and profile
  editing with a picture that is checked to be one
- comments with their own moderation, abuse reports with a moderation queue,
  and an author's figures on their profile
- the whole database: eighteen tables, the `InitialCreate` migration, the
  seeded roles, categories and demo accounts, and `docs/database/schema.sql`
  as the readable reference
- the services: feeds filtered by visibility, upload with format, size and
  length checks, likes, follows, saved videos, notifications and statistics
- the pages: feed, personal feed, player, upload, search, profile, saved
  videos, notifications, administrator dashboard, and custom 403/404/500 pages
- 191 unit tests, 90.7% line coverage of the business layer, plus 112
  integration tests against a real SQL Server and over real HTTP, covering
  the constraints, query translation, the pipeline, XSS and SQL injection
- a GitHub Actions workflow that builds, runs both suites against a SQL Server
  service container, and fails if coverage drops under 65%
- a Dockerfile and compose file that bring the application and its database up
  together, a /health endpoint, security headers, rate limiting on writes, and
  a light theme

Everything the plan schedules up to 26.03.2027 is built, and so is the testing
pass. The one task left from the specification is publishing to a public URL.

## Running it

Needed: the .NET 8 SDK and MS SQL Server (LocalDB is enough).

```bash
dotnet restore FunSend.sln
dotnet run --project src/FunSend.Web
```

The application applies the migrations and seeds the database on start-up, so
an empty server is enough. The demo accounts are created only when a password
is configured:

```bash
dotnet user-secrets set "Seed:DemoPassword" "<a password of your choice>" --project src/FunSend.Web
```

They are then `viewer@funsend.local`, `creator@funsend.local` and
`admin@funsend.local`, one per role. In `Development` the password comes from
`appsettings.Development.json`; set `Seed:CreateDemoAccounts` to `false` for
any deployment that is not the project demo.

Uploaded files are written to `src/FunSend.Web/App_Data/videos`, outside
`wwwroot` on purpose: they are served by `Videos/Stream`, which checks the
visibility rule on every request, so a private video cannot be fetched with a
direct link.

## Configuration

| Key | Meaning |
| --- | --- |
| `ConnectionStrings:DefaultConnection` | the database |
| `VideoUpload:MaxFileSizeBytes` | upload size limit, 100 MB by default |
| `VideoUpload:MaxDurationSeconds` | length limit, 180 s by default |
| `VideoUpload:AllowedExtensions` | `.mp4`, `.webm`, `.mov` |
| `VideoStorage:RootPath` | where the files are written |
| `Seed:CreateDemoAccounts`, `Seed:DemoPassword` | the demo accounts |

## Tests

```bash
dotnet test FunSend.sln
```

With a coverage report, as CI runs it:

```bash
dotnet test FunSend.sln --collect:"XPlat Code Coverage" --settings tests/FunSend.Tests/coverlet.runsettings
```

The integration tests need a SQL Server; they use LocalDB by default, or the
connection string in `FUNSEND_TEST_CONNECTION`. They create their own database,
migrate it and drop it again. Without a reachable server they are skipped, so
`dotnet test` stays green on a machine that has none — except in CI, where
`FUNSEND_TEST_REQUIRE_SQLSERVER` turns that skip into a failure.

## Database changes

```bash
dotnet ef migrations add <Name> --project src/FunSend.Data --startup-project src/FunSend.Web
```

Keep `docs/database/schema.sql` in step with the model, since the
documentation refers to it.

## Licence

MIT, see [LICENSE](LICENSE).
