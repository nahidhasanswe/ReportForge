using System.Net;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;

namespace AspNet.Core.ReportForge.Authentication.Tests;

public class ApiKeySchemeTests
{
    private static Task<AuthHost> Start(Action<ReportForgeAuthenticationOptions>? options = null) => AuthHost.StartAsync(
        auth => auth.AddApiKey(k => k.Keys.Add(new ApiKeyEntry
        {
            Name = "ci", Key = ApiKeyHasher.Hash("secret-1"), Tenant = "acme", Roles = ["reports"],
        })),
        options);

    private static async Task<HttpResponseMessage> Get(AuthHost host, string path, string? key, string header = "X-Api-Key")
    {
        var request = new HttpRequestMessage(HttpMethod.Get, path);
        if (key is not null) request.Headers.Add(header, key);
        return await host.Client.SendAsync(request);
    }

    [Fact]
    public async Task A_valid_key_signs_in_with_its_owner_tenant_and_roles()
    {
        await using var host = await Start();
        using var response = await Get(host, "/whoami", "secret-1");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        Assert.Contains("apikey:ci", body);
        Assert.Contains("acme", body);
        Assert.Contains("reports", body);
    }

    [Theory]
    [InlineData("wrong")]
    [InlineData("secret-")]
    [InlineData("SECRET-1")]
    public async Task A_wrong_key_is_unauthorized(string key)
    {
        await using var host = await Start();
        using var response = await Get(host, "/whoami", key);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task No_key_is_unauthorized_and_the_stored_hash_is_not_a_key()
    {
        await using var host = await Start();
        Assert.Equal(HttpStatusCode.Unauthorized, (await Get(host, "/whoami", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Get(host, "/whoami", ApiKeyHasher.Hash("secret-1"))).StatusCode);
    }

    [Fact]
    public async Task The_key_in_the_query_string_is_ignored_unless_allowed()
    {
        await using var closed = await Start();
        Assert.Equal(401, await closed.Status("/whoami?api_key=secret-1"));

        await using var open = await Start(o => o.AllowApiKeyInQueryString = true);
        Assert.Equal(200, await open.Status("/whoami?api_key=secret-1"));
    }

    [Fact]
    public async Task Two_key_headers_are_refused()
    {
        await using var host = await Start();
        var request = new HttpRequestMessage(HttpMethod.Get, "/whoami");
        request.Headers.Add("X-Api-Key", ["secret-1", "secret-1"]);
        using var response = await host.Client.SendAsync(request);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Plain_keys_work_when_hashing_is_off_and_a_malformed_hash_matches_nothing()
    {
        await using var plain = await AuthHost.StartAsync(
            auth => auth.AddApiKey(k => k.Keys.Add(new ApiKeyEntry { Name = "dev", Key = "plain" })),
            o => o.HashApiKeys = false);
        Assert.Equal(HttpStatusCode.OK, (await Get(plain, "/whoami", "plain")).StatusCode);

        await using var bad = await AuthHost.StartAsync(
            auth => auth.AddApiKey(k => k.Keys.Add(new ApiKeyEntry { Name = "dev", Key = "plain" })));
        Assert.Equal(HttpStatusCode.Unauthorized, (await Get(bad, "/whoami", "plain")).StatusCode);
    }

    [Fact]
    public async Task A_custom_validator_replaces_the_configuration_one()
    {
        await using var host = await AuthHost.StartAsync(auth => auth.AddApiKey<OnlyKeyIsOpen>());
        Assert.Equal(HttpStatusCode.OK, (await Get(host, "/whoami", "open")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Get(host, "/whoami", "closed")).StatusCode);
    }

    private sealed class OnlyKeyIsOpen : IApiKeyValidator
    {
        public Task<ApiKeyValidationResult> ValidateAsync(string apiKey, CancellationToken cancellationToken) =>
            Task.FromResult(apiKey == "open" ? ApiKeyValidationResult.Success("custom") : ApiKeyValidationResult.Fail());
    }

    [Fact]
    public void The_hasher_gives_lowercase_sha256_hex()
    {
        Assert.Equal("2bb80d537b1da3e38bd30361aa855686bde0eacd7162fef6a25fe97bf527a25b", ApiKeyHasher.Hash("secret"));
    }
}

public class BasicSchemeTests
{
    private static Task<AuthHost> Start(bool insecure = true) => AuthHost.StartAsync(
        auth => auth.AddBasic(new StaticBasicCredentialValidator().Add("u", "p", "reports")),
        o => o.AllowInsecureBasicAuth = insecure);

    private static Task<HttpResponseMessage> Get(AuthHost host, string path, string? raw)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, path);
        if (raw is not null) request.Headers.TryAddWithoutValidation("Authorization", raw);
        return host.Client.SendAsync(request);
    }

    private static string Basic(string credentials) => "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes(credentials));

    [Fact]
    public async Task Good_credentials_sign_in()
    {
        await using var host = await Start();
        using var response = await Get(host, "/whoami", Basic("u:p"));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Theory]
    [InlineData("u:wrong")]
    [InlineData("nobody:p")]
    [InlineData("U:p")]
    [InlineData(":p")]
    [InlineData("nocolon")]
    public async Task Bad_credentials_are_unauthorized_with_a_basic_challenge(string credentials)
    {
        await using var host = await Start();
        using var response = await Get(host, "/whoami", Basic(credentials));
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Contains(response.Headers.WwwAuthenticate, h => h.Scheme == "Basic");
    }

    [Fact]
    public async Task A_password_may_contain_colons()
    {
        await using var host = await AuthHost.StartAsync(
            auth => auth.AddBasic(new StaticBasicCredentialValidator().Add("u", "a:b")), o => o.AllowInsecureBasicAuth = true);
        Assert.Equal(HttpStatusCode.OK, (await Get(host, "/whoami", Basic("u:a:b"))).StatusCode);
    }

    [Fact]
    public async Task Plain_http_is_refused_unless_allowed()
    {
        await using var host = await Start(insecure: false);
        using var response = await Get(host, "/whoami", Basic("u:p"));
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Theory]
    [InlineData("Basic !!!not-base64")]
    [InlineData("Basic ")]
    [InlineData("Basic /w==")] // invalid UTF-8
    public async Task Malformed_headers_are_unauthorized(string raw)
    {
        await using var host = await Start();
        using var response = await Get(host, "/whoami", raw);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task An_oversized_header_is_not_even_tried()
    {
        await using var host = await Start();
        using var response = await Get(host, "/whoami", Basic("u:" + new string('x', 5000)));
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task The_static_validator_returns_the_roles_it_was_given()
    {
        var principal = await new StaticBasicCredentialValidator().Add("u", "p", "a", "b").ValidateAsync("u", "p", default);
        Assert.NotNull(principal);
        Assert.True(principal.IsInRole("a") && principal.IsInRole("b"));
        Assert.Null(await new StaticBasicCredentialValidator().ValidateAsync("u", "p", default));
    }
}

public class JwtSchemeTests
{
    private static readonly SymmetricSecurityKey Key = new(Encoding.UTF8.GetBytes("0123456789-0123456789-0123456789-ab"));

    private static Task<AuthHost> Start() => AuthHost.StartAsync(auth => auth.AddJwtBearer(o =>
    {
        o.TokenValidationParameters.IssuerSigningKey = Key;
        o.TokenValidationParameters.ValidIssuer = "https://idp.test";
        o.TokenValidationParameters.ValidAudience = "reportforge";
    }));

    private static string Token(
        string issuer = "https://idp.test", string audience = "reportforge", DateTime? expires = null,
        SecurityKey? key = null, string subject = "user-1")
    {
        var descriptor = new SecurityTokenDescriptor
        {
            Issuer = issuer,
            Audience = audience,
            Expires = expires ?? DateTime.UtcNow.AddMinutes(10),
            NotBefore = (expires ?? DateTime.UtcNow.AddMinutes(10)).AddMinutes(-20),
            SigningCredentials = new SigningCredentials(key ?? Key, SecurityAlgorithms.HmacSha256),
            Claims = new Dictionary<string, object> { ["sub"] = subject, ["role"] = new[] { "reports" }, ["tenant"] = "acme" },
        };
        return new JsonWebTokenHandler().CreateToken(descriptor);
    }

    private static async Task<HttpResponseMessage> Get(AuthHost host, string? token)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, "/whoami");
        if (token is not null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return await host.Client.SendAsync(request);
    }

    [Fact]
    public async Task A_valid_token_signs_in_with_sub_tenant_and_role()
    {
        await using var host = await Start();
        using var response = await Get(host, Token());
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Contains("user-1", json.RootElement.GetProperty("userId").GetString());
        Assert.Equal("acme", json.RootElement.GetProperty("tenant").GetString());
    }

    [Fact]
    public async Task Tokens_that_are_wrong_in_any_way_are_unauthorized()
    {
        await using var host = await Start();
        var otherKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes("another-key-another-key-another-key-xx"));
        Assert.Equal(HttpStatusCode.Unauthorized, (await Get(host, Token(issuer: "https://evil.test"))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Get(host, Token(audience: "other"))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Get(host, Token(expires: DateTime.UtcNow.AddMinutes(-10)))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Get(host, Token(key: otherKey))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Get(host, "not.a.jwt")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Get(host, null)).StatusCode);
    }

    [Fact]
    public async Task An_unsigned_token_is_refused()
    {
        await using var host = await Start();
        static string B64(string s) => Base64UrlEncoder.Encode(s);
        var unsigned = $"{B64("{\"alg\":\"none\",\"typ\":\"JWT\"}")}.{B64("{\"sub\":\"x\",\"iss\":\"https://idp.test\",\"aud\":\"reportforge\"}")}.";
        Assert.Equal(HttpStatusCode.Unauthorized, (await Get(host, unsigned)).StatusCode);
    }

    [Fact]
    public async Task Startup_fails_when_nothing_says_how_to_validate_tokens()
    {
        var ex = await Assert.ThrowsAnyAsync<Exception>(() => AuthHost.StartAsync(auth => auth.AddJwtBearer(_ => { })));
        Assert.Contains("Authority", ex.ToString());
    }

    [Fact]
    public async Task Startup_fails_when_validation_is_switched_off()
    {
        var ex = await Assert.ThrowsAnyAsync<Exception>(() => AuthHost.StartAsync(auth => auth.AddJwtBearer(o =>
        {
            o.TokenValidationParameters.IssuerSigningKey = Key;
            o.TokenValidationParameters.ValidateAudience = false;
        })));
        Assert.Contains("must stay on", ex.ToString());
    }
}

public class OpenIdConnectSchemeTests
{
    [Fact]
    public async Task Startup_fails_without_the_cookie_scheme()
    {
        var ex = await Assert.ThrowsAnyAsync<Exception>(() => AuthHost.StartAsync(auth => auth.AddOpenIdConnect(Configure)));
        Assert.Contains("AddCookie", ex.ToString());
    }

    [Fact]
    public async Task Cookie_and_oidc_start_in_either_order()
    {
        await using var a = await AuthHost.StartAsync(auth => auth.AddCookie().AddOpenIdConnect(Configure));
        await using var b = await AuthHost.StartAsync(auth => auth.AddOpenIdConnect(Configure).AddCookie());
        Assert.NotEqual(200, await a.Status("/studio"));
    }

    private static void Configure(OpenIdConnectOptions o)
    {
        o.Authority = "https://idp.test";
        o.ClientId = "reportforge";
        o.Configuration = new OpenIdConnectConfiguration { Issuer = "https://idp.test", AuthorizationEndpoint = "https://idp.test/authorize" };
    }
}

public class AutoSchemeRoutingTests
{
    [Fact]
    public async Task Each_credential_goes_to_its_own_scheme()
    {
        await using var host = await AuthHost.StartAsync(auth => auth
            .AddApiKey(k => k.Keys.Add(new ApiKeyEntry { Name = "ci", Key = ApiKeyHasher.Hash("k") }))
            .AddBasic(new StaticBasicCredentialValidator().Add("u", "p"))
            .AddJwtBearer(o =>
            {
                o.TokenValidationParameters.IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes("0123456789-0123456789-0123456789-ab"));
                o.TokenValidationParameters.ValidIssuer = "i";
                o.TokenValidationParameters.ValidAudience = "a";
            }),
            o => o.AllowInsecureBasicAuth = true);

        async Task<int> Status(string header, string value)
        {
            var request = new HttpRequestMessage(HttpMethod.Get, "/whoami");
            request.Headers.TryAddWithoutValidation(header, value);
            using var response = await host.Client.SendAsync(request);
            return (int)response.StatusCode;
        }

        Assert.Equal(200, await Status("X-Api-Key", "k"));
        Assert.Equal(200, await Status("Authorization", "Basic " + Convert.ToBase64String("u:p"u8.ToArray())));
        Assert.Equal(401, await Status("Authorization", "Bearer garbage"));
        Assert.Equal(401, await Status("Authorization", "Basic " + Convert.ToBase64String("u:bad"u8.ToArray())));
        Assert.Equal(401, await Status("X-Api-Key", "bad"));
    }
}
