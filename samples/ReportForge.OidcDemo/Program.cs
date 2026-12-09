using AspNet.Core.ReportForge;
using AspNet.Core.ReportForge.Authentication;

// A site that signs in with OpenID Connect only. Start the sample identity provider first:
//   dotnet run --project samples/ReportForge.DemoIdp      (http://localhost:5300)
//   dotnet run --project samples/ReportForge.OidcDemo     (http://localhost:5399/report-studio)
// The studio shows just a "Sign in" button, goes to the identity provider, and comes back signed in.
// Demo users on the provider: alice / alice-pw (admin, tenant acme), bob / bob-pw (reports, tenant globex).
var builder = WebApplication.CreateBuilder(args);

builder.Services.AddReportForge(options =>
{
    // The demo app's templates, so there is something to open.
    options.ReportsDirectory = Path.Combine("..", "ReportForge.DemoApp", "Reports");
});

var oidc = builder.Configuration.GetSection("Oidc");
builder.Services.AddReportForgeAuthentication()
    .AddCookie(o => o.Cookie.SecurePolicy = Microsoft.AspNetCore.Http.CookieSecurePolicy.SameAsRequest)
    .AddOpenIdConnect(o =>
    {
        o.Authority = oidc["Authority"];
        o.ClientId = oidc["ClientId"];
        o.ClientSecret = oidc["ClientSecret"];
        o.ResponseType = "code";
        o.RequireHttpsMetadata = false;     // the sample provider is plain http on localhost
    })
    .UseDefaultPolicies();

var app = builder.Build();

app.UseAuthentication();
app.UseAuthorization();
app.MapStudioSessionEndpoints();
app.MapReportForgeStudio().RequireAuthorization(ReportForgePolicies.Studio);
app.MapGet("/", () => Results.Redirect("/report-studio/"));
app.MapGet("/whoami", (IReportUserAccessor user) => new { user.UserId, user.Tenant, user.Roles })
    .RequireAuthorization(ReportForgePolicies.Studio);

app.Run();
