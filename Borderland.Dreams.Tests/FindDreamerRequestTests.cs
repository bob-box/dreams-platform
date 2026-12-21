using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.RegularExpressions;
using Borderland.Dreams.Authorization;
using Borderland.Dreams.Controllers;
using Borderland.Dreams.Data;
using Borderland.Dreams.Enums;
using Borderland.Dreams.Models;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Borderland.Dreams.Tests;

[Collection("WebApplicationFactory")]
public sealed class FindDreamerRequestTests : IAsyncLifetime
{
    private const string FriendEmail = "friend@dreams.test";

    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("dreams-find-dreamer-tests-");
    private WebApplicationFactory<DreamController> _app = null!;
    private int _publicDreamId;
    private int _draftDreamId;

    public async Task InitializeAsync()
    {
        _app = new WebApplicationFactory<DreamController>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Testing");
            builder.ConfigureServices(services =>
            {
                services.RemoveAll<IDbContextOptionsConfiguration<ApplicationDbContext>>();
                services.AddDbContext<ApplicationDbContext>(options =>
                    options.UseSqlite($"Data Source={Path.Combine(_directory.FullName, "dreams.db")};Pooling=False"));
            });
        });
        await using var scope = _app.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().Database.EnsureCreatedAsync();
        await SeedAsync(scope.ServiceProvider);
    }

    public async Task DisposeAsync()
    {
        await _app.DisposeAsync();
        _directory.Delete(recursive: true);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("invalid-token")]
    public async Task RejectsRequestWithoutValidAntiforgeryToken(string? token)
    {
        using var client = await LogInAsync("main@dreams.test");

        using var response = await PostAsync(client, token, _draftDreamId, FriendEmail);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.DoesNotContain("Friend", await response.Content.ReadAsStringAsync());
    }

    [Theory]
    [InlineData("viewer@dreams.test", FriendEmail)]
    [InlineData("viewer@dreams.test", "unknown@dreams.test")]
    [InlineData("co@dreams.test", FriendEmail)]
    [InlineData("co@dreams.test", "unknown@dreams.test")]
    public async Task UsersWhoCannotEditDreamersGetSameAnswerForAnyEmail(string userEmail, string searchedEmail)
    {
        using var client = await LogInAsync(userEmail);

        using var response = await PostAsync(client, await GetTokenAsync(client), _publicDreamId, searchedEmail);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Contains("not allowed to add dreamers", await response.Content.ReadAsStringAsync());
    }

    [Theory]
    [InlineData("main@dreams.test")]
    [InlineData("admin@dreams.test")]
    public async Task MainDreamerAndAdminCanFindDreamerForExistingDream(string userEmail)
    {
        using var client = await LogInAsync(userEmail);

        using var response = await PostAsync(client, await GetTokenAsync(client), _draftDreamId, FriendEmail);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("Friend", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task CloudMemberCanFindDreamerWhileCreatingDream()
    {
        using var client = await LogInAsync("viewer@dreams.test");

        using var response = await PostAsync(client, await GetTokenAsync(client), 0, FriendEmail);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("Friend", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task CreatorCannotAddThemselvesWhileCreatingDream()
    {
        using var client = await LogInAsync("viewer@dreams.test");

        using var response = await PostAsync(client, await GetTokenAsync(client), 0, "viewer@dreams.test");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("already a dreamer", await response.Content.ReadAsStringAsync());
    }

    [Theory]
    [InlineData(FriendEmail)]
    [InlineData("unknown@dreams.test")]
    public async Task UserWhoHasNotJoinedCloudCannotSearchWhileCreatingDream(string searchedEmail)
    {
        using var client = await LogInAsync("outsider@dreams.test");

        using var response = await PostAsync(client, await GetTokenAsync(client), 0, searchedEmail);

        Assert.False(response.IsSuccessStatusCode);
        Assert.Contains("You have not joined this cloud", await response.Content.ReadAsStringAsync());
    }

    private async Task SeedAsync(IServiceProvider services)
    {
        var db = services.GetRequiredService<ApplicationDbContext>();
        var userManager = services.GetRequiredService<UserManager<User>>();
        var roleManager = services.GetRequiredService<RoleManager<IdentityRole>>();
        Assert.True((await roleManager.CreateAsync(new IdentityRole(Constants.AdminRole))).Succeeded);

        var cloud = new Cloud
        {
            Name = "test",
            Slug = "test",
            DreamCreatePeriodStartUtc = DateTime.UtcNow.AddDays(-1),
            DreamCreatePeriodEndUtc = DateTime.UtcNow.AddDays(1),
            DreamEditDeadlineUtc = DateTime.UtcNow.AddDays(2)
        };
        db.Cloud.Add(cloud);
        await db.SaveChangesAsync();

        async Task<User> AddUserAsync(string name, bool joinCloud = true)
        {
            var email = $"{name.ToLowerInvariant()}@dreams.test";
            var user = new User { UserName = email, Email = email, Name = name, EmailConfirmed = true };
            Assert.True((await userManager.CreateAsync(user, "password1")).Succeeded);
            if (joinCloud)
            {
                var claim = new Claim(Constants.JOINED_CLOUD_CLAIM, cloud.ID.ToString());
                Assert.True((await userManager.AddClaimAsync(user, claim)).Succeeded);
            }
            return user;
        }

        var main = await AddUserAsync("Main");
        var co = await AddUserAsync("Co");
        await AddUserAsync("Viewer");
        await AddUserAsync("Friend");
        await AddUserAsync("Outsider", joinCloud: false);
        var admin = await AddUserAsync("Admin");
        Assert.True((await userManager.AddToRoleAsync(admin, Constants.AdminRole)).Succeeded);

        // Public dreams can be read by anyone, while main dreamers can only edit dreamers of drafts
        Dream NewDream(string name, DreamStatus status) => new()
        {
            CloudID = cloud.ID,
            Name = name,
            Status = status,
            Dreamers =
            [
                new Dreamer { UserID = main.Id, IsMainDreamer = true },
                new Dreamer { UserID = co.Id, IsMainDreamer = false }
            ]
        };
        var publicDream = NewDream("Public Dream", DreamStatus.Active);
        var draftDream = NewDream("Draft Dream", DreamStatus.Draft);
        db.Dream.AddRange(publicDream, draftDream);
        await db.SaveChangesAsync();
        _publicDreamId = publicDream.ID;
        _draftDreamId = draftDream.ID;
    }

    private async Task<HttpClient> LogInAsync(string email)
    {
        const string path = "/Identity/Account/Login";
        var client = _app.CreateClient(new()
        {
            BaseAddress = new Uri("https://localhost"),
            AllowAutoRedirect = false
        });
        using var login = await client.PostAsync(path, new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["Input.Email"] = email,
            ["Input.Password"] = "password1",
            ["__RequestVerificationToken"] = ParseToken(await client.GetStringAsync(path))
        }));
        Assert.Equal(HttpStatusCode.Redirect, login.StatusCode);
        return client;
    }

    private async Task<string> GetTokenAsync(HttpClient client) =>
        ParseToken(await client.GetStringAsync($"/test/dream/details/{_publicDreamId}"));

    private static async Task<HttpResponseMessage> PostAsync(
        HttpClient client, string? token, int dreamId, string email)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/test/dream/finddreamer")
        {
            Content = JsonContent.Create(new { dreamID = dreamId, email })
        };
        if (token != null)
            request.Headers.Add("RequestVerificationToken", token);
        return await client.SendAsync(request);
    }

    private static string ParseToken(string page)
    {
        var input = Regex.Match(page, """name="__RequestVerificationToken"[^>]*value="([^"]+)\x22""");
        Assert.True(input.Success, "Expected an antiforgery token in the page.");
        return WebUtility.HtmlDecode(input.Groups[1].Value);
    }
}
