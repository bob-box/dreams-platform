using System.Globalization;
using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Borderland.Dreams.Controllers;
using Borderland.Dreams.Data;
using Borderland.Dreams.Extensions;
using Borderland.Dreams.Models;
using Hangfire;
using Hangfire.Storage.SQLite;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;

namespace Borderland.Dreams.Tests;

[Collection("WebApplicationFactory")]
public class MedskapaOidcAuthenticationTests
{
    private const string Authority = "https://medskapa.test";
    private const string ClientId = "dreams-localhost-client";
    private const string ClientSecret = "super-secret-client-value";

    [Fact]
    public async Task StartsNormallyWhenMedskapaConfigIsOmitted()
    {
        await using var harness = await OidcTestHarness.CreateAsync();

        var schemeProvider = harness.App.Services.GetRequiredService<IAuthenticationSchemeProvider>();
        Assert.Null(await schemeProvider.GetSchemeAsync(MedskapaAuthenticationDefaults.AuthenticationScheme));

        using var client = harness.CreateClient();
        using var homeResponse = await client.GetAsync("/");
        Assert.Equal(HttpStatusCode.OK, homeResponse.StatusCode);

        using var loginResponse = await client.GetAsync("/Identity/Account/Login");
        Assert.Equal(HttpStatusCode.OK, loginResponse.StatusCode);
        var loginHtml = await loginResponse.Content.ReadAsStringAsync();
        Assert.DoesNotContain("value=\"Medskapa\"", loginHtml, StringComparison.Ordinal);
        Assert.Contains("There are no external authentication services configured.", loginHtml, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(Authority, "")]
    [InlineData("", ClientId)]
    [InlineData("   ", ClientId)]
    [InlineData(Authority, "   ")]
    public async Task SkipsMedskapaSchemeWhenRequiredConfigIsIncomplete(string authority, string clientId)
    {
        var config = new Dictionary<string, string?>
        {
            [$"{MedskapaAuthenticationDefaults.ConfigurationSectionPath}:Authority"] = authority,
            [$"{MedskapaAuthenticationDefaults.ConfigurationSectionPath}:ClientId"] = clientId
        };

        await using var harness = await OidcTestHarness.CreateAsync(config);

        var schemeProvider = harness.App.Services.GetRequiredService<IAuthenticationSchemeProvider>();
        Assert.Null(await schemeProvider.GetSchemeAsync(MedskapaAuthenticationDefaults.AuthenticationScheme));

        using var client = harness.CreateClient();
        using var loginResponse = await client.GetAsync("/Identity/Account/Login");
        Assert.Equal(HttpStatusCode.OK, loginResponse.StatusCode);
        var loginHtml = await loginResponse.Content.ReadAsStringAsync();
        Assert.DoesNotContain("value=\"Medskapa\"", loginHtml, StringComparison.Ordinal);
    }

    [Fact]
    public async Task LoginChallengeRedirectsToMedskapaWithCodeAndS256Pkce()
    {
        using var mockIdp = new MockMedskapaIdpHandler(Authority, ClientId, ClientSecret);
        await using var harness = await OidcTestHarness.CreateAsync(ConfiguredMedskapaSettings(), mockIdp);

        var schemeProvider = harness.App.Services.GetRequiredService<IAuthenticationSchemeProvider>();
        var scheme = await schemeProvider.GetSchemeAsync(MedskapaAuthenticationDefaults.AuthenticationScheme);
        Assert.NotNull(scheme);
        Assert.Equal(MedskapaAuthenticationDefaults.DefaultDisplayName, scheme.DisplayName);

        using var client = harness.CreateClient();
        var loginHtml = await client.GetStringAsync("/Identity/Account/Login");
        Assert.Contains("name=\"provider\" value=\"Medskapa\"", loginHtml, StringComparison.Ordinal);

        using var challengeResponse = await StartMedskapaChallengeAsync(client, loginHtml, returnUrl: "/");
        Assert.Equal(HttpStatusCode.Redirect, challengeResponse.StatusCode);

        var authorizeUri = challengeResponse.Headers.Location!;
        Assert.StartsWith($"{Authority}/oauth/authorize", authorizeUri.AbsoluteUri, StringComparison.Ordinal);

        var query = QueryHelpers.ParseQuery(authorizeUri.Query);
        Assert.Equal(ClientId, query["client_id"].ToString());
        Assert.Equal("https://localhost/signin-oidc", query["redirect_uri"].ToString());
        Assert.Equal("code", query["response_type"].ToString());
        Assert.Equal("S256", query["code_challenge_method"].ToString());
        Assert.False(string.IsNullOrWhiteSpace(query["code_challenge"].ToString()));
        Assert.False(string.IsNullOrWhiteSpace(query["state"].ToString()));
        Assert.False(string.IsNullOrWhiteSpace(query["nonce"].ToString()));

        var scopes = query["scope"].ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(new[] { "openid", "email", "memberships" }, scopes);
        Assert.DoesNotContain("profile", scopes);
    }

    [Fact]
    public async Task SigninOidcCallbackValidatesIdTokenSavesTokensAndCompletesExternalLogin()
    {
        const string subjectId = "medskapa-sub-123";
        const string email = "dreamer@borderland.example";

        using var mockIdp = new MockMedskapaIdpHandler(Authority, ClientId, ClientSecret);
        await using var harness = await OidcTestHarness.CreateAsync(ConfiguredMedskapaSettings(), mockIdp);

        // 1. Unlinked user completes OIDC callback, receives ExternalScheme ticket with saved tokens, and sees prefilled registration form.
        using (var unlinkedClient = harness.CreateClient())
        {
            var (signinResponse, expectedChallenge) = await CompleteChallengeAndCallbackAsync(
                unlinkedClient,
                mockIdp,
                subjectId,
                email,
                returnUrl: "/");

            if (signinResponse.StatusCode != HttpStatusCode.Redirect)
            {
                Assert.Fail($"Expected Redirect but got {signinResponse.StatusCode}. Error: {harness.LastOidcError}");
            }
            Assert.Equal(HttpStatusCode.Redirect, signinResponse.StatusCode);
            var callbackRedirect = signinResponse.Headers.Location?.OriginalString;
            Assert.NotNull(callbackRedirect);
            var callbackUri = new Uri("https://localhost" + callbackRedirect);
            Assert.Equal("/Identity/Account/ExternalLogin", callbackUri.AbsolutePath, ignoreCase: true);
            Assert.Equal("Callback", QueryHelpers.ParseQuery(callbackUri.Query)["handler"].ToString());

            var tokenRequest = Assert.Single(mockIdp.TokenRequests);
            Assert.Equal("authorization_code", tokenRequest["grant_type"]);
            Assert.Equal(ClientId, tokenRequest["client_id"]);
            Assert.Equal(ClientSecret, tokenRequest["client_secret"]);
            Assert.Equal("https://localhost/signin-oidc", tokenRequest["redirect_uri"]);
            Assert.Equal(expectedChallenge, ComputeS256CodeChallenge(tokenRequest["code_verifier"]));

            var externalTicket = UnprotectExternalTicket(harness.App.Services, signinResponse);
            Assert.Equal(subjectId, externalTicket.Principal.FindFirstValue(ClaimTypes.NameIdentifier));
            Assert.Equal(email, externalTicket.Principal.FindFirstValue(ClaimTypes.Email));

            var tokens = externalTicket.Properties.GetTokens().ToDictionary(t => t.Name, t => t.Value);
            Assert.False(string.IsNullOrWhiteSpace(tokens["access_token"]));
            Assert.False(string.IsNullOrWhiteSpace(tokens["id_token"]));
            Assert.False(string.IsNullOrWhiteSpace(tokens["refresh_token"]));

            using var externalLoginPage = await unlinkedClient.GetAsync(callbackRedirect);
            Assert.Equal(HttpStatusCode.OK, externalLoginPage.StatusCode);
            var externalLoginHtml = await externalLoginPage.Content.ReadAsStringAsync();
            Assert.Contains("Associate your Medskapa account.", externalLoginHtml, StringComparison.Ordinal);
            Assert.Contains($"value=\"{email}\"", externalLoginHtml, StringComparison.Ordinal);
        }

        // 2. Existing user linked to Medskapa sub signs in to ApplicationScheme and lands on returnUrl.
        await using (var scope = harness.App.Services.CreateAsyncScope())
        {
            var userManager = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
            var linkedUser = new User
            {
                UserName = email,
                Email = email,
                Name = "Linked Dreamer",
                EmailConfirmed = true
            };
            Assert.True((await userManager.CreateAsync(linkedUser)).Succeeded);
            Assert.True((await userManager.AddLoginAsync(
                linkedUser,
                new UserLoginInfo(MedskapaAuthenticationDefaults.AuthenticationScheme, subjectId, "Medskapa"))).Succeeded);
        }

        using (var linkedClient = harness.CreateClient())
        {
            var (signinResponse, _) = await CompleteChallengeAndCallbackAsync(
                linkedClient,
                mockIdp,
                subjectId,
                email,
                returnUrl: "/Home/Privacy");

            if (signinResponse.StatusCode != HttpStatusCode.Redirect)
            {
                Assert.Fail($"Expected Redirect but got {signinResponse.StatusCode}. Error: {harness.LastOidcError}");
            }
            Assert.Equal(HttpStatusCode.Redirect, signinResponse.StatusCode);
            var callbackRedirect = signinResponse.Headers.Location?.OriginalString;
            Assert.NotNull(callbackRedirect);

            using var completeLoginResponse = await linkedClient.GetAsync(callbackRedirect);
            Assert.Equal(HttpStatusCode.Redirect, completeLoginResponse.StatusCode);
            Assert.Equal("/Home/Privacy", completeLoginResponse.Headers.Location?.OriginalString);

            var setCookies = completeLoginResponse.Headers.GetValues("Set-Cookie").ToList();
            var appCookieName = harness.App.Services.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>()
                .Get(IdentityConstants.ApplicationScheme).Cookie.Name!;
            Assert.Contains(setCookies, header => header.StartsWith($"{appCookieName}=", StringComparison.Ordinal));

            using var manageResponse = await linkedClient.GetAsync("/Identity/Account/Manage");
            Assert.Equal(HttpStatusCode.OK, manageResponse.StatusCode);
            var manageHtml = await manageResponse.Content.ReadAsStringAsync();
            Assert.Contains(email, manageHtml, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task SigninOidcRejectsInvalidTokenOrState()
    {
        using var mockIdp = new MockMedskapaIdpHandler(Authority, ClientId, ClientSecret);
        await using var harness = await OidcTestHarness.CreateAsync(ConfiguredMedskapaSettings(), mockIdp);

        // Case 1: Tampered state does not establish any Identity cookie.
        using (var client = harness.CreateClient())
        {
            var loginHtml = await client.GetStringAsync("/Identity/Account/Login");
            using var challengeResponse = await StartMedskapaChallengeAsync(client, loginHtml, returnUrl: "/");
            var query = QueryHelpers.ParseQuery(challengeResponse.Headers.Location!.Query);
            var code = mockIdp.IssueAuthorizationCode(
                "medskapa-sub-bad-state",
                "badstate@borderland.example",
                query["nonce"].ToString(),
                query["code_challenge"].ToString(),
                query["redirect_uri"].ToString());

            using var tamperedCallback = await client.GetAsync($"/signin-oidc?code={Uri.EscapeDataString(code)}&state=tampered-state");
            AssertNoIdentitySessionCookies(tamperedCallback);
            Assert.NotEqual(HttpStatusCode.Redirect, tamperedCallback.StatusCode);
            Assert.Empty(mockIdp.TokenRequests);
            Assert.Contains("Unable to unprotect the message.State", harness.LastOidcError ?? string.Empty, StringComparison.Ordinal);
        }

        // Case 2: ID token signed with an untrusted key is rejected after token exchange.
        harness.ClearLastOidcError();
        using (var client = harness.CreateClient())
        {
            mockIdp.SignWithUntrustedKey = true;
            var (invalidSignatureCallback, _) = await CompleteChallengeAndCallbackAsync(
                client,
                mockIdp,
                "medskapa-sub-bad-sig",
                "badsig@borderland.example",
                returnUrl: "/");

            AssertNoIdentitySessionCookies(invalidSignatureCallback);
            Assert.NotEqual(HttpStatusCode.Redirect, invalidSignatureCallback.StatusCode);
            Assert.Contains("IDX105", harness.LastOidcError ?? string.Empty, StringComparison.Ordinal);
        }

        // Case 3: ID token with mismatched audience is rejected.
        harness.ClearLastOidcError();
        using (var client = harness.CreateClient())
        {
            mockIdp.SignWithUntrustedKey = false;
            mockIdp.OverrideAudience = "wrong-client-id";
            var (invalidAudienceCallback, _) = await CompleteChallengeAndCallbackAsync(
                client,
                mockIdp,
                "medskapa-sub-bad-aud",
                "badaud@borderland.example",
                returnUrl: "/");

            AssertNoIdentitySessionCookies(invalidAudienceCallback);
            Assert.NotEqual(HttpStatusCode.Redirect, invalidAudienceCallback.StatusCode);
            Assert.Contains("IDX10214", harness.LastOidcError ?? string.Empty, StringComparison.Ordinal);
        }
    }

    private static Dictionary<string, string?> ConfiguredMedskapaSettings() => new()
    {
        [$"{MedskapaAuthenticationDefaults.ConfigurationSectionPath}:Authority"] = Authority,
        [$"{MedskapaAuthenticationDefaults.ConfigurationSectionPath}:ClientId"] = ClientId,
        [$"{MedskapaAuthenticationDefaults.ConfigurationSectionPath}:ClientSecret"] = ClientSecret
    };

    private static async Task<HttpResponseMessage> StartMedskapaChallengeAsync(
        HttpClient client,
        string loginHtml,
        string returnUrl)
    {
        var token = ExtractExternalLoginAntiforgeryToken(loginHtml);
        return await client.PostAsync(
            $"/Identity/Account/ExternalLogin?returnUrl={Uri.EscapeDataString(returnUrl)}",
            new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["provider"] = MedskapaAuthenticationDefaults.AuthenticationScheme,
                ["__RequestVerificationToken"] = token
            }));
    }

    private static async Task<(HttpResponseMessage CallbackResponse, string CodeChallenge)> CompleteChallengeAndCallbackAsync(
        HttpClient client,
        MockMedskapaIdpHandler mockIdp,
        string subjectId,
        string email,
        string returnUrl)
    {
        var loginHtml = await client.GetStringAsync("/Identity/Account/Login");
        using var challengeResponse = await StartMedskapaChallengeAsync(client, loginHtml, returnUrl);
        Assert.Equal(HttpStatusCode.Redirect, challengeResponse.StatusCode);

        var query = QueryHelpers.ParseQuery(challengeResponse.Headers.Location!.Query);
        var state = query["state"].ToString();
        var nonce = query["nonce"].ToString();
        var codeChallenge = query["code_challenge"].ToString();
        var redirectUri = query["redirect_uri"].ToString();

        var code = mockIdp.IssueAuthorizationCode(subjectId, email, nonce, codeChallenge, redirectUri);
        var callbackResponse = await client.GetAsync(
            $"/signin-oidc?code={Uri.EscapeDataString(code)}&state={Uri.EscapeDataString(state)}");

        return (callbackResponse, codeChallenge);
    }

    private static string ExtractExternalLoginAntiforgeryToken(string html)
    {
        var formMatch = Regex.Match(
            html,
            """<form\b[^>]*\bid="external-account"[^>]*>.*?</form>""",
            RegexOptions.Singleline);
        Assert.True(formMatch.Success, "Expected #external-account form in Login HTML.");

        var tokenMatch = Regex.Match(
            formMatch.Value,
            """name="__RequestVerificationToken"[^>]*value="([^"]+)\x22""");
        Assert.True(tokenMatch.Success, "Expected antiforgery token inside #external-account form.");
        return WebUtility.HtmlDecode(tokenMatch.Groups[1].Value);
    }

    private static AuthenticationTicket UnprotectExternalTicket(IServiceProvider services, HttpResponseMessage response)
    {
        var options = services.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>()
            .Get(IdentityConstants.ExternalScheme);
        var cookiePrefix = $"{options.Cookie.Name}=";

        Assert.True(response.Headers.TryGetValues("Set-Cookie", out var setCookies));
        var externalCookieHeader = setCookies.FirstOrDefault(
            header => header.StartsWith(cookiePrefix, StringComparison.Ordinal));
        Assert.True(externalCookieHeader is not null, $"Missing external cookie '{cookiePrefix}'. Set-Cookie headers: {string.Join(" | ", setCookies)}");

        var encodedValue = externalCookieHeader.Split(';', 2)[0]
            .Substring(cookiePrefix.Length);
        var cookieValue = WebUtility.UrlDecode(encodedValue);

        var ticket = options.TicketDataFormat.Unprotect(cookieValue);
        Assert.NotNull(ticket);
        return ticket;
    }

    private static void AssertNoIdentitySessionCookies(HttpResponseMessage response)
    {
        if (!response.Headers.TryGetValues("Set-Cookie", out var setCookies))
        {
            return;
        }

        foreach (var cookie in setCookies)
        {
            Assert.DoesNotContain("Identity.External=", cookie, StringComparison.Ordinal);
            Assert.DoesNotContain("Identity.Application=", cookie, StringComparison.Ordinal);
        }
    }

    private static string ComputeS256CodeChallenge(string codeVerifier)
    {
        var hash = SHA256.HashData(Encoding.ASCII.GetBytes(codeVerifier));
        return Base64UrlEncoder.Encode(hash);
    }

    private sealed class OidcTestHarness : IAsyncDisposable
    {
        private readonly DirectoryInfo _directory;
        private readonly WebApplicationFactory<HomeController> _rootFactory;

        public WebApplicationFactory<HomeController> App { get; }
        public string? LastOidcError { get; private set; }

        public void ClearLastOidcError() => LastOidcError = null;

        private OidcTestHarness(
            DirectoryInfo directory,
            WebApplicationFactory<HomeController> rootFactory,
            WebApplicationFactory<HomeController> app)
        {
            _directory = directory;
            _rootFactory = rootFactory;
            App = app;
        }

        public static async Task<OidcTestHarness> CreateAsync(
            IDictionary<string, string?>? configurationOverrides = null,
            HttpMessageHandler? backchannelHandler = null)
        {
            var directory = Directory.CreateTempSubdirectory("dreams-oidc-tests-");
            var rootFactory = new WebApplicationFactory<HomeController>();
            OidcTestHarness? harnessRef = null;
            var app = rootFactory.WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment("Testing");
                if (configurationOverrides is not null)
                {
                    foreach (var (key, value) in configurationOverrides)
                    {
                        builder.UseSetting(key, value);
                    }
                }

                builder.ConfigureServices(services =>
                {
                    services.RemoveAll<IDbContextOptionsConfiguration<ApplicationDbContext>>();
                    services.AddDbContext<ApplicationDbContext>(options =>
                        options.UseSqlite($"Data Source={Path.Combine(directory.FullName, "dreams.db")};Pooling=False"));
                    services.RemoveAll<JobStorage>();
                    services.AddSingleton<JobStorage>(_ => new SQLiteStorage(
                        Path.Combine(directory.FullName, "hangfire.db"),
                        new SQLiteStorageOptions { PoolSize = 0 }));

                    if (backchannelHandler is not null)
                    {
                        services.Configure<OpenIdConnectOptions>(
                            MedskapaAuthenticationDefaults.AuthenticationScheme,
                            options =>
                            {
                                options.BackchannelHttpHandler = backchannelHandler;
                                options.Events.OnAuthenticationFailed = ctx =>
                                {
                                    if (harnessRef is not null) harnessRef.LastOidcError = ctx.Exception.ToString();
                                    return Task.CompletedTask;
                                };
                                options.Events.OnRemoteFailure = ctx =>
                                {
                                    if (harnessRef is not null) harnessRef.LastOidcError ??= ctx.Failure?.ToString();
                                    return Task.CompletedTask;
                                };
                            });
                    }
                });
            });

            await using var scope = app.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            await db.Database.MigrateAsync();

            harnessRef = new OidcTestHarness(directory, rootFactory, app);
            return harnessRef;
        }

        public HttpClient CreateClient() => App.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"),
            AllowAutoRedirect = false
        });

        public async ValueTask DisposeAsync()
        {
            await App.DisposeAsync();
            await _rootFactory.DisposeAsync();
            _directory.Delete(recursive: true);
        }
    }

    private sealed class MockMedskapaIdpHandler : HttpMessageHandler
    {
        private readonly string _authority;
        private readonly string _clientId;
        private readonly string _clientSecret;
        private readonly RSA _rsa = RSA.Create(2048);
        private readonly RSA _untrustedRsa = RSA.Create(2048);
        private readonly RsaSecurityKey _signingKey;
        private readonly RsaSecurityKey _untrustedSigningKey;
        private readonly Dictionary<string, PendingAuthorizationCode> _codes = new();
        private int _codeCounter;

        public bool SignWithUntrustedKey { get; set; }
        public string? OverrideAudience { get; set; }
        public List<Dictionary<string, string>> TokenRequests { get; } = new();

        public MockMedskapaIdpHandler(string authority, string clientId, string clientSecret)
        {
            _authority = authority.TrimEnd('/');
            _clientId = clientId;
            _clientSecret = clientSecret;
            _signingKey = new RsaSecurityKey(_rsa) { KeyId = "medskapa-test-key-1" };
            _untrustedSigningKey = new RsaSecurityKey(_untrustedRsa) { KeyId = "medskapa-test-key-1" };
        }

        public string IssueAuthorizationCode(
            string subjectId,
            string email,
            string nonce,
            string codeChallenge,
            string redirectUri)
        {
            var code = $"auth-code-{Interlocked.Increment(ref _codeCounter)}";
            _codes[code] = new PendingAuthorizationCode(subjectId, email, nonce, codeChallenge, redirectUri);
            return code;
        }

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            var path = request.RequestUri?.AbsolutePath;
            if (request.Method == HttpMethod.Get && path == "/.well-known/openid-configuration")
            {
                return JsonResponse(HttpStatusCode.OK, new
                {
                    issuer = _authority,
                    authorization_endpoint = $"{_authority}/oauth/authorize",
                    token_endpoint = $"{_authority}/oauth/token",
                    jwks_uri = $"{_authority}/oauth/jwks",
                    response_types_supported = new[] { "code" },
                    subject_types_supported = new[] { "public" },
                    id_token_signing_alg_values_supported = new[] { "RS256" },
                    code_challenge_methods_supported = new[] { "S256" },
                    scopes_supported = new[] { "openid", "email", "memberships" }
                });
            }

            if (request.Method == HttpMethod.Get && path == "/oauth/jwks")
            {
                var publicJwk = JsonWebKeyConverter.ConvertFromRSASecurityKey(_signingKey);
                return JsonResponse(HttpStatusCode.OK, new
                {
                    keys = new[]
                    {
                        new
                        {
                            kty = publicJwk.Kty,
                            use = "sig",
                            kid = publicJwk.Kid,
                            alg = "RS256",
                            n = publicJwk.N,
                            e = publicJwk.E
                        }
                    }
                });
            }

            if (request.Method == HttpMethod.Post && path == "/oauth/token")
            {
                var body = await request.Content!.ReadAsStringAsync(cancellationToken);
                var form = QueryHelpers.ParseQuery(body)
                    .ToDictionary(kvp => kvp.Key, kvp => kvp.Value.ToString());
                TokenRequests.Add(form);

                if (!form.TryGetValue("grant_type", out var grantType) ||
                    grantType != "authorization_code" ||
                    !form.TryGetValue("code", out var code) ||
                    !_codes.Remove(code, out var pending) ||
                    !form.TryGetValue("client_id", out var clientId) ||
                    clientId != _clientId ||
                    !form.TryGetValue("client_secret", out var clientSecret) ||
                    clientSecret != _clientSecret ||
                    !form.TryGetValue("redirect_uri", out var redirectUri) ||
                    redirectUri != pending.RedirectUri ||
                    !form.TryGetValue("code_verifier", out var codeVerifier) ||
                    ComputeS256CodeChallenge(codeVerifier) != pending.CodeChallenge)
                {
                    return JsonResponse(HttpStatusCode.BadRequest, new { error = "invalid_grant" });
                }

                var now = DateTime.UtcNow;
                var signingCredentials = new SigningCredentials(
                    SignWithUntrustedKey ? _untrustedSigningKey : _signingKey,
                    SecurityAlgorithms.RsaSha256);

                var token = new JwtSecurityToken(
                    issuer: _authority,
                    audience: OverrideAudience ?? _clientId,
                    claims: new[]
                    {
                        new Claim(JwtRegisteredClaimNames.Sub, pending.SubjectId),
                        new Claim(JwtRegisteredClaimNames.Email, pending.Email),
                        new Claim(JwtRegisteredClaimNames.Nonce, pending.Nonce),
                        new Claim(JwtRegisteredClaimNames.Iat, EpochTime.GetIntDate(now).ToString(CultureInfo.InvariantCulture), ClaimValueTypes.Integer64)
                    },
                    notBefore: now.AddMinutes(-1),
                    expires: now.AddMinutes(5),
                    signingCredentials: signingCredentials);

                var idToken = new JwtSecurityTokenHandler().WriteToken(token);
                return JsonResponse(HttpStatusCode.OK, new
                {
                    token_type = "Bearer",
                    access_token = $"mock-access-token-{code}",
                    refresh_token = $"mock-refresh-token-{code}",
                    expires_in = 3600,
                    id_token = idToken
                });
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }

        private static HttpResponseMessage JsonResponse(HttpStatusCode statusCode, object payload) => new(statusCode)
        {
            Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json")
        };

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _rsa.Dispose();
                _untrustedRsa.Dispose();
            }

            base.Dispose(disposing);
        }

        private sealed record PendingAuthorizationCode(
            string SubjectId,
            string Email,
            string Nonce,
            string CodeChallenge,
            string RedirectUri);
    }
}
