# Authentication for ReportForge

> Status: plan only. No code has been written.

## Context

ReportForge has three HTTP surfaces and each protects itself differently today:

| Surface | Where | Today |
| :--- | :--- | :--- |
| Report endpoints (queue) | `src/ReportForge/Queue/ReportQueueEndpoints.cs` | `MapReportQueueEndpoints(prefix, authorize)` calls `.RequireAuthorization()`. The host must set up authentication itself. The job owner comes from a hard-coded claim lookup (`Owner()`, line 147: `NameIdentifier` → `sub` → `Name`). |
| Report studio | `src/ReportForge/Preview/StudioAccessFilter.cs` | With no policy: Development only and loopback only. With `RequireAuthorization(...)`: allowed anywhere. Browser writes need the `X-ReportForge` header and a same-site origin. |
| MCP | `src/ReportForge.Mcp/ReportForgeMcpExtensions.cs` (`ReportMcpGuard`) | Development and loopback only, with no way to authenticate. It can't be used from CI, a container or a shared dev server. Target: usable outside Development behind a gated option, with OAuth 2.1 discovery. |
| Demo app endpoints | `samples/.../Program.cs` | `/render.pdf`, `/queue/*` and the others are open. |

The goal is one library that gives all three the same set of sign-in methods (API key, JWT bearer, OpenID Connect, cookie, basic, custom) without bolting a different mechanism onto each package.

## Decisions

1. **New package `AspNet.Core.ReportForge.Authentication`**, in folder `src/ReportForge.Authentication/` (naming follows `Directory.Build.props`: folder `ReportForge.*`, package and namespace `AspNet.Core.ReportForge.*`). It depends on `ReportForge.Abstractions` and `Microsoft.AspNetCore.App` only. It does **not** depend on Mcp, Studio or Queue code.
2. **Build on ASP.NET Core authentication and authorization, don't replace them.** The library supplies authentication handlers, policies and registration helpers. Each surface keeps using `RequireAuthorization(policy)`. This is how the studio filter already works (it trusts `IAuthorizeData` metadata), so it needs little change.
3. **Core packages stay usable without the new package.** Only small seams go into `Abstractions` and the existing packages (see "Changes to existing packages").
4. **Secure by default stays.** With no authentication configured, behavior is unchanged (studio and MCP remain Development + loopback only).
5. **The studio supports every sign-in method** (API key, bearer token, basic, OIDC, Windows, cookie, custom). Methods the page cannot send itself go through a token-to-cookie exchange (see "Studio sign-in").
6. **MCP may run outside Development, behind a gated option** (`AllowOutsideDevelopment`). It only takes effect together with an authorization policy; otherwise startup fails.
7. **OAuth 2.1 discovery for MCP is in scope now.** ReportForge is an OAuth *resource server* only; the authorization server is external.

**Out of scope:** building an authorization server (issuing tokens), SAML, per-report access lists.

## Library design

### Public API (extension methods, mirroring `AddReportForge` / `IReportForgeBuilder`)

```csharp
builder.Services.AddReportForge(...)
    .AddReportForgeAuthentication(auth => auth
        .AddApiKey(...)          // static keys from config, or a custom IApiKeyValidator
        .AddJwtBearer(...)       // authority/audience or signing key
        .AddOpenIdConnect(...)   // browser sign-in for the studio (with cookie)
        .AddCookie(...)
        .AddBasic(...)           // dev/internal only, warns outside Development
        .AddScheme<THandler>(...) // anything else
        .UseDefaultPolicies());
```

- `ReportForgeAuthenticationBuilder` wraps `AuthenticationBuilder`, so any standard ASP.NET scheme can still be added directly.
- **Scheme names** are constants: `ReportForge.ApiKey`, `ReportForge.Bearer`, `ReportForge.Cookie`, etc.
- **Forwarding scheme** `ReportForge.Auto`: a policy scheme that picks cookie, bearer or API key from the request (header `X-Api-Key` / `Authorization: Bearer|Basic` / cookie present). Studio and queue can then share one default.
- **Named policies** (constants in `ReportForgePolicies`): `ReportForge.Studio` (the studio cookie only; other methods sign in through the exchange below), `ReportForge.Queue` (any scheme, authenticated user), `ReportForge.Mcp` (API key or bearer, no cookies), `ReportForge.Admin` (role/claim, for studio editing and SP run).
- **Options** `ReportForgeAuthenticationOptions`, set through an `Action<>` like the other packages (the libraries bind no configuration sections today; the demo reads keys by hand, so binding from `ReportForge:Authentication` is an optional extra): claim names for user id / tenant / roles, API key header and query-string opt-in (off by default), key hashing, allowed schemes per surface.

### Studio sign-in (all methods)

The studio page only makes same-origin cookie calls (`Studio/index.html` `api()`, `EventSource` for `/api/watch`; README line 308), so it cannot send bearer tokens or API keys. Instead of changing every call:

- `POST {studio}/api/session` accepts an API key, bearer token or basic credentials, validates them with the configured schemes and issues the studio cookie (`HttpOnly`, `SameSite=Lax`, `Secure`). `POST {studio}/api/session/logout` clears it.
- On 401 the studio shows a sign-in screen: a box for an API key or token, a username/password form when basic is enabled, and a "Sign in with…" button when OIDC or Windows sign-in is configured (a redirect challenge that returns to the studio).
- After sign-in everything uses the cookie, so `EventSource`, the CSRF rule (`X-ReportForge` + same-site origin) and the existing filter work unchanged. Credentials are never stored in the page or put in a URL.
- The exchange is the only studio endpoint that accepts non-cookie schemes. It logs failures without secrets and is meant to be rate limited by the host.

### MCP: gate and OAuth 2.1

- `AddReportForgeMcp(configure)` gets `ReportForgeMcpOptions.AllowOutsideDevelopment` (default `false`). When set, `MapReportForgeMcp` **throws at startup unless the endpoint has `RequireAuthorization(...)`**. Then non-loopback callers, proxy headers and non-local Host names are allowed, because the authorization middleware decides. Still enforced: the `Origin` check (browser pages must match the host), HTTPS outside Development, read-only tools.
- OAuth 2.1 discovery follows the MCP authorization spec, with ReportForge as resource server only:
  - **Protected Resource Metadata (RFC 9728)** at `/.well-known/oauth-protected-resource{path}`: resource URL, `authorization_servers`, supported scopes.
  - On 401: `WWW-Authenticate: Bearer resource_metadata="<metadata url>"` (plus `scope`).
  - Tokens are validated for **audience = the MCP resource URL** (RFC 8707), plus `iss`, expiry and scope (`reportforge.mcp`, optionally `reportforge.mcp.render`). Tokens issued for other audiences are refused (no token passthrough).
  - The authorization server (Entra ID, Auth0, Keycloak, Duende…) is external. It must support PKCE and dynamic client registration or client ID metadata documents. The package README documents this with one worked example.
  - Spike first: check whether `ModelContextProtocol.AspNetCore` 2.4.1 already ships an MCP authentication handler with resource-metadata support and reuse it. Otherwise implement it here (`AddMcpOAuth(options)`).
  - The API key remains the non-OAuth option for CI.

### Components

| File (new) | Purpose |
| :--- | :--- |
| `ApiKeyAuthenticationHandler` + `ApiKeyOptions` | Reads `X-Api-Key` (configurable); validates through `IApiKeyValidator`; builds a principal with name, tenant, roles from the key's record |
| `IApiKeyValidator`, `ConfigurationApiKeyValidator` | Default validator over config. Stores only SHA-256 hashes; constant-time comparison (`CryptographicOperations.FixedTimeEquals`) |
| `JwtBearer/…` registration | Thin wrapper over `Microsoft.AspNetCore.Authentication.JwtBearer` with ReportForge defaults (clock skew, `NameClaimType`) |
| `OpenIdConnect/…` + cookie registration | Browser sign-in for the studio; secure cookie defaults (`HttpOnly`, `SameSite=Lax`, `Secure`) |
| `BasicAuthenticationHandler` | Dev/internal only; refuses to start outside Development unless explicitly allowed |
| `StudioSessionEndpoints` | `api/session` exchange and logout, sign-in screen script |
| `McpOAuthExtensions`, `ProtectedResourceMetadata` | `AddMcpOAuth`, metadata endpoint, `WWW-Authenticate` challenge, audience and scope checks |
| `ReportForgeClaimsUserAccessor` | Implements `IReportUserAccessor` (new, in Abstractions): `UserId`, `Tenant`, `Roles` from the configured claim types |
| `ReportForgePolicies`, `PolicyRegistration` | Policy names and `UseDefaultPolicies()` |
| `AuthenticationBuilderExtensions`, `EndpointConventionBuilderExtensions` | `AddReportForgeAuthentication`, `.RequireReportForge(ReportForgeSurface.Studio\|Queue\|Mcp)` helper that applies the right policy |
| `README.md` | Package README in the style of the other packages |

Third-party dependencies: `Microsoft.AspNetCore.Authentication.JwtBearer`, `Microsoft.AspNetCore.Authentication.OpenIdConnect` (framework-versioned, net10.0). Pin versions in the csproj like `ModelContextProtocol.AspNetCore` is pinned in `ReportForge.Mcp.csproj`.

## Changes to existing packages

1. **`ReportForge.Abstractions`**: add `IReportUserAccessor` (user id, tenant, roles) and a default `ClaimsPrincipal`-based implementation fallback. Document in `ReportForgeOptions` only if a setting is needed.
2. **Queue (`ReportForge/Queue/ReportQueueEndpoints.cs`)**: replace the private `Owner()` with `IReportUserAccessor` (default behavior identical to today). Let the tenant come from the user when the authorizer returns no tenant. Keep the required `ReportEnqueueAuthorizer`.
3. **Studio (`Preview/StudioAccessFilter.cs`, `StudioEndpointRouteBuilderExtensions.cs`, `Studio/index.html`)**: no change to the decision logic (`IAuthorizeData` already counts as authorized); the CSRF check stays. Add the sign-in screen and the `api/session` exchange (see "Studio sign-in"); `api()` shows the sign-in screen on 401. Editing (`StudioAllowEditing`) and Run SP should additionally require the `Admin` policy when the auth library is present.
4. **MCP (`ReportForge.Mcp/ReportForgeMcpExtensions.cs`)**: this is the biggest change.
   - Today `ReportMcpGuard` blocks everything but Development + loopback. With `AllowOutsideDevelopment` and an authorization policy on the endpoint, the guard defers to the authorization middleware, the same model as `StudioAccessFilter` (see "MCP: gate and OAuth 2.1").
   - Without the option, or without a policy, the guard is unchanged. Browser `Origin` checks stay in force (DNS-rebinding defense); the `ReportForge.Mcp` policy excludes cookie schemes.
   - Pass the authenticated user to `ReportTools` through `IReportUserAccessor` so tools can apply tenant restrictions and audit who rendered what.
   - Return `401` with `WWW-Authenticate: Bearer resource_metadata="..."` so MCP clients can discover the authorization server and start the OAuth flow.
5. **Demo app (`samples/ReportForge.DemoApp/Program.cs`)**: show API key + JWT for `/queue/*` and `/render.pdf`, every sign-in method for the studio, API key and OAuth for MCP. Keep it runnable without auth in Development via config.
6. **Solution and packaging**: add project to `ReportForge.sln`, `tools/pack.sh`, `docs/PROJECT_STRUCTURE.md` (package table, dependency diagram, "Other packages"), root `README.md`, and CI matrix.

## Security requirements

- Secrets and keys never logged; API key validation is constant-time; failures return a generic message.
- API key in query string is off by default (leaks into logs and referrers).
- Basic auth and HTTP (non-TLS) outside Development: startup warning, or failure unless `AllowInsecure` is set.
- Cookie users keep the CSRF protection (`X-ReportForge` + same-site origin). Bearer and API-key callers don't need it on the queue and MCP, because browsers don't attach those credentials by themselves. The studio's cookie is only issued by the `api/session` exchange or an OIDC/Windows challenge, so its filter is unchanged.
- Studio exchange: credentials only in the POST body or headers, never in URLs or logs; generic failure message; cookie has a bounded lifetime and is cleared on logout.
- MCP outside Development: refuses to start without a policy and HTTPS; audience-bound tokens only; no token passthrough to other services.
- Tenant comes from the authenticated principal, never from the client request, on every surface.
- Rate limiting is left to the host, as the queue docs already say; the README shows `AddRateLimiter` with a per-key partition.

## Repository notes (from exploration)

- No central package management: put versions inline in the csproj (floating `10.0.*` for Microsoft packages, exact pins for third-party ones).
- Set `RootNamespace` explicitly in the new csproj (`ReportForge.Mcp.csproj` does not, and inherits an odd default). `GenerateDocumentationFile` plus `TreatWarningsAsErrors` means every public member needs an XML comment.
- Extension methods live in `Microsoft.Extensions.DependencyInjection` and `Microsoft.AspNetCore.Builder`; use `TryAdd*`, `ValidateOnStart()` and `ArgumentNullException.ThrowIfNull`, as `AddBackgroundReportQueue` does.
- The proxy-header detection is duplicated in `StudioAccessFilter` and `ReportMcpGuard`. Move it into one shared internal helper while touching both.
- The MCP endpoint ignores endpoint filters; `RequireAuthorization()` metadata should work on the `MapMcp` result, but this must be verified first (spike in phase 4).
- Tests: follow `StudioHost` in `tests/ReportForge.IntegrationTests` (real in-process host, fake `Test` scheme, `UseRouting`/`UseAuthentication`/`UseAuthorization`). The new test project needs no Chromium.
- Docs to update: root `README.md` (package table and link line), `docs/PROJECT_STRUCTURE.md` ("six packages", "five test projects", tables), the new package README. `tools/pack.sh` and CI pick the project up from the `.sln`.

## Phases

1. **Seams**: `IReportUserAccessor` in Abstractions; queue uses it. Existing tests stay green.
2. **Library skeleton**: project, builder, options, policies, claims accessor, README.
3. **Handlers**: API key (with validator), JWT bearer wrapper, cookie + OIDC, basic, `ReportForge.Auto` forwarding scheme.
4. **Surfaces**:
   - 4a. Studio sign-in: `api/session` exchange, sign-in screen, OIDC/Windows challenge.
   - 4b. MCP gate: `AllowOutsideDevelopment`, startup validation, policy, 401 behavior (includes the `RequireAuthorization` spike).
   - 4c. MCP OAuth discovery: resource metadata, challenge header, audience and scope checks (includes the SDK spike).
5. **Demo, docs, packaging**: demo app, READMEs, `PROJECT_STRUCTURE.md`, `pack.sh`, sln.
6. **Review pass**: security-focused review, as was done for earlier findings.

## Verification

- New project `tests/ReportForge.Authentication.Tests` (xUnit, `TestServer`/`WebApplicationFactory`, same conventions as the other test projects):
  - API key: valid / missing / wrong / hashed / query-string rejected by default.
  - JWT: valid, expired, wrong audience, wrong signature.
  - Policy matrix: each surface × each scheme (cookie must be refused on MCP; bearer accepted on queue).
  - Queue: user A cannot read, download or delete user B's job; tenant is taken from the claim.
  - Studio: unauthenticated outside Development is refused; cookie POST without `X-ReportForge` is refused; a bearer or API-key request straight to a studio API is refused; each method (API key, bearer, basic, OIDC fake, custom) can sign in through `api/session`; bad credentials are refused; logout clears the cookie.
  - MCP: unauthenticated non-loopback is refused; `AllowOutsideDevelopment` without a policy fails at startup; with a policy, an API key from a non-loopback address succeeds; browser `Origin` from a foreign host is refused.
  - MCP OAuth: metadata document content, 401 challenge header, wrong audience refused, missing scope refused, expired token refused.
  - Regression: with no authentication configured, the existing studio and MCP guard tests behave exactly as before.
- Run `dotnet build` (warnings are errors) and `dotnet test` for the solution; run the demo app and exercise the three surfaces with `curl` (`-H "X-Api-Key: ..."`, `Authorization: Bearer ...`) and a browser for the studio.
