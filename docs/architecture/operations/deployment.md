# Deployment

[Architecture index](../README.md) · [Owning arc42 section](../07-deployment-view.md)

Commands in this guide run from the repository root unless an explicit `cd` is shown.

The CI workflow ([ci.yml](../../../.github/workflows/ci.yml)) auto-deploys to two Azure Web Apps:

| Branch    | Azure Web App           | GitHub Environment | Publish-profile secret              |
|-----------|-------------------------|--------------------|-------------------------------------|
| `main`    | `FinanceManagerApi`     | `production`       | `AZURE_WEBAPP_PUBLISH_PROFILE`      |
| `develop` | `FinanceManagerApi-dev` | `development`      | `AZURE_WEBAPP_PUBLISH_PROFILE_DEV`  |

A merge to `develop` starts build, unit tests, code-quality, security-scan, integration tests, architecture tests and publish at the same time. Deploying to the dev app starts only after publish and all checks succeed. The same chain runs for `main` and deploys to prod. Pull requests run build/tests only and never deploy.

Each environment runs one deploy at a time. Inside the lock, [CheckDeployment.cs](../../../scripts/CheckDeployment.cs) checks Actions history for push runs of descendant commits on the same branch. If a newer run reached EF migrations, even if its upload failed, the older job reports a notice and skips migration, download and upload. Queued jobs and failed checks alone do not block deployment. Missing branch ancestry or API errors stop deployment.

Retry the same revision if needed. For a deliberate rollback, push a **revert commit** through the usual review process and check schema compatibility first. Do not rerun an old workflow to roll back. The guard relies on retained Actions job history and the workflow and migration step names.

## One-time setup for the develop environment

1. **Create the Azure Web App** (Free F1 tier):
   - Name: `FinanceManagerApi-dev`
   - Runtime: .NET 11 (same as prod)
   - Same region/resource group as prod is fine.
2. **Download the publish profile** from the Azure portal (Web App → *Get publish profile*).
3. **Add it as a GitHub repository secret** named `AZURE_WEBAPP_PUBLISH_PROFILE_DEV` (paste the full XML).
4. **Create the GitHub environment** `development` (Settings → Environments → New environment). No protection rules needed — the goal is automatic deployment on merge.
5. **Configure dev app settings** in the Azure portal so the dev app does not share state with prod:
   - Point `FINANCE_MANAGER_DB_KEY` (or the equivalent connection string) at a separate dev database.
   - Set any other env-specific settings (API keys, AI provider config) as needed.
   - `ASPNETCORE_ENVIRONMENT` can be left as `Production`; the artifact is the same as prod and `appsettings.Development.json` is dev-machine config, not for this environment.

After step 3 is done, the next merge into `develop` will deploy automatically. Validate at `https://FinanceManagerApi-dev.azurewebsites.net`.

## MCP OAuth production configuration

The MCP endpoint is disabled unless `McpOAuth:Enabled` is `true`. Production and hosted development environments must use their public HTTPS origin consistently; internal App Service or container URLs must not appear in OAuth metadata.

Configure these settings through the platform secret/configuration store (Azure App Settings use `__` in place of `:`):

| Setting | Production requirement |
|---------|------------------------|
| `McpOAuth__Enabled` | `true` to publish `/mcp`, OAuth endpoints, and discovery metadata. |
| `McpOAuth__Issuer` | Public HTTPS origin with trailing slash, for example `https://finance.example.com/`. |
| `McpOAuth__Resource` | Exact public MCP URL, normally the issuer origin plus `/mcp`. |
| `McpOAuth__LoginUrl` | Public HTTPS Blazor login URL. |
| `McpOAuth__Clients__0__ClientId` | Public client identifier advertised to the MCP client. It is not a secret. |
| `McpOAuth__Clients__0__DisplayName` | Non-empty name from the client registration. The consent page displays it as length-limited text next to the validated callback host. |
| `McpOAuth__Clients__0__RedirectUris__0` | Exact redirect URI registered by ChatGPT, Claude, or another client. Add array entries for every supported URI; matching is strict. |
| `McpOAuth__Clients__0__RequirePkce` | `true` unless that specific client is known not to support PKCE. Do not disable PKCE globally. |
| `McpOAuth__SigningCertificatePath` / `McpOAuth__EncryptionCertificatePath` | Absolute paths to persistent PKCS#12 (`.pfx`) files mounted outside the application content directory. |
| `McpOAuth__SigningCertificatePassword` / `McpOAuth__EncryptionCertificatePassword` | Passwords supplied only through the secret store. |

Use separate MCP client entries when clients require different redirect URIs or PKCE behavior. On startup Finance Manager reconciles configured client redirect URIs, permissions, and PKCE requirements with OpenIddict, removing stale configuration. A removed redirect URI therefore stops working after the next successful startup.

### Reverse proxy and discovery URLs

The TLS-terminating proxy must forward the original scheme and client address. Set `ReverseProxy__KnownProxies` or `ReverseProxy__KnownNetworks` to only the actual proxy IPs/CIDR ranges; the application refuses to start outside Development when neither is configured. Never trust forwarded headers from arbitrary sources.

After deployment, verify all returned URLs use the public HTTPS origin:

- `/.well-known/openid-configuration`
- `/.well-known/oauth-authorization-server`
- `/.well-known/oauth-protected-resource/mcp`
- `/.well-known/mcp.json`
- `/connect/mcp`

Pending consent requests are held by the serving instance for up to five minutes. Keep browser requests on that instance if deploying multiple replicas. If the instance restarts or changes mid-flow, restart the connection in the client. A browser with the previous service worker may need to accept the app update or close every FinanceManager tab before retrying.

Also complete one authorization-code flow through the real proxy and confirm that an unauthenticated `/mcp` request returns `401` with resource-metadata discovery. Do not put access tokens or authorization codes in command lines, logs, screenshots, or support tickets.

### Signing and encryption key lifecycle

Development certificates are used only in the local Development environment. Test uses ephemeral keys. Every other environment fails startup unless persistent signing and encryption certificates are configured; production never writes development certificates to the host certificate store.

Store the `.pfx` files in a managed secret/certificate service or a read-only protected mount. Restrict file and secret access to the application identity, back up the certificates according to the service recovery policy, and monitor their expiry dates.

The current configuration supports one active signing certificate and one active encryption certificate, so rotation is deliberately disruptive rather than seamless. Use this runbook:

1. Generate new signing and encryption certificates and stage their `.pfx` files and passwords without replacing the active files.
2. Schedule a reconnect window. Stop or drain all application instances so two different key sets cannot issue tokens concurrently.
3. From a one-off process with the current deployed configuration and database access, run `dotnet FinanceManager.Api.dll --revoke-mcp-client <client-id>`. The command revokes that client's authorizations and tokens through OpenIddict, prints only counts, and exits. A missing client returns exit code `3`; invalid arguments return `2`. Existing SPA JWT and refresh-token records are separate and are not touched.
4. Atomically change all four certificate path/password settings to the new pair, then restart every instance.
5. Verify discovery, complete a new OAuth connection, refresh it once, and call `who_am_i` before restoring traffic.
6. Retain the old certificates only for the audited recovery period, then destroy them through the secret store. Never commit either certificate or password to the repository.

Because old encrypted refresh tokens cannot be used after the key change, connected MCP clients must authorize again. Normal Finance Manager logout ends the browser/SPA session but does not revoke an independent MCP grant; users can end individual grants under User settings → Connected apps, while operators revoke compromised MCP grants in the OpenIddict store.

## Health probes

The API exposes three health endpoints (mapped in every environment, including production):

| Endpoint         | Purpose   | Auth          | Body                          | Use it for |
|------------------|-----------|---------------|-------------------------------|------------|
| `/alive`         | Liveness  | Anonymous     | `Healthy` / `Unhealthy` (text)| "Is the process responsive?" Checks nothing external, so a dependency outage never trips it. A failure means *restart the instance*. |
| `/health`        | Readiness | Anonymous     | `Healthy` / `Unhealthy` (text)| "Can this instance serve traffic?" Runs all checks, including database connectivity. A failure means *stop routing traffic here* (don't restart). |
| `/health/detail` | Diagnostics | **JWT required** | Per-check JSON breakdown    | Operator/dashboard view: name, status, description, duration, tags, and error per check. Returns `401` to anonymous callers so internal topology is never exposed publicly. |

Liveness and readiness return only the aggregate status word (no per-check detail), so they leak nothing to anonymous probes. `Healthy`/`Degraded` map to HTTP `200`, `Unhealthy` to `503`.

**Configuring the deploy target (Azure Web App):** set the health-check path under *Monitoring → Health check* to `/health` (readiness). Azure restarts instances that fail it. If you later run behind an orchestrator that distinguishes the two, point the liveness probe at `/alive` and the readiness probe at `/health`.

## Free-tier notes

- F1 free tier sleeps after ~20 min of inactivity; the first request after sleep is slow. Acceptable for a validation environment.
- F1 quota is 60 CPU-min/day per app and 10 free apps per region per subscription — well within range for prod + dev.
- F1 does not support deployment slots, so per-PR preview environments aren't possible without upgrading. That's why we deploy on merge to `develop` instead (per the decision on issue #189).

## Feature-branch preview environments (not implemented)

Researched and intentionally skipped — see issue #189 discussion. Re-evaluate if/when the App Service plan moves to Standard or above (deployment slots) or if frontend previews via Azure Static Web Apps become worthwhile.

Before deploying framework-dependent .NET 11 artifacts, configure both App Services with a supported .NET 11 runtime. The repository does not provision or verify that live setting. Keep migration tooling on `dotnet-ef` 10.x while EF Core/providers remain on 10.x. CI installs it with `--allow-roll-forward` so the tool can run on the installed .NET 11 runtime.

## Password reset email

Set the following Azure App Service application settings and restart the app. Locally, use equivalent
configuration keys with `:` in place of `__` and use User Secrets for the SMTP password.

| App setting | Value |
| --- | --- |
| `PasswordReset__PublicBaseUrl` | Public HTTPS base URL for FinanceManager. Include the deployment base path if needed. |
| `PasswordReset__SenderAddress` | Sender mailbox authorized by the SMTP provider. |
| `PasswordReset__SmtpHost` | SMTP server hostname. |
| `PasswordReset__SmtpPort` | Port. Default 587. Use the provider's submission port, typically 587 or 465. |
| `PasswordReset__SmtpSecurity` | `StartTls` (default, required TLS upgrade) or `ImplicitTls` (TLS on connect). |
| `PasswordReset__SmtpUsername` | SMTP username for authenticated submission. Leave both credentials empty for a trusted relay. |
| `PasswordReset__SmtpPassword` | Store the credential in Azure Key Vault and use an App Service Key Vault reference, or supply it through the app environment. |

For a Key Vault reference, enable the App Service managed identity and give it the Key Vault Secrets User
role on the vault when using Azure RBAC. Set the password setting to
`@Microsoft.KeyVault(SecretUri=https://<vault>.vault.azure.net/secrets/<secret-name>)` and verify that the
App Service resolves the reference. [Microsoft Learn: Use Key Vault references in App Service](https://learn.microsoft.com/azure/app-service/app-service-key-vault-references)

For local development with an unauthenticated loopback mail catcher, explicitly set `SmtpSecurity=None`
and use an HTTP loopback public URL if needed. The feature stays hidden and its POST endpoints return 503
until the settings are valid. Mail queued during a restart goes away with the application process. Users
can request a new email within the configured limits. When mail does not arrive, look for the warning
`A password reset email could not be processed` in the logs. It names the error type, for example an authentication or
TLS error, and never the address or link.

Optional settings under `PasswordReset` are `TokenValidityMinutes` (default 30, maximum 60),
`AddressRequestLimit` (default 5), `AccountRequestLimit` (default 3), and `RequestWindowMinutes` (default 60).
