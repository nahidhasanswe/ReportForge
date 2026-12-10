<p align="center">
  <img src="https://raw.githubusercontent.com/nahidhasanswe/ReportForge/develop/assets/logo/logo-mark-512.png" alt="ReportForge" width="96">
</p>

# AspNet.Core.ReportForge.Authentication

> **Beta.** `0.1.0-beta.1` is a pre-release: the API can still change before 1.0. Install with `--prerelease`, for example
> `dotnet add package AspNet.Core.ReportForge.Authentication --prerelease`.

Authentication and authorization for ReportForge, built on ASP.NET Core: API key, JWT bearer, OpenID Connect,
cookie, basic and your own schemes, with ready-made policies for each surface.

```csharp
builder.Services.AddReportForgeAuthentication(o => o.ClaimTypes.Tenant.Add("tid"))
    .AddCookie()
    .UseDefaultPolicies();
```

| Policy | Accepts |
|---|---|
| `ReportForge.Studio` | the studio session cookie |
| `ReportForge.Queue` | any registered scheme |
| `ReportForge.Mcp` | API key or bearer, never a cookie |
| `ReportForge.Admin` | the studio cookie, plus the `AdminRole` role |

Claim types for user id, tenant and roles are set on `ReportForgeAuthenticationOptions.ClaimTypes`.

## Studio sign-in dialog follows the registered schemes

The 401 from `GET /report-studio/api/session` includes `methods` (`token` for Bearer, `apiKey`, `basic`) and `challenges` (OIDC / Windows redirect providers). The studio shows only those: an API-key-only host asks for just the API key, a JWT-only host for just a bearer token, and an OIDC-only host shows a single sign-in link that redirects to the provider and back.

## Try OIDC locally

```
dotnet run --project samples/ReportForge.DemoIdp      # mock identity provider, http://localhost:5300
dotnet run --project samples/ReportForge.OidcDemo     # app, http://localhost:5399/report-studio/
```

Sign in as `alice` / `alice-pw` (admin) or `bob` / `bob-pw`. The mock IdP is for local testing only.

## Session lifetime and sign-in limits

- The studio session cookie lasts 8 hours from sign-in and is not extended by activity. Its claims are copied at sign-in, so a role removed at the provider applies after the cookie ends.
- `POST api/session` checks credentials, so rate limit it in the host (see `samples/ReportForge.DemoApp`: `AddRateLimiter` and `.RequireRateLimiting(...)` on `MapStudioSessionEndpoints()`).
