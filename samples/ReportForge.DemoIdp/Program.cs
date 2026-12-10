using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

// ======================================================================================================
// WARNING: a MINIMAL OpenID Connect provider for trying the ReportForge sign-in on localhost. NEVER deploy it.
// Fixed users with published passwords, a published client secret, in-memory codes, a key generated at
// start-up, no consent, no refresh tokens, no rate limiting.
// ======================================================================================================
// Supports the authorization code flow with PKCE and a client secret.
var builder = WebApplication.CreateBuilder(args);
var app = builder.Build();

const string ClientId = "reportforge-demo", ClientSecret = "demo-client-secret";
// Codes go only to the registered client: any other redirect_uri would hand the code to another site.
const string RegisteredRedirect = "http://localhost:5399/signin-oidc";
var users = new Dictionary<string, (string Password, string Name, string Role, string Tenant)>
{
    ["alice"] = ("alice-pw", "Alice Admin", "admin", "acme"),
    ["bob"] = ("bob-pw", "Bob Reports", "reports", "globex"),
};
var rsa = RSA.Create(2048);
var key = new RsaSecurityKey(rsa) { KeyId = "demo-key" };
var codes = new ConcurrentDictionary<string, (string User, string Nonce, string Challenge, string RedirectUri, DateTime Expires)>();
string Issuer(HttpRequest r) => $"{r.Scheme}://{r.Host}";

app.MapGet("/.well-known/openid-configuration", (HttpRequest r) => new
{
    issuer = Issuer(r),
    authorization_endpoint = Issuer(r) + "/authorize",
    token_endpoint = Issuer(r) + "/token",
    jwks_uri = Issuer(r) + "/jwks",
    response_types_supported = new[] { "code" },
    subject_types_supported = new[] { "public" },
    id_token_signing_alg_values_supported = new[] { "RS256" },
    token_endpoint_auth_methods_supported = new[] { "client_secret_post", "client_secret_basic" },
    code_challenge_methods_supported = new[] { "S256" },
    scopes_supported = new[] { "openid", "profile" },
});

app.MapGet("/jwks", () =>
{
    var p = rsa.ExportParameters(false);
    return new { keys = new[] { new { kty = "RSA", use = "sig", alg = "RS256", kid = key.KeyId,
        n = Base64UrlEncoder.Encode(p.Modulus), e = Base64UrlEncoder.Encode(p.Exponent) } } };
});

IResult LoginPage(HttpRequest r, string? error = null)
{
    var hidden = string.Concat(r.Query.Select(q => $"<input type=hidden name=\"{System.Net.WebUtility.HtmlEncode(q.Key)}\" value=\"{System.Net.WebUtility.HtmlEncode(q.Value)}\">"));
    return Results.Content($$"""
        <!doctype html><meta charset=utf-8><title>Sample identity provider</title>
        <body style="font:15px system-ui;max-width:340px;margin:12vh auto">
        <h2>Sample identity provider</h2><p>Try <code>alice</code> / <code>alice-pw</code> or <code>bob</code> / <code>bob-pw</code>.</p>
        <p style="color:#b00">{{error}}</p>
        <form method=post>{{hidden}}
        <p><input name=username placeholder=Username autofocus style="width:100%;padding:8px"></p>
        <p><input name=password type=password placeholder=Password style="width:100%;padding:8px"></p>
        <button style="padding:8px 16px">Sign in</button></form></body>
        """, "text/html; charset=utf-8");
}

app.MapGet("/authorize", (HttpRequest r) =>
    r.Query["client_id"] == ClientId && r.Query["response_type"] == "code" && r.Query["redirect_uri"] == RegisteredRedirect
        ? LoginPage(r) : Results.BadRequest("Unknown client, response_type or redirect_uri."));

app.MapPost("/authorize", (HttpRequest r) =>
{
    var q = r.Query;
    if (q["client_id"] != ClientId || q["redirect_uri"] != RegisteredRedirect) return Results.BadRequest("Unknown client or redirect_uri.");
    var form = r.Form;
    if (!users.TryGetValue(form["username"].ToString(), out var u) || u.Password != form["password"])
        return LoginPage(r, "Wrong username or password.");
    var code = Base64UrlEncoder.Encode(RandomNumberGenerator.GetBytes(24));
    codes[code] = (form["username"]!, q["nonce"].ToString(), q["code_challenge"].ToString(), q["redirect_uri"].ToString(), DateTime.UtcNow.AddMinutes(2));
    var sep = q["redirect_uri"].ToString().Contains('?') ? '&' : '?';
    return Results.Redirect($"{q["redirect_uri"]}{sep}code={code}&state={Uri.EscapeDataString(q["state"].ToString())}");
});

app.MapPost("/token", (HttpRequest r) =>
{
    var f = r.Form;
    string id = f["client_id"].ToString(), secret = f["client_secret"].ToString();
    if (r.Headers.Authorization.ToString() is { } h && h.StartsWith("Basic ", StringComparison.OrdinalIgnoreCase))
    {
        var parts = Encoding.UTF8.GetString(Convert.FromBase64String(h[6..])).Split(':', 2);
        id = Uri.UnescapeDataString(parts[0]); secret = Uri.UnescapeDataString(parts.ElementAtOrDefault(1) ?? "");
    }
    if (id != ClientId || secret != ClientSecret) return Results.Json(new { error = "invalid_client" }, statusCode: 401);
    if (!codes.TryRemove(f["code"].ToString(), out var c) || c.Expires < DateTime.UtcNow || c.RedirectUri != f["redirect_uri"])
        return Results.Json(new { error = "invalid_grant" }, statusCode: 400);
    if (c.Challenge.Length > 0)
    {
        var computed = Base64UrlEncoder.Encode(SHA256.HashData(Encoding.ASCII.GetBytes(f["code_verifier"].ToString())));
        if (computed != c.Challenge) return Results.Json(new { error = "invalid_grant", error_description = "PKCE failed" }, statusCode: 400);
    }
    var u = users[c.User];
    var descriptor = new SecurityTokenDescriptor
    {
        Issuer = Issuer(r), Audience = ClientId, Expires = DateTime.UtcNow.AddMinutes(10),
        SigningCredentials = new SigningCredentials(key, SecurityAlgorithms.RsaSha256),
        Claims = new Dictionary<string, object> { ["sub"] = c.User, ["name"] = u.Name, ["role"] = u.Role, ["tenant"] = u.Tenant, ["nonce"] = c.Nonce },
    };
    var idToken = new JsonWebTokenHandler().CreateToken(descriptor);
    return Results.Json(new { access_token = Base64UrlEncoder.Encode(RandomNumberGenerator.GetBytes(16)), token_type = "Bearer", expires_in = 600, id_token = idToken });
});

app.MapGet("/", () => "Sample identity provider. Discovery: /.well-known/openid-configuration");
app.Run();
