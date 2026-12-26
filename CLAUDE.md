# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## Repository Overview

FinanceManager is an online budgeting tool built with Blazor WebAssembly + ASP.NET Core. The Blazor WASM client is hosted and served by the API project as static files. All application source lives under `code/`. The [arc42 architecture documentation](./docs/architecture/README.md) is the canonical technical documentation; do not edit generated build output.

The solution file is `code/FinanceManager.slnx`. Target framework is `.NET 11`.

## Commit Messages

Always include the GitHub issue number being resolved in the commit message subject line using `#<number>` (e.g. `Fix bond UI display #174`).

## Branching Workflow

**Feature branches merge into `develop`, never directly into `main`.** When opening a PR for a feature branch, the base must be `develop`. Only `develop` is promoted to `main` (e.g., for releases). If asked to open a PR against `main` from a feature branch, push back and switch the base to `develop`.

**Always sync `develop` before starting new work.** Before implementing any new feature or bugfix that starts from `develop`, or before cutting a new branch off `develop`, run `git checkout develop && git pull origin develop` first. Starting from a stale local `develop` risks branching off outdated code, missing recent fixes, and creating avoidable merge conflicts later. If local `develop` has diverged from `origin/develop` (e.g., from a prior merge), resolve that before branching.

### Branch naming

Branch naming is **critical for the changelog to work**. Every changelog entry ends with `#<issue>` (see [`.claude/skills/changelog/SKILL.md`](./.claude/skills/changelog/SKILL.md)), and that number is sourced from the branch → commit → PR chain (and names the fragment file, `changelog/unreleased/<issue>-<slug>.md`). If the branch doesn't carry the issue number, the link breaks and the entry can't be written correctly.

**Format**: `<issue-number>-<kebab-issue-title>`

- `<issue-number>` — the GitHub issue number, no `#`, no `issue-` prefix.
- `<kebab-issue-title>` — the issue's title, lower-case, words joined by hyphens, punctuation stripped. Truncate at a word boundary if it would otherwise exceed ~60 characters total.
- No prefixes (`feature/`, `fix/`, `claude/`, your username, etc.) and no suffixes (`-v2`, `-wip`, random tokens).

**Examples**:

| Issue | Branch |
|---|---|
| #128 "Add investment paycheck estimator" | `128-add-investment-paycheck-estimator` |
| #174 "Improve bond UI display" | `174-improve-bond-ui-display` |
| #19 "Date range filter on account transactions" | `19-date-range-filter-on-account-transactions` |

**One issue per branch.** A branch must cover exactly one issue so the resulting commit, PR, and changelog entry all share a single `#<issue>` reference. If the work splits across multiple issues, split the branch.

**No issue? Don't open the branch yet** — create the GitHub issue first so the number exists. Tiny, non-user-visible chores (CI tweaks, dependency bumps, doc typos) that won't get a changelog entry are the only acceptable exception; in that case use a short kebab-case description (`fix-ci-dotnet-test-mtp`) and skip the changelog fragment.

## Pull Requests

**Before opening a pull request, always merge the latest `develop` into the feature branch first.** Fetch `develop` and merge it into the branch (`git fetch origin develop && git merge origin/develop`), resolve any conflicts, and re-run the build and tests on the merged result *before* creating the PR. This surfaces and fixes conflicts (and silent semantic overlaps that auto-merge cleanly but still collide) on the branch rather than in the PR, and keeps the diff reviewable against an up-to-date base. Never open a PR from a branch that is behind `develop`.

When opening a pull request that resolves a GitHub issue, the PR body must include a GitHub auto-close keyword referencing the issue (e.g. `closes #123`) so that merging the PR automatically closes the linked issue.

**Watch the PR with notifications, not polling.** When the host provides `subscribe_pr_activity`, call it in the same turn as PR creation: it only delivers events from then on. In T3 Code, use `watch_pull_request` when asked to monitor a PR or when your work still waits on its checks or reviews; push everything first, then let the watch wake you. Do not use sleep loops or repeated `gh pr checks` calls. A fully green run may send no event, so silence proves neither success nor failure: check the current head and its results before reporting success. Without any notification tool, report which checks are still pending.

## T-Shirt Size Estimation

Every issue (and the PR that resolves it) carries exactly one `size/*` label so the team — and agents picking up work — know the rough scope before opening the diff. Labels are defined in [`.github/labels.yml`](./.github/labels.yml) and synced to GitHub by the `sync-labels` workflow.

### Sizes

| Label | Effort | What it looks like |
|---|---|---|
| `size/XS` | < 1 hour | Typo, config tweak, one-line fix, doc edit. No new tests. |
| `size/S` | a few hours | One file or one component. Single layer (e.g. just a Razor component, or just one repository method). Light targeted tests. |
| `size/M` | 0.5–2 days | A few files across one or two layers (e.g. controller + service + a repo method). New or significantly updated unit tests. No new external dependency. |
| `size/L` | 2–5 days | Touches most layers of the stack (Domain → Infrastructure → Application → Api → Components), introduces a new abstraction, a new background service, or a new external provider. Needs both unit and integration tests. |
| `size/XL` | > 5 days | Large vertical slice, migration, or architectural change. **Stop and split** into smaller issues before estimating further — XL is a signal, not a target. |

### How agents should estimate

When triaging or creating an issue, pick a size by walking these checks in order — the **highest** matching tier wins:

1. **Surface area.** How many projects under `code/` need to change?
   - 1 project → XS/S
   - 2–3 projects → M
   - 4+ projects, or any change to Domain that ripples through Infrastructure + Application + Api + Components → L
2. **Layer crossings.** Does it cross the layered-monolith boundary (Razor → typed HttpClient → controller → service → repository)?
   - Stays in one layer → XS/S
   - Crosses one boundary → M
   - Crosses two or more boundaries (e.g. new endpoint that needs a new domain entity, EF migration, and a new component) → L
3. **Data layer impact.** Does it need an EF Core migration, a new entity, or a new repository?
   - No → keep current tier
   - Yes → at least M, bump to L if the migration is not trivial (renames, data backfill, new indexes on hot tables).
4. **External dependencies.** Does it add or change a third-party provider (Alpha Vantage, OpenRouter, GitHub Models, Ollama, currency provider)?
   - No → keep current tier
   - Adds a new provider or fallback path → at least L.
5. **Test footprint.** What does "done" require?
   - No new tests → XS
   - One or two unit tests → S
   - New unit tests across multiple files → M
   - New unit **and** integration tests, or new `WebApplicationFactory` overrides → L
6. **Risk / high-churn files.** Does it modify anything from the "High-Churn Files" list below, or `Program.cs`, or any `ServiceCollectionExtension.cs`?
   - Bump one tier up from whatever the previous checks produced (S → M, M → L).
7. **Uncertainty.** Are the requirements vague, or does the change require a design decision before coding?
   - If yes, do **not** estimate yet — ask a clarifying question on the issue first, then size.

If after walking these checks the result is XL, **do not start coding**. Comment on the issue proposing a split (typically: one issue per layer, or one per user-visible feature slice), and re-estimate the children.

### Applying the label

- When creating an issue: include the `size/*` label in the `labels` array.
- When picking up an existing issue with no size label: estimate using the rubric above and add the label as your first action, before opening a branch.
- One size label per issue/PR. If scope changes mid-flight, update the label rather than stacking new ones.

## Changelog

Every code change that has a user-visible effect must add a changelog fragment, `changelog/unreleased/<issue>-<slug>.md` (see [`changelog/README.md`](./changelog/README.md)). **Never edit `CHANGELOG.md` directly**: fragments accumulate until the developer asks an agent to compile them into a dated `YY.M.D` block. The rules — fragment format, section types, wording, and issue references — live in [`.claude/skills/changelog/SKILL.md`](./.claude/skills/changelog/SKILL.md). Validate with `dotnet run scripts/CompileChangelog.cs -- --check` and stage the fragment in the same commit as the code change. Pure refactors, test-only changes, CI tweaks, and dependency bumps without behavioural impact do not need a changelog entry.

## Agent Requirements

- **Install the .NET SDK before coding.** Any task that involves code changes requires the .NET 11 SDK to be installed first so that `dotnet build`, `dotnet format`, and `dotnet test` can run. If `dotnet --list-sdks` does not show an `11.*` SDK, install it before making changes — see "Installing the .NET SDK" below for the path that works in the cloud sandbox.
- **Run dotnet format after every feature or bugfix.** After implementing a feature or bugfix, run `dotnet format ./code/FinanceManager.slnx` from the repository root before final validation, then include any formatting changes in the same commit as the implementation.
- **Run unit tests after every change.** Every code change must end with `dotnet test --project ./code/FinanceManager.Tests.Unit/FinanceManager.Tests.Unit.csproj` passing (see "Running tests" below for the correct invocation). Do not commit, push, or report a task as complete until unit tests are green.
- **Render and screenshot any UI change on the guest account.** A green build is not proof the UI looks right. Whenever a change touches the Blazor UI (any `.razor`/`.razor.cs`/`.razor.css`, layouts, or styling), boot the app, log in via the built-in guest account, and screenshot the affected page on both a mobile and a desktop viewport before reporting the task complete. Follow [`.claude/skills/ui-testing/SKILL.md`](./.claude/skills/ui-testing/SKILL.md) for the exact steps and sandbox gotchas (blocked chart CDN, light-vs-dark theme, SPA navigation).
- **Send the screenshot of the changed feature.** Before reporting a task complete, if the work changed the UI in the current thread, run the app and send me the screenshot(s) of the feature that changed (use `SendUserFile`) so I can see the change — capture the affected page/component on both a mobile and a desktop viewport per the rule above. If the thread made **no** UI change, do not run the app for a screenshot and do not send one.

### Quick C# whitespace check while editing

For fast feedback on one file, run this from the repository root, with a path relative to `code/`:

```bash
dotnet format whitespace ./code --folder --include FinanceManager.Tests.Unit/Components/CardInfoAffordanceCoverageTests.cs --verify-no-changes --verbosity diagnostic
```

`Formatted 0 of 1 files` means the file passed; `0 of 0` means the path matched nothing, even though the command succeeds. Folder mode skips analyzers, so still run the full solution format before final validation.

### Installing the .NET SDK (cloud sandbox)

The Microsoft installer hosts (`dot.net`, `aka.ms`, `dotnetcli.azureedge.net`, `builds.dotnet.microsoft.com`) are **not** on the cloud sandbox's network allowlist, so `curl https://dot.net/v1/dotnet-install.sh | bash` fails with `Host not in allowlist`. Use a configured distribution feed that provides .NET 11 instead; do not assume the base Ubuntu feed already contains it:

```bash
sudo apt-get update
sudo apt-get install -y dotnet-sdk-11.0
dotnet --list-sdks   # should show 11.0.*
```

If the install fails with `404 Not Found` on `.deb` files, the apt index is stale — re-run `sudo apt-get update` and retry. PPA fetch errors (`deadsnakes`, `ondrej/php`) during `apt-get update` are unrelated and can be ignored.

### Running tests

The project's `code/global.json` opts into the new Microsoft.Testing.Platform runner (`xunit.v3.mtp-v2`). Two things together must be right or `dotnet test` falls back to the deprecated VSTest runner and fails:

1. **Run from inside `code/`** (or any subdirectory of it). `global.json` is discovered upward from the current directory; from the repo root it isn't visible, so the SDK uses the legacy runner and rejects `--project` with `MSBUILD : error MSB1001: Unknown switch ... --project`.
2. **Pass `--project`, not a bare path.** The bare `dotnet test ./path/to.csproj` form errors with *"Specifying a project for 'dotnet test' should be via '--project'"*.

```bash
cd code
dotnet test --project ./FinanceManager.Tests.Unit/FinanceManager.Tests.Unit.csproj
dotnet test --project ./FinanceManager.Tests.Integration/FinanceManager.Tests.Integration.csproj
```

If you see *"Testing with VSTest target is no longer supported by Microsoft.Testing.Platform on .NET 10 SDK"*, you're outside `code/` — `cd code` and retry.

### Reusing builds and results

A build or a passing check counts only for the code it ran on. Rebuild and rerun after you edit a file, switch branches, merge or change a build input, or when you are not sure the output is current. While nothing has changed, do not repeat it.

For the final run, work from `code/`, stop at the first failure and run the tests against that one Debug build:

```bash
dotnet restore FinanceManager.slnx
dotnet format FinanceManager.slnx --no-restore
dotnet build FinanceManager.slnx --no-restore
dotnet test --project ./FinanceManager.Tests.Unit/FinanceManager.Tests.Unit.csproj --no-build
```

To rerun one test class on a current build, call the xUnit runner directly. It takes `-class` (`dotnet test` takes `--filter-class`). Zero tests run means the name matched nothing. This does not replace the full unit suite.

```bash
dotnet FinanceManager.Tests.Unit/bin/Debug/net11.0/FinanceManager.Tests.Unit.dll -class FinanceManager.Tests.Unit.Domain.Entities.SavingsRateTests
```

### Sharing a machine

- Add `-m:1` to the build when other builds are competing for the machine.
- When handing off or stopping, note which checks passed, on which commit and local edits, and where the logs are. Keep independent reviews separate. Before resuming, check that these still match and that no earlier command is still running.
- Run integration tests from one worktree at a time, because they share one Docker daemon. On macOS, sibling T3 worktrees share this lock (run from `code/`, keep the lock file):

  ```bash
  UseInMemoryDatabase=true lockf -k ../../.integration-tests.lock dotnet test --project ./FinanceManager.Tests.Integration/FinanceManager.Tests.Integration.csproj --no-build
  ```

  `lockf` is not available on Windows. There, and in other worktree layouts, check that no other integration run is active first.

## Build and Validation

```bash
# Restore, build, format-check (from repo root is fine)
dotnet restore ./code
dotnet build ./code/FinanceManager.slnx
dotnet format ./code --verify-no-changes --verbosity diagnostic

# Tests must be run from inside code/ (see "Running tests" above)
cd code

# Run all tests
dotnet test --solution ./FinanceManager.slnx

# Run only unit tests
dotnet test --project ./FinanceManager.Tests.Unit/FinanceManager.Tests.Unit.csproj

# Run only integration tests (requires UseInMemoryDatabase=true env var in CI)
dotnet test --project ./FinanceManager.Tests.Integration/FinanceManager.Tests.Integration.csproj

# Run a single test project with coverage
dotnet test --project ./FinanceManager.Tests.Unit/FinanceManager.Tests.Unit.csproj --collect:"XPlat Code Coverage"
```

**Build is strict**: warnings are treated as errors (`Directory.Build.props`). Always run `dotnet build` before committing.

## EF Core Migrations

```bash
dotnet tool install dotnet-ef -g
dotnet ef migrations add <MigrationName> -s code/FinanceManager.Api/FinanceManager.Api.csproj
dotnet ef database update -s code/FinanceManager.Api/FinanceManager.Api.csproj
```

## Architecture

The canonical architecture documentation is the multi-file [arc42 set](./docs/architecture/README.md). Read [building blocks](./docs/architecture/05-building-block-view.md) and [crosscutting concepts](./docs/architecture/08-crosscutting-concepts.md) before changing architectural contracts; follow its [maintenance rules](./docs/architecture/maintenance.md) in the same change.

The system is a layered modular monolith with a Blazor WASM browser client and one ASP.NET Core host. Domain must never reference ASP.NET or EF Core. Browser components reach the host through typed HTTP clients and must never access the database. Actual project dependencies and historical namespace exceptions are documented in section 5.

Cards and transaction lists paint last-rendered snapshots and always attempt a refresh via `ISnapshotRefreshCoordinator`; the separate `LocalStorageStateCacheService` can skip a request during its validity window. Read the [UI snapshot guide](./docs/architecture/concepts/ui-snapshots.md) before adding either.

The database provider is selected in infrastructure registration; PostgreSQL is provisioned locally by Aspire and SQL Server is also supported. See [deployment](./docs/architecture/07-deployment-view.md) for configuration precedence and [testing](./docs/architecture/quality/testing.md) for provider/isolation limitations. AI fallback order is configured through provider/model/fallback records rather than a fixed chain.

## C# Conventions

- **Primary constructors** are preferred for classes, records, and structs. For records, use positional syntax: `public record Person(string Name, int Age);`. For classes/structs, map primary constructor parameters to readonly auto-properties — do not add separate private backing fields.
- If a primary constructor cannot be used (complex init, serialization constraints), add a one-line comment explaining why.
- Use **collection expressions** (`[]`, `["a"]`) when the language version allows.
- For null-checking-and-unwrapping a nullable value, prefer the **explicit type pattern** `x is DateTime value` over the empty property pattern `x is { } value`. The explicit form names the type and reads more clearly.
- Latest C# features allowed by the configured `LangVersion` are fair game.
- Private/internal fields: `_camelCase`. Interfaces: `IPascalCase`. Files and types: `PascalCase`.
- Namespaces must match folder paths (`dotnet_style_namespace_match_folder = true` in `.editorconfig`).
- **One top-level type per file**, and the file is named after that type. Do not co-locate a supporting type (a result record, enum, DTO, etc.) in another type's file — e.g. a `FooResult` record belongs in `FooResult.cs`, not alongside `IFoo` in `IFoo.cs`. Nested/private helper types declared *inside* another type are exempt.

## Razor / DI Injection

In any `.razor` component that has an `@code { }` block or a `.razor.cs` code-behind, use `[Inject]` properties — not `@inject` directives in markup.

```razor
@code {
    [Inject] public ISnackbar Snackbar { get; set; } = default!;
    [Inject] public ILogger<MyComponent> Logger { get; set; } = default!;
}
```

## Testing Conventions

- Tests live in dedicated projects, not co-located with source.
- Unit tests: use `Moq` for mocking; instantiate controllers/services directly.
- Integration tests: use `WebApplicationFactory` + in-memory EF Core; override DI registrations in `FinanceManagerApiTestApp.cs`; generate JWTs for auth; clear auth headers between tests.
- Test class naming: `*Tests.cs`, grouped by layer (e.g., `Api/Controllers/StockPriceControllerTests.cs`).

## High-Churn Files

These files change frequently — make targeted edits and test carefully around them:

- `code/FinanceManager.Application/ServiceCollectionExtension.cs`
- `code/FinanceManager.Infrastructure/ServiceCollectionExtension.cs`
- `code/FinanceManager.Api/Program.cs`
- `code/FinanceManager.Api/Controllers/StockPriceController.cs`
- `code/FinanceManager.Components/Features/Dashboard/Components/Pages/AssetsPage.razor(.cs)`

## Environment Variables

| Variable | Purpose |
|----------|---------|
| `FINANCE_MANAGER_DB_KEY` | Database connection fallback key |
| `OTEL_EXPORTER_OTLP_ENDPOINT` | Optional OpenTelemetry OTLP export |
| `UseInMemoryDatabase` | Set to `true` to use in-memory DB (integration tests / CI) |

External provider secrets (Alpha Vantage API key, OpenRouter key, GitHub Models token) are configured as empty slots in `appsettings.json` and should be supplied via User Secrets or environment variables — never committed.
