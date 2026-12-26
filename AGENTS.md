# AGENTS.md

For canonical technical documentation, read the [arc42 architecture documentation](docs/architecture/README.md) and its maintenance rules.

Instructions for AI agents working on FinanceManager.

**Read CLAUDE.md first** - CLAUDE.md contains the information usualy found in agents md.


- **Blazor work**: use the [installed Blazor skills and applicability notes](.agents/skills/README.md#blazor) for components, forms, auth, shared state, API calls, UI planning, and JS interop. This is an API-hosted WebAssembly client using MudBlazor and custom authentication; preserve those conventions over generic server/Auto/SSR examples.
- **New .NET 11 APIs**: use the repository skills for [process management](.agents/skills/process-api-net11/SKILL.md) and [System.Text.Json](.agents/skills/system-text-json-net11/SKILL.md) when relevant. Source and update details: [skill installation notes](.agents/skills/README.md).
- **Project conventions** (build, tests, architecture, branching, changelog): read [`CLAUDE.md`](./CLAUDE.md).
- **Using the running app** — above all the **develop-only auto test login** (`/DevelopLogin/{login}/{page}`)
  that signs you in as `guest` or `testuser` without the landing page or login form: read
  [`.claude/skills/finance-manager-usage/SKILL.md`](./.claude/skills/finance-manager-usage/SKILL.md).
  Never walk the landing page → login form → "Check out demo" sequence when testing.
- **Reaching and screenshotting a feature**: run `dotnet run scripts/Screenshot.cs -- <feature-id|route>... --base-url <app>`
  against a running API (`--list` prints the feature catalog, `docs/agents/features.json`); boot steps and gotchas are in [`.claude/skills/ui-testing/SKILL.md`](./.claude/skills/ui-testing/SKILL.md).

## Validation on a shared machine

- Coordinate one final run of each required check per unchanged worktree. Keep independent reviews separate, and share test summaries and log paths. After a quota pause, verify the revision, local edits, running commands and completed checks before restarting work.
- From `code/`, run `dotnet restore FinanceManager.slnx`, then `dotnet format FinanceManager.slnx --no-restore` before the final `dotnet build FinanceManager.slnx --no-restore`. Add `-m:1` to the build under contention. Stop if a step fails.
- Run the [test suites](docs/architecture/quality/testing.md#stack-and-commands) against that build. Use `--no-build` only for unchanged inputs and the same configuration. Rebuild after edits, branch switches or merges.
- Queue Docker integration runs across worktrees using the same daemon. For sibling T3 worktrees on macOS, run the following from `code/` so cooperating agents share one lock. Keep the lock file in place between runs.

```bash
UseInMemoryDatabase=true lockf -k ../../.integration-tests.lock dotnet test --project ./FinanceManager.Tests.Integration/FinanceManager.Tests.Integration.csproj --no-build
```

## Issue lifecycle after opening a PR

After creating or updating a pull request, revisit every linked issue and update its lifecycle label to match the current state. Keep `in progress` while an agent is actively implementing, validating, or remediating the change. Once the implementation is complete, validated, pushed, and no agent is actively working, replace `in progress` with `ready for merge`. After the PR is merged, close the issue when the merged change fully satisfies it.
