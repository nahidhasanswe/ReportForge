# AspNet.Core.ReportForge.Authentication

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
