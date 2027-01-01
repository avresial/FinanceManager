

<p align="center">
  <a href="https://github.com/avresial/FinanceManager/stargazers"><img src="https://img.shields.io/github/stars/avresial/FinanceManager" alt="GitHub stars"/></a>
  <a href="https://github.com/avresial/FinanceManager/issues"><img src="https://img.shields.io/github/issues/avresial/FinanceManager" alt="GitHub issues"/></a>
  <img src="https://img.shields.io/badge/.NET-11-512BD4" alt=".NET 11"/>
  <img src="https://img.shields.io/badge/Blazor-WASM-blue" alt="Blazor WASM"/>
  <a href="https://financemanager.mikikarkowski.dev/login"><img src="https://img.shields.io/badge/Live%20App-online-brightgreen" alt="Live App"/></a>
</p>

# FinanceManager

**FinanceManager** is an open-source personal finance tracker built with Blazor WebAssembly and ASP.NET Core. It brings cash, loans, stocks, ETFs and bonds together in one place, with dashboards, portfolio analytics, cash flow forecasting, AI-generated insights and live market data.

> **[Live App](https://financemanager.mikikarkowski.dev/login)** — use **Try the demo** to explore a pre-filled guest account without signing up.

---

## Screenshots

### Dashboard
Net worth, cash flow, what you keep of your salary, cash flow forecast, distributions, AI insights, alerts, subscriptions and recent activity on one customizable page.

![Dashboard with net worth, cash flow, what you keep and distribution cards](ReadmeElements/Imgs/Dashboard.png)

### Assets
Portfolio analytics for everything you own: value over time, distribution, investments value against cost basis and a benchmark, holdings, dividend income, what each investment earned, investment paycheck, diversification and ETF fee drag.

![Assets page with investments value, holdings, dividend income and what you earned cards](ReadmeElements/Imgs/Assets.png)

### Transactions
Every cash, bond and investment entry in one list grouped by day, with text search, date range and kind and currency filters. Add a transaction or import a CSV statement from the same page.

![Transactions page listing cash, bond and investment entries grouped by day](ReadmeElements/Imgs/Transactions.png)

### Cash flow forecast
Says whether your cash lasts for the next 30, 60 or 90 days, when it is lowest and which income comes next, from recurring income and payments.

![Cash flow forecast with the answer, a step chart of the balance and one row per recurring payment](ReadmeElements/Imgs/CashFlowForecast.png)

---

## Features

### Dashboard
A customizable grid of cards for the selected date range:

- **Net worth, closing balance and net cash flow** — time series charts with change against the start of the range
- **What you keep** — your salary split into spent, invested and left, for this month and the last 12 months
- **Cash flow forecast** — upcoming balance with 30/60/90-day totals
- **Money by label and expense distribution** — where income comes from and where spending goes
- **Assets and liabilities distribution** — by type or by currency, bond or instrument
- **Insights (AI)** — a carousel of generated observations about your finances
- **Alerts, subscriptions and transaction log** — what needs attention and what happened recently

Every card has an info tooltip that explains what it shows.

### Transactions
Every entry belongs to you. Cash balances pool by currency, bonds by bond definition, and investment holdings by listing.

| Kind | What it tracks |
|---|---|
| **Cash** | Everyday money: salary, bills, spending and loan repayments, in the currency of each entry |
| **Investment** | Stocks and ETFs, with buy/sell trades, live prices, holdings and manually recorded dividends |
| **Bond** | Fixed-income securities, including inflation-linked bonds |

New users start from a welcome page that offers to add a first transaction or import a CSV statement.

### Assets and liabilities
- **What you earned** — the gain or loss of each investment and bond, split into prices and interest, exchange rates and trading fees, with the return for the chosen dates
- **Investment paycheck, monthly investing and investment rate** — what the portfolio could pay you monthly, how much you invested after sales and what share of your salary that was
- **Asset diversification** — a 0–100 score across asset classes and holdings
- **ETF fee drag** — annual expense-ratio cost projected over 10, 20 and 30 years
- **Liabilities** — debt over time and by currency

### Money management
- **Transactions** — all cash, bond and investment entries with search and filters
- **Subscriptions** — detected recurring charges with monthly and annual cost; flag them for review, mute them or mark them as cancelled
- **Cash flow forecast** — whether the balance stays above zero, its lowest days, and when each recurring payment is due
- **Alerts and watchlists** — notify on balances, category or merchant spending, large transactions and subscription price changes
- **Automation** — ordered rules that label and normalize new, imported or existing transactions, with a before/after test

### Data management
- **CSV import and export** — map custom CSV headers and resolve import conflicts
- **Shared instrument catalogue** — search existing and external instruments when adding a trade, and add new ones to the catalogue

### Market data
- Stock and ETF prices from **Alpha Vantage** and **Twelve Data**, with instrument metadata from **EODHD** and **OpenFIGI**
- Currency exchange rates from **NBP**, the **ECB** and Alpha Vantage
- Prices are cached in the database to keep external API calls low

### AI
- **Insights** — model-generated observations based on your transactions
- **Automatic labelling** — suggests labels for cash transactions
- **MCP integration** — connect ChatGPT, Claude and other MCP clients through OAuth, without copying an API key or password
- Configurable providers and fallback order: **OpenRouter**, **GitHub Models**, **Ollama** and **LM Studio**

### Users and administration
- JWT authentication with registration, login and password recovery, plus a guest demo account
- Settings for profile, preferred currency, investment benchmark, password and plan; gift codes unlock plan upgrades
- Admin panel for users, labels, instruments, bonds, prices, AI providers, service keys, gift codes and application logs

---

## Tech Stack

| Layer | Technology |
|---|---|
| Frontend | Blazor WebAssembly, MudBlazor, ApexCharts (Blazor-ApexCharts) |
| Backend | ASP.NET Core 10, SignalR, Entity Framework Core, OpenIddict (MCP OAuth) |
| Database | PostgreSQL (SQL Server also supported) |
| AI / LLM | OpenRouter, GitHub Models, Ollama, LM Studio; Model Context Protocol server |
| Market data | Alpha Vantage, Twelve Data, EODHD, OpenFIGI, NBP, ECB |
| Observability | OpenTelemetry (OTLP export) |
| Local orchestration | .NET Aspire |
| Testing | xUnit v3, Moq, bUnit, WebApplicationFactory, ArchUnitNET |

The solution follows a **layered modular monolith** architecture. Read the [arc42 architecture documentation](docs/architecture/README.md) for system context, project boundaries, runtime flows, deployment, decisions, quality requirements, risks and terminology. Detailed operational guides and historical audits are indexed there.

---

## Getting Started

### Prerequisites
- [.NET 11 SDK](https://dotnet.microsoft.com/download)
- PostgreSQL **or** SQL Server
- (Optional) Docker, for running PostgreSQL through .NET Aspire

### Run with Aspire (recommended)
```bash
dotnet run --project code/AppHost
```
This starts a PostgreSQL container and the API automatically (requires Docker).

### Run manually
```bash
# Restore and build
dotnet restore ./code
dotnet build ./code/FinanceManager.slnx

# Apply database migrations
dotnet ef database update -s code/FinanceManager.Api/FinanceManager.Api.csproj

# Start the API (also serves the Blazor WASM client)
dotnet run --project code/FinanceManager.Api
```

Then open the application URL printed by `dotnet run` (the HTTPS launch profile uses `https://localhost:5001`).

For production backup, restore, and rollback steps on Supabase, see [database recovery runbook](docs/architecture/operations/database-recovery.md).

### Run tests
Run from inside the `code/` directory so the test runner can locate `global.json`, and use `--project` as required by the Microsoft Testing Platform. Build once for all three suites; after an edit, build again.

```bash
cd code
dotnet build FinanceManager.slnx
dotnet test --project ./FinanceManager.Tests.Unit/FinanceManager.Tests.Unit.csproj --no-build
# Integration tests use an in-memory database in the test host
UseInMemoryDatabase=true dotnet test --project ./FinanceManager.Tests.Integration/FinanceManager.Tests.Integration.csproj --no-build
dotnet test --project ./FinanceManager.Tests.Architecture/FinanceManager.Tests.Architecture.csproj --no-build
```

### External API keys (optional)
Supply these via environment variables or .NET User Secrets — never commit them. Admins can also set them at runtime under **Admin → Service keys** and **Admin → AI providers**.

| Variable | Service |
|---|---|
| `StockApi__ApiKey` | Alpha Vantage stock prices and exchange rates |
| `TwelveData__ApiKey` | Twelve Data stock prices |
| `Eodhd__ApiKey` | EODHD instrument data |
| `OpenFigi__ApiKey` | OpenFIGI instrument identifiers |
| `OpenRouter__ApiKey` | OpenRouter LLM |
| `GitHubModels__ApiKey` | GitHub Models LLM |

---

## Author

- **[avresial](https://github.com/avresial)**
