# Testing and verification

[Architecture index](../README.md) · [10. Quality requirements](../10-quality-requirements.md)

## Stack and commands

Tests use xUnit v3 with Microsoft.Testing.Platform, xUnit assertions, Moq, WebApplicationFactory and EF Core providers. Package pins and coverage tooling are in [Directory.Packages.props](../../../code/Directory.Packages.props) and the test project files.

Run from **inside `code/`**, because [global.json](../../../code/global.json) selects Microsoft.Testing.Platform. Use `--project`; a bare project path invokes the wrong interface on this SDK.

```bash
cd code
dotnet build FinanceManager.slnx
dotnet test --project ./FinanceManager.Tests.Unit/FinanceManager.Tests.Unit.csproj --no-build
dotnet test --project ./FinanceManager.Tests.Integration/FinanceManager.Tests.Integration.csproj --no-build
dotnet test --project ./FinanceManager.Tests.Architecture/FinanceManager.Tests.Architecture.csproj --no-build
```

To run all suites together, use `dotnet test --solution FinanceManager.slnx --no-build`. [CLAUDE.md](../../../CLAUDE.md#reusing-builds-and-results) says when a build can be reused and how to share a machine.

CI runs integration tests with `UseInMemoryDatabase=true`, split by test class into three jobs on separate machines (see [ci.yml](../../../.github/workflows/ci.yml)); locally the commands above run them in one process. For local POSIX shells, prefix the integration command with that assignment; in PowerShell set `$env:UseInMemoryDatabase = 'true'` first. Locale-sensitive checks can use `LANG=en_US.UTF-8` and `LC_ALL=en_US.UTF-8` on POSIX systems. No consolidated current coverage report or enforced minimum percentage is documented; do not interpret installed coverlet packages as a measured coverage result. Runner-specific coverage switches must be verified against the selected Microsoft.Testing.Platform version rather than copying legacy VSTest `--collect` commands.

## Scope and layout

| Scope | Targets and evidence | Limits |
| --- | --- | --- |
| Unit | Controllers, domain calculations, application services, browser services and source contracts in [unit tests](../../../code/FinanceManager.Tests.Unit) | Mocks/direct construction do not prove full hosted behavior |
| API integration | Real middleware, authentication and endpoint composition through [FinanceManagerApiTestApp](../../../code/FinanceManager.Tests.Integration/FinanceManagerApiTestApp.cs) | Most host scenarios use EF InMemory, which does not model relational translation or transactions |
| Relational integration | [SQLite owner-entry tests](../../../code/FinanceManager.Tests.Integration/Repositories/SqliteOwnerEntryRepositoryTests.cs) and provider-specific tests under [integration tests](../../../code/FinanceManager.Tests.Integration) | SQLite cannot establish PostgreSQL/SQL Server parity; PostgreSQL and SQL Server cases need Docker and are skipped without it. They share [one container per provider](../../../code/FinanceManager.Tests.Integration/Repositories/SharedDatabaseServers.cs) for the run, with a database of their own per test |
| Architecture | [LayerDependencyTests](../../../code/FinanceManager.Tests.Architecture/LayerDependencyTests.cs), [ControllerCoverageTests](../../../code/FinanceManager.Tests.Architecture/ControllerCoverageTests.cs) and [FeatureCatalogTests](../../../code/FinanceManager.Tests.Architecture/FeatureCatalogTests.cs) | Assembly constraints, controller-test naming and catalog coverage checks do not prove every feature boundary or security property |
| Browser/manual | [UI testing instructions](../../../.claude/skills/ui-testing/SKILL.md), [usage instructions](../../../.claude/skills/finance-manager-usage/SKILL.md), [agent navigation tooling](#agent-navigation-tooling), [accessibility audit](../audits/accessibility-audit.md) | No complete automated browser E2E suite or accessibility conformance result is established; screenshots still need a human or vision-model review |
| Performance | [Benchmark harness](benchmarks.md) validates responses before measuring server work | Excludes network/TLS, real production DB behavior and concurrent browser workloads |

Tests are not co-located with production code. Files end in `Tests.cs`; feature/layer folders carry the test responsibility. Shared host/controller setup is in [ControllerTests](../../../code/FinanceManager.Tests.Integration/Shared/ControllerTests.cs), [TestDatabase](../../../code/FinanceManager.Tests.Integration/TestDatabase.cs), and [OptionsProvider](../../../code/FinanceManager.Tests.Integration/OptionsProvider.cs).

## Agent navigation tooling

Testing agents, including small local models, reach a feature and screenshot it without writing a browser driver:

| Piece | Contract |
| --- | --- |
| [Screenshot command](../../../scripts/Screenshot.cs) | `dotnet run scripts/Screenshot.cs -- <feature-id\|route>... --base-url <app>` signs in once through the develop-only auto test login, navigates inside the SPA with `Blazor.navigateTo` and prints the PNG paths. It needs a running API in a development-like environment. |
| [Feature catalog](../../agents/features.json) | Feature id, route, description and optional ready selector or click steps. Pages that only redirect (such as `/Investments` and the old account URLs) are listed as excluded. [FeatureCatalogTests](../../../code/FinanceManager.Tests.Architecture/FeatureCatalogTests.cs) require every `@page` template to be listed or explicitly excluded. |
| Page readiness signal | [PageActivityHandler](../../../code/FinanceManager.Components/Shared/Services/PageActivityHandler.cs) counts in-flight requests of the app `HttpClient` in [PageActivityTracker](../../../code/FinanceManager.Components/Shared/Services/PageActivityTracker.cs); [PageReadinessSignal](../../../code/FinanceManager.Components/Shared/Components/PageReadinessSignal.razor) sets `<html data-fm-ready="true">` after a short quiet period and removes it on navigation. It signals "no API request in flight", not that every component has finished rendering or that the data is correct. |
| URL-addressable state | `Admin/Users?user=7` opens the card of that user; it follows every change, so Back closes the card. `Admin/Bonds?bond=7` does the same for a bond, and `?bond=new` opens the form for a new one. `Transactions?dialog=add-entry` opens the add-transaction dialog; `Transactions?search=&range=&direction=&label=` pre-fills the Transactions page filters (`label` repeats for several labels). The `Transactions` keys are one-way: the URL sets the initial state and is not updated afterwards. |

The [issue #1010 benchmark](https://github.com/avresial/FinanceManager/issues/1010) drove a small local model (Ornith via OpenCode) through the same five-screen task after each step. Agents follow the most concrete recipe in a skill, so the UI testing skill makes the command step 3 and keeps a hand-written driver as an appendix. A local MCP server wrapping the command was also tried and removed: it did not beat the plain command.

## Isolation and failure modes

`FinanceManagerApiTestApp` forces an isolated InMemory host by default. Individual tests can replace registrations for their required providers. It removes DatabaseInitializer, LabelSetterStartupService, LabelSetterBackgroundService, LogEntryPersistenceBackgroundService and LogRetentionBackgroundService to avoid background database races with singleton test contexts. Tests that exercise background labelling can explicitly re-register its worker through the factory's service callback. To keep host starts cheap, all hosts of a run share one pair of OAuth keys and one InMemory root (database names stay unique), and serve a stand-in `index.html` instead of the client's files; a test that needs the real files sets `ServeClientFiles`. Rate limiting and startup backfill are disabled by default; specific tests re-enable them. Host filtering permits localhost. Configuration reload watchers are disabled to prevent Linux inotify exhaustion during repeated host creation. Controller helpers clear authentication headers between scenarios; tests must not share mutable identities accidentally.

A green InMemory scenario is insufficient evidence for SQL translation, precision, index behavior, provider migrations, or explicit transactions. Run the relevant relational fixture when those semantics change. Architecture tests load assemblies using marker types: the [architecture model](../../../code/FinanceManager.Tests.Architecture/FinanceManagerArchitecture.cs) deliberately uses assemblies rather than namespaces because some legacy namespaces do not match their physical project.

## Quality interpretation

[Section 10](../10-quality-requirements.md) maps quality scenarios to existing test evidence and gaps. [Section 11](../11-risks-and-technical-debt.md) tracks unresolved verification debt. Test counts and passing status belong to a specific run and revision; this guide does not claim the current suite passed merely because tests exist.

### Live migration tests

[The owner-key test](../../../code/FinanceManager.Tests.Integration/Repositories/EnforceTransactionOwnerKeysLiveTests.cs) and [the account-removal test](../../../code/FinanceManager.Tests.Integration/Repositories/DropFinancialAccountsLiveTests.cs) run released migrations on a real server. Each case is skipped until its variable holds a connection string: `FM_VALUE_POSTGRESQL_CONNECTION` or `FM_VALUE_SQLSERVER_CONNECTION`. The login must be allowed to create databases: every case creates its own `fm_contract_…` database and deletes it afterwards. CI sets neither variable, so run both after changing these migrations or the tables they fill.

For example, with two disposable containers and a password of your choice in `SA_PASSWORD`, from `code/` in Bash or Zsh:

```bash
docker run -d --rm --name fm-live-pg -e POSTGRES_HOST_AUTH_METHOD=trust -p 127.0.0.1:55432:5432 postgres:17
docker run -d --rm --name fm-live-mssql -e ACCEPT_EULA=Y -e "MSSQL_SA_PASSWORD=$SA_PASSWORD" -p 127.0.0.1:51433:1433 mcr.microsoft.com/mssql/server:2022-latest
export FM_VALUE_POSTGRESQL_CONNECTION="Host=127.0.0.1;Port=55432;Username=postgres"
export FM_VALUE_SQLSERVER_CONNECTION="Server=127.0.0.1,51433;User Id=sa;Password=$SA_PASSWORD;TrustServerCertificate=True"
dotnet test --project ./FinanceManager.Tests.Integration/FinanceManager.Tests.Integration.csproj --filter-class "*DropFinancialAccountsLiveTests" "*EnforceTransactionOwnerKeysLiveTests"
docker rm --force fm-live-pg fm-live-mssql
```

SQL Server can need half a minute before it accepts logins.

### Owner transaction queries

[Search tests](../../../code/FinanceManager.Tests.Integration/Repositories/TransactionLogSearchTests.cs) exercise literal text matching, label filtering and label-name search, ownership, dates and cursor predicates on InMemory, SQLite and disposable PostgreSQL and SQL Server databases. Set `FM_SEARCH_POSTGRESQL_CONNECTION` and `FM_SEARCH_SQLSERVER_CONNECTION` to opt in to the server-provider cases. [Migration script tests](../../../code/FinanceManager.Tests.Unit/Api/Migrations/AddOwnerTransactionHistoryIndexesMigrationTests.cs) check both providers’ index DDL and the orphan cleanup predicate.

For #1128, a synthetic dataset with 100,000 cash and 100,000 bond entries for one owner exercised the first 26 IDs and a continuation near entry 36,000. PostgreSQL 17 used backward index-only scans of the owner/date/ID indexes (0.020–0.030 ms execution time on the local fixture). SQL Server 2022 selected backward index seeks for the same key queries. This measurement covers ID/timestamp selection only. The typed endpoint also projects metadata and loads labels.
