# ReportForge Authentication Library - Detailed Implementation Plan

> **Scope**: Phases 1, 2, 3, 4a, 4b, 5, 6 (OAuth 2.1 discovery for MCP excluded per user request)
> **Based on**: `authentication.md` (updated 2026-12-09)
> **Style**: Checklist with file creation order, code patterns, dependencies

---

## Phase 1: Seams — `IReportUserAccessor` in Abstractions

**Goal**: Add `IReportUserAccessor` to `ReportForge.Abstractions` and update Queue endpoints to use it. Existing tests must stay green.

### 1.1 Add `IReportUserAccessor` to Abstractions
- [ ] Create `src/ReportForge.Abstractions/Access/IReportUserAccessor.cs`
  ```csharp
  namespace ReportForge.Abstractions.Access;

  public interface IReportUserAccessor
  {
      string? UserId { get; }
      string? Tenant { get; }
      IEnumerable<string> Roles { get; }
  }
  ```
- [ ] Add XML documentation (required: `GenerateDocumentationFile` + `TreatWarningsAsErrors`)
- [ ] Register default implementation in DI (see 1.3)

### 1.2 Create `ReportForgeClaimsUserAccessor` (default implementation)
- [ ] Create `src/ReportForge.Abstractions/Access/ReportForgeClaimsUserAccessor.cs`
  - Implements `IReportUserAccessor`
  - Reads from `ClaimsPrincipal` using configurable claim types (constants or options)
  - Fallback claim lookup order: `sub` → `NameIdentifier` → `Name` for UserId
  - Public constructor taking `IHttpContextAccessor`

### 1.3 Update `ReportForge.Abstractions.csproj`
- [ ] Ensure `RootNamespace` is explicitly set
- [ ] Add reference to `Microsoft.AspNetCore.Http.Abstractions` (for `IHttpContextAccessor`)
- [ ] Verify builds with `dotnet build` (warnings as errors)

### 1.4 Update Queue Endpoints
- [ ] Read `src/ReportForge/Queue/ReportQueueEndpoints.cs:147` (`Owner()` method)
- [ ] Replace private `Owner()` with injected `IReportUserAccessor`
- [ ] Keep identical behavior: `UserId` from accessor, tenant fallback logic
- [ ] Update DI registration in `AddBackgroundReportQueue` to register accessor

### 1.5 Run existing tests
- [ ] `dotnet test tests/ReportForge.IntegrationTests/`
- [ ] `dotnet test tests/ReportForge.UnitTests/` (if exists)
- [ ] All must pass without modification

---

## Phase 2: Library Skeleton — Project, Builder, Options, Policies, Claims Accessor, README

**Goal**: Create `AspNet.Core.ReportForge.Authentication` project with builder pattern, options, policies, and the claims-based accessor implementation.

### 2.1 Create project structure
- [ ] Create folder `src/ReportForge.Authentication/`
- [ ] Create `src/ReportForge.Authentication/ReportForge.Authentication.csproj`
  ```xml
  <Project Sdk="Microsoft.NET.Sdk.Web">
    <PropertyGroup>
      <TargetFramework>net10.0</TargetFramework>
      <RootNamespace>ReportForge.Authentication</RootNamespace>
      <GenerateDocumentationFile>true</GenerateDocumentationFile>
      <TreatWarningsAsErrors>true</TreatWarningsAsErrors>
      <Nullable>enable</Nullable>
    </PropertyGroup>
    <ItemGroup>
      <ProjectReference Include="..\ReportForge.Abstractions\ReportForge.Abstractions.csproj" />
      <FrameworkReference Include="Microsoft.AspNetCore.App" />
    </ItemGroup>
    <!-- Pin versions inline like ReportForge.Mcp.csproj does for ModelContextProtocol.AspNetCore -->
    <ItemGroup>
      <PackageReference Include="Microsoft.AspNetCore.Authentication.JwtBearer" Version="10.0.*" />
      <PackageReference Include="Microsoft.AspNetCore.Authentication.OpenIdConnect" Version="10.0.*" />
      <PackageReference Include="System.Security.Cryptography.ProtectedData" Version="9.0.*" />
    </ItemGroup>
  </Project>
  ```
- [ ] Add to `ReportForge.sln`

### 2.2 Create builder extension: `AddReportForgeAuthentication`
- [ ] Create `src/ReportForge.Authentication/Extensions/AuthenticationBuilderExtensions.cs`
  - Namespace: `Microsoft.Extensions.DependencyInjection`
  - Method: `AddReportForgeAuthentication(this IReportForgeBuilder, Action<ReportForgeAuthenticationOptions>)`
  - Returns `ReportForgeAuthenticationBuilder` wrapping `AuthenticationBuilder`
  - Uses `TryAdd*` for idempotency (follow `AddBackgroundReportQueue` pattern)
  - Calls `ValidateOnStart()` on options

### 2.3 Create `ReportForgeAuthenticationBuilder`
- [ ] Create `src/ReportForge.Authentication/Builders/ReportForgeAuthenticationBuilder.cs`
  - Wraps `AuthenticationBuilder`
  - Fluent methods: `AddApiKey`, `AddJwtBearer`, `AddOpenIdConnect`, `AddCookie`, `AddBasic`, `AddScheme<T>`
  - `UseDefaultPolicies()` method
  - Implements `IReportForgeBuilder` if needed for chaining

### 2.4 Create options class
- [ ] Create `src/ReportForge.Authentication/Options/ReportForgeAuthenticationOptions.cs`
  - Properties:
    - `ClaimTypes` (nested: `UserId`, `Tenant`, `Roles`)
    - `ApiKeyHeader` (default: `"X-Api-Key"`)
    - `AllowApiKeyInQueryString` (default: `false`)
    - `HashApiKeys` (default: `true`)
    - `AllowedSchemesPerSurface` (dict: `Surface` → schemes)
    - `AllowInsecureBasicAuth` (default: `false`, dev only)
  - `Validate()` method called by `ValidateOnStart()`

### 2.5 Create policy constants
- [ ] Create `src/ReportForge.Authentication/Policies/ReportForgePolicies.cs`
  ```csharp
  public static class ReportForgePolicies
  {
      public const string Studio = "ReportForge.Studio";
      public const string Queue = "ReportForge.Queue";
      public const string Mcp = "ReportForge.Mcp";
      public const string Admin = "ReportForge.Admin";
  }
  ```

### 2.6 Create policy registration
- [ ] Create `src/ReportForge.Authentication/Policies/PolicyRegistration.cs`
  - `UseDefaultPolicies(this ReportForgeAuthenticationBuilder)` extension
  - `ReportForge.Studio`: cookie scheme only
  - `ReportForge.Queue`: any authenticated scheme
  - `ReportForge.Mcp`: API key + bearer, NO cookies
  - `ReportForge.Admin`: requires role/claim (configurable)

### 2.7 Create scheme name constants
- [ ] Create `src/ReportForge.Authentication/Schemes/ReportForgeSchemes.cs`
  ```csharp
  public static class ReportForgeSchemes
  {
      public const string ApiKey = "ReportForge.ApiKey";
      public const string Bearer = "ReportForge.Bearer";
      public const string Cookie = "ReportForge.Cookie";
      public const string Basic = "ReportForge.Basic";
      public const string Auto = "ReportForge.Auto"; // forwarding scheme
  }
  ```

### 2.8 Create `ReportForgeClaimsUserAccessor` (library version)
- [ ] Create `src/ReportForge.Authentication/Access/ReportForgeClaimsUserAccessor.cs`
  - Implements `IReportUserAccessor` from Abstractions
  - Uses options from `ReportForgeAuthenticationOptions.ClaimTypes`
  - Constructor: `IHttpContextAccessor`, `IOptions<ReportForgeAuthenticationOptions>`
  - Register in DI via `TryAddScoped`

### 2.9 Create endpoint helper extensions
- [ ] Create `src/ReportForge.Authentication/Extensions/EndpointConventionBuilderExtensions.cs`
  - Namespace: `Microsoft.AspNetCore.Builder`
  - `.RequireReportForge(ReportForgeSurface surface)` applies correct policy
  - Enum `ReportForgeSurface { Studio, Queue, Mcp }`

### 2.10 Create shared proxy header helper
- [ ] Create `src/ReportForge.Authentication/Internal/ProxyHeaders.cs`
  - Extract logic from `StudioAccessFilter` and `ReportMcpGuard`
  - Methods: `GetClientIp`, `GetForwardedHost`, `IsLoopback`
  - `internal` visibility

### 2.11 Create package README
- [ ] Create `src/ReportForge.Authentication/README.md`
  - Follow style of other package READMEs
  - Quick start, configuration examples, policy table

### 2.12 Build and verify
- [ ] `dotnet build src/ReportForge.Authentication/`
- [ ] No warnings, documentation file generated

---

## Phase 3: Handlers — API Key, JWT Bearer, Cookie + OIDC, Basic, Auto Forwarding

**Goal**: Implement all authentication handlers with secure defaults.

### 3.1 API Key Handler
- [ ] Create `src/ReportForge.Authentication/Handlers/ApiKeyAuthenticationHandler.cs`
  - Inherits `AuthenticationHandler<ApiKeyOptions>`
  - Reads from header (`X-Api-Key` configurable) and optionally query string
  - Validates via `IApiKeyValidator` (injected)
  - Creates principal with claims: `sub` (user id), `tenant`, `roles`
  - Constant-time comparison using `CryptographicOperations.FixedTimeEquals`
  - Never logs the key; generic failure messages

- [ ] Create `src/ReportForge.Authentication/Options/ApiKeyOptions.cs`
  - `HeaderName`, `QueryStringName`, `Validator` (`IApiKeyValidator`)

- [ ] Create `src/ReportForge.Authentication/Validators/IApiKeyValidator.cs`
  ```csharp
  public interface IApiKeyValidator
  {
      Task<ApiKeyValidationResult> ValidateAsync(string apiKey, CancellationToken ct);
  }

  public record ApiKeyValidationResult(bool IsValid, string? UserId, string? Tenant, IEnumerable<string> Roles);
  ```

- [ ] Create `src/ReportForge.Authentication/Validators/ConfigurationApiKeyValidator.cs`
  - Reads keys from `ReportForgeAuthenticationOptions.ApiKeys` (dict: key hash → metadata)
  - Stores only SHA-256 hashes
  - Uses `FixedTimeEquals` for comparison

### 3.2 JWT Bearer Wrapper
- [ ] Create `src/ReportForge.Authentication/Extensions/JwtBearerExtensions.cs`
  - `AddJwtBearer(this ReportForgeAuthenticationBuilder, Action<JwtBearerOptions>)`
  - Sets ReportForge defaults: `TokenValidationParameters.ClockSkew = TimeSpan.FromMinutes(1)`
  - Sets `NameClaimType = "sub"` (or from options)
  - Registers scheme as `ReportForgeSchemes.Bearer`
  - Validates audience if configured

### 3.3 Cookie + OIDC Registration
- [ ] Create `src/ReportForge.Authentication/Extensions/OpenIdConnectExtensions.cs`
  - `AddOpenIdConnect(this ReportForgeAuthenticationBuilder, Action<OpenIdConnectOptions>)`
  - `AddCookie(this ReportForgeAuthenticationBuilder, Action<CookieAuthenticationOptions>)`
  - Secure cookie defaults: `HttpOnly = true`, `SameSite = Lax`, `SecurePolicy = Always`
  - Cookie scheme: `ReportForgeSchemes.Cookie`
  - OIDC scheme: `ReportForgeSchemes.OpenIdConnect`
  - Configures callback path under studio prefix

### 3.4 Basic Authentication Handler
- [ ] Create `src/ReportForge.Authentication/Handlers/BasicAuthenticationHandler.cs`
  - Inherits `AuthenticationHandler<BasicAuthenticationOptions>`
  - Parses `Authorization: Basic` header
  - Validates via `IBasicCredentialsValidator` (injected)
  - **Startup validation**: refuses to run outside Development unless `AllowInsecureBasicAuth = true`
  - Logs warning in Development when used

- [ ] Create `IBasicCredentialsValidator` and default implementation

### 3.5 Auto Forwarding Scheme (`ReportForge.Auto`)
- [ ] Create `src/ReportForge.Authentication/Schemes/AutoForwardingScheme.cs`
  - Implements `IAuthenticationSchemeProvider` or policy scheme
  - Selects scheme based on request:
    - Cookie present → `ReportForgeSchemes.Cookie`
    - `Authorization: Bearer` → `ReportForgeSchemes.Bearer`
    - `X-Api-Key` header → `ReportForgeSchemes.ApiKey`
    - `Authorization: Basic` → `ReportForgeSchemes.Basic`
  - Registers as `ReportForgeSchemes.Auto`
  - Used as default scheme for queue/studio when no explicit policy

### 3.6 Register all handlers in builder
- [ ] Update `ReportForgeAuthenticationBuilder` fluent methods to register handlers
- [ ] Ensure `TryAdd` pattern for idempotency
- [ ] `UseDefaultPolicies()` called at end of configuration

### 3.7 Build and verify
- [ ] `dotnet build src/ReportForge.Authentication/`
- [ ] No warnings

---

## Phase 4a: Studio Sign-In — Token-to-Cookie Exchange, Sign-In Screen, OIDC/Windows Challenge

**Goal**: Enable all sign-in methods for Studio via token-to-cookie exchange at `POST {studio}/api/session`.

### 4a.1 Create Studio Session Endpoints
- [ ] Create `src/ReportForge.Authentication/Endpoints/StudioSessionEndpoints.cs`
  - `MapStudioSessionEndpoints(IEndpointRouteBuilder, string studioPrefix)`
  - `POST {prefix}/api/session` — exchange endpoint
  - `POST {prefix}/api/session/logout` — clear cookie
  - Both endpoints allow anonymous access

### 4a.2 Implement Exchange Logic
- [ ] In `POST /api/session`:
  - Accept `application/json` body: `{ "apiKey": "..." }` OR `{ "token": "..." }` OR `{ "username": "...", "password": "..." }`
  - Validate using appropriate handler (API key, Bearer, Basic)
  - On success: sign in with `ReportForgeSchemes.Cookie` (issue cookie)
  - On failure: return 401 with generic message, log without secrets
  - Rate limiting: document host responsibility (README)

### 4a.3 Implement Logout
- [ ] `POST /api/session/logout`: sign out cookie scheme, return 204

### 4a.4 Create Sign-In Screen (Client-Side)
- [ ] Modify `src/ReportForge/Preview/Studio/index.html`
  - Add sign-in modal/screen (shown on 401 from `api()`)
  - Form for API key, bearer token, username/password
  - "Sign in with…" button for OIDC/Windows (redirects to challenge endpoint)
  - On success: retry failed request, hide screen
  - No credentials stored in page/localStorage

### 4a.5 Update Studio Access Filter
- [ ] Read `src/ReportForge/Preview/StudioAccessFilter.cs`
- [ ] Ensure it still allows authenticated cookie users
- [ ] CSRF check (`X-ReportForge` + same-site origin) unchanged
- [ ] On 401 for API calls: return 401 (triggers sign-in screen in JS)

### 4a.6 Add OIDC/Windows Challenge Endpoint
- [ ] `GET {prefix}/api/session/challenge?provider=oidc|windows&returnUrl=...`
  - Issues challenge for configured OIDC/Windows scheme
  - Redirects back to studio on success

### 4a.7 Build and verify
- [ ] `dotnet build`
- [ ] Studio loads, shows sign-in on 401, exchange works for all methods

---

## Phase 4b: MCP Gate — AllowOutsideDevelopment, Startup Validation, Policy, 401 Behavior

**Goal**: Allow MCP to run outside Development when gated by `AllowOutsideDevelopment` + authorization policy.

### 4b.1 Update MCP Options
- [ ] Modify `src/ReportForge.Mcp/ReportForgeMcpExtensions.cs`
- [ ] Add `AllowOutsideDevelopment` to `ReportForgeMcpOptions` (default `false`)
- [ ] Add `RequireAuthorization` validation in `MapReportForgeMcp`

### 4b.2 Update ReportMcpGuard
- [ ] Read `src/ReportForge.Mcp/ReportForgeMcpExtensions.cs` (`ReportMcpGuard` class)
- [ ] When `AllowOutsideDevelopment == true` AND endpoint has `RequireAuthorization`:
  - Skip Development/loopback check
  - Defer to authorization middleware
  - Keep `Origin` check (DNS rebinding defense)
  - Keep HTTPS requirement outside Development
  - Keep read-only tools
- [ ] When `AllowOutsideDevelopment == false` OR no authorization policy:
  - Existing behavior (Development + loopback only)
  - **Startup validation**: throw if `AllowOutsideDevelopment == true` but no `RequireAuthorization` on endpoint

### 4b.3 Apply MCP Policy
- [ ] In `MapReportForgeMcp`, apply `RequireAuthorization(ReportForgePolicies.Mcp)`
- [ ] Policy excludes cookie schemes (API key + bearer only)

### 4b.4 Pass User to Tools via IReportUserAccessor
- [ ] Ensure `ReportTools` can access `IReportUserAccessor`
- [ ] Tools can apply tenant restrictions
- [ ] Log user ID per tool call

### 4b.5 401 Response with WWW-Authenticate
- [ ] On unauthorized MCP request: return 401 with `WWW-Authenticate: Bearer`
- [ ] Allows MCP clients to start auth flow

### 4b.6 Spike: Verify RequireAuthorization on MapMcp
- [ ] Test that `RequireAuthorization()` metadata works on `MapMcp` result
- [ ] Document findings

### 4b.7 Build and verify
- [ ] `dotnet build`
- [ ] Demo app: MCP works outside Development with policy + API key

---

## Phase 5: Demo, Docs, Packaging

**Goal**: Update demo app, documentation, packaging, and CI.

### 5.1 Update Demo App
- [ ] Modify `samples/ReportForge.DemoApp/Program.cs`
  - Show `AddReportForgeAuthentication` with API key + JWT for queue/render
  - Show all sign-in methods for studio (API key, bearer, basic, OIDC)
  - Show API key + OAuth for MCP
  - Keep runnable without auth in Development (config-based)

### 5.2 Update Root README.md
- [ ] Add Authentication package to package table
- [ ] Add link line for Authentication package

### 5.3 Update docs/PROJECT_STRUCTURE.md
- [ ] Update package count to six
- [ ] Update test project count to five (add Authentication.Tests)
- [ ] Update dependency diagram
- [ ] Add Authentication to "Other packages" section

### 5.4 Update tools/pack.sh
- [ ] Ensure it picks up Authentication project from `.sln`

### 5.5 CI Matrix
- [ ] Add Authentication project to build/test matrix
- [ ] Ensure `dotnet build` and `dotnet test` run for it

### 5.6 Verify Packaging
- [ ] Run `tools/pack.sh`
- [ ] Verify package created with correct dependencies
- [ ] Check `dotnet pack` produces no warnings

---

## Phase 6: Review Pass — Security-Focused Review

**Goal**: Security review matching earlier review process.

### 6.1 Security Review Checklist
- [ ] API key: constant-time comparison, no key logging, hash storage
- [ ] Query string API key: off by default, documented risk
- [ ] Basic auth: warning/failure outside Development
- [ ] Cookie: HttpOnly, SameSite=Lax, Secure, bounded lifetime
- [ ] Studio exchange: credentials only in body/headers, not URLs/logs
- [ ] MCP: refuses start without policy + HTTPS outside Development
- [ ] Tenant: always from authenticated principal, never client request
- [ ] Rate limiting: documented as host responsibility
- [ ] No token passthrough to other services

### 6.2 Run Full Test Suite
- [ ] `dotnet build` (warnings as errors)
- [ ] `dotnet test` for entire solution
- [ ] All tests pass

### 6.3 Manual Verification
- [ ] Run demo app
- [ ] Test queue endpoints with `curl -H "X-Api-Key: ..."`
- [ ] Test queue endpoints with `curl -H "Authorization: Bearer ..."`
- [ ] Test studio in browser (sign-in screen, all methods)
- [ ] Test MCP with API key from non-loopback
- [ ] Verify regression: no auth configured → studio/MCP still Development + loopback only

---

## Test Project: `tests/ReportForge.Authentication.Tests`

**Create alongside Phase 2-3, run in Phase 6**

### Test Categories
- [ ] **API Key Tests**
  - Valid key (header) → success
  - Missing key → 401
  - Wrong key → 401 (generic message)
  - Hashed key validation → success
  - Query string key → rejected by default
  - Query string key → accepted when opt-in enabled

- [ ] **JWT Tests**
  - Valid token → success
  - Expired token → 401
  - Wrong audience → 401
  - Wrong signature → 401

- [ ] **Policy Matrix Tests**
  - Studio × each scheme (cookie only accepted directly; others via exchange)
  - Queue × each scheme (all accepted)
  - MCP × each scheme (cookie refused; API key + bearer accepted)

- [ ] **Queue Tests**
  - User A cannot read/download/delete User B's job
  - Tenant from claim used correctly

- [ ] **Studio Tests**
  - Unauthenticated outside Development → refused
  - Cookie POST without `X-ReportForge` → refused (CSRF)
  - Bearer/API key direct to studio API → refused
  - Each method (API key, bearer, basic, OIDC fake, custom) can sign in via `/api/session`
  - Bad credentials refused
  - Logout clears cookie

- [ ] **MCP Tests**
  - Unauthenticated non-loopback → refused
  - `AllowOutsideDevelopment` without policy → startup failure
  - With policy: API key from non-loopback → succeeds
  - Browser `Origin` from foreign host → refused
  - Regression: no auth configured → existing behavior unchanged

---

## Dependencies Between Steps

```
Phase 1 (Seams)
    ↓
Phase 2 (Skeleton) ← Can start after 1.1-1.3
    ↓
Phase 3 (Handlers) ← Requires Phase 2 complete
    ↓
Phase 4a (Studio Sign-In) ← Requires Phase 3 handlers
Phase 4b (MCP Gate) ← Requires Phase 3 handlers + Phase 1 accessor
    ↓
Phase 5 (Demo/Docs/Packaging) ← Requires Phases 1-4 complete
    ↓
Phase 6 (Review Pass) ← Requires Phase 5 complete
```

---

## Code Patterns from Existing Codebase (Must Follow)

| Pattern | Example Location | Rule |
|---------|-----------------|------|
| `TryAdd*` for DI | `AddBackgroundReportQueue` | Use `TryAddScoped/Transient/Singleton` |
| `ValidateOnStart()` | `AddBackgroundReportQueue` | Call on options in builder |
| `ArgumentNullException.ThrowIfNull` | Throughout | Use for all null checks |
| `RootNamespace` explicit | `ReportForge.Mcp.csproj` (missing!) | **Always set explicitly** |
| Inline version pins | `ReportForge.Mcp.csproj` | No central package management |
| Extension method namespaces | `Microsoft.Extensions.DependencyInjection`, `Microsoft.AspNetCore.Builder` | Use correct namespace |
| XML docs required | All public members | `GenerateDocumentationFile` + `TreatWarningsAsErrors` |
| Internal proxy helpers | `StudioAccessFilter`, `ReportMcpGuard` | Extract to shared `Internal/ProxyHeaders.cs` |
| Test conventions | `tests/ReportForge.IntegrationTests/StudioHost` | Real in-process host, fake `Test` scheme |

---

## File Creation Order Summary

### Phase 1
1. `src/ReportForge.Abstractions/Access/IReportUserAccessor.cs`
2. `src/ReportForge.Abstractions/Access/ReportForgeClaimsUserAccessor.cs`
3. Update `ReportForge.Abstractions.csproj`
4. Update `src/ReportForge/Queue/ReportQueueEndpoints.cs`

### Phase 2
5. `src/ReportForge.Authentication/ReportForge.Authentication.csproj`
6. `src/ReportForge.Authentication/Extensions/AuthenticationBuilderExtensions.cs`
7. `src/ReportForge.Authentication/Builders/ReportForgeAuthenticationBuilder.cs`
8. `src/ReportForge.Authentication/Options/ReportForgeAuthenticationOptions.cs`
9. `src/ReportForge.Authentication/Policies/ReportForgePolicies.cs`
10. `src/ReportForge.Authentication/Policies/PolicyRegistration.cs`
11. `src/ReportForge.Authentication/Schemes/ReportForgeSchemes.cs`
12. `src/ReportForge.Authentication/Access/ReportForgeClaimsUserAccessor.cs` (library version)
13. `src/ReportForge.Authentication/Extensions/EndpointConventionBuilderExtensions.cs`
14. `src/ReportForge.Authentication/Internal/ProxyHeaders.cs`
15. `src/ReportForge.Authentication/README.md`

### Phase 3
16. `src/ReportForge.Authentication/Handlers/ApiKeyAuthenticationHandler.cs`
17. `src/ReportForge.Authentication/Options/ApiKeyOptions.cs`
18. `src/ReportForge.Authentication/Validators/IApiKeyValidator.cs`
19. `src/ReportForge.Authentication/Validators/ConfigurationApiKeyValidator.cs`
20. `src/ReportForge.Authentication/Extensions/JwtBearerExtensions.cs`
21. `src/ReportForge.Authentication/Extensions/OpenIdConnectExtensions.cs`
22. `src/ReportForge.Authentication/Handlers/BasicAuthenticationHandler.cs`
23. `src/ReportForge.Authentication/Schemes/AutoForwardingScheme.cs`

### Phase 4a
24. `src/ReportForge.Authentication/Endpoints/StudioSessionEndpoints.cs`
25. Update `src/ReportForge/Preview/Studio/index.html`
26. Update `src/ReportForge/Preview/StudioAccessFilter.cs`

### Phase 4b
27. Update `src/ReportForge.Mcp/ReportForgeMcpExtensions.cs` (options + guard)

### Phase 5
28. Update `samples/ReportForge.DemoApp/Program.cs`
29. Update `README.md` (root)
30. Update `docs/PROJECT_STRUCTURE.md`
31. Verify `tools/pack.sh`
32. Update CI config

### Phase 6
33. Create `tests/ReportForge.Authentication.Tests/` (full test suite)
34. Run full verification

---

## Notes

- **OAuth 2.1 discovery for MCP is explicitly excluded** — no Protected Resource Metadata, no `McpOAuthExtensions`, no audience validation for MCP resource, no RFC 9728/8707 implementation
- The `Out of scope` list in `authentication.md` now includes OAuth 2.1 discovery for MCP
- Phase 4 is split into 4a (Studio) and 4b (MCP gate) only — no 4c
- Verification section in `authentication.md` has been updated to remove MCP OAuth tests