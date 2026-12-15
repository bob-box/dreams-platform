using System.Net;
using System.Security.Claims;
using System.Text.RegularExpressions;
using Borderland.Dreams.Authorization;
using Borderland.Dreams.Authorization.Dream;
using Borderland.Dreams.Controllers;
using Borderland.Dreams.Data;
using Borderland.Dreams.Enums;
using Borderland.Dreams.Interfaces;
using Borderland.Dreams.Models;
using Borderland.Dreams.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Borderland.Dreams.Tests;

[Collection("WebApplicationFactory")]
public class FavoriteDreamTests
{
    [Fact]
    public async Task SetFavoriteIsIdempotentAndHandlesRepeatSaveOrRemove()
    {
        await using var db = await FavoriteTestDatabase.CreateAsync();
        var user = await db.CreateUserAsync("saver@dreams.com", "Saver");
        var cloud = await db.CreateCloudAsync("Cloud One", "cloud-one");
        var dreamer = await db.CreateUserAsync("dreamer@dreams.com", "Dreamer");
        var dream = await db.CreateDreamAsync(cloud, dreamer.Id, "Public Dream", DreamStatus.Active);

        using var scope = db.CreateScope();
        var service = scope.ServiceProvider.GetRequiredService<IFavoriteDreamService>();
        var principal = CreatePrincipal(user.Id);

        // Removing when not favorited is a clean no-op.
        var removeMissing = await service.SetFavoriteAsync(cloud.ID, dream.ID, user.Id, principal, isFavorite: false);
        Assert.Equal(FavoriteDreamServiceStatus.Success, removeMissing.Status);
        Assert.False(await service.IsFavoritedAsync(dream.ID, user.Id));

        // Saving twice is idempotent and creates only one row.
        var firstSave = await service.SetFavoriteAsync(cloud.ID, dream.ID, user.Id, principal, isFavorite: true);
        var secondSave = await service.SetFavoriteAsync(cloud.ID, dream.ID, user.Id, principal, isFavorite: true);
        Assert.Equal(FavoriteDreamServiceStatus.Success, firstSave.Status);
        Assert.Equal(FavoriteDreamServiceStatus.Success, secondSave.Status);
        Assert.True(await service.IsFavoritedAsync(dream.ID, user.Id));

        var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Assert.Equal(1, await context.FavoriteDream.CountAsync(f => f.UserID == user.Id && f.DreamID == dream.ID));

        // Removing twice is idempotent.
        var firstRemove = await service.SetFavoriteAsync(cloud.ID, dream.ID, user.Id, principal, isFavorite: false);
        var secondRemove = await service.SetFavoriteAsync(cloud.ID, dream.ID, user.Id, principal, isFavorite: false);
        Assert.Equal(FavoriteDreamServiceStatus.Success, firstRemove.Status);
        Assert.Equal(FavoriteDreamServiceStatus.Success, secondRemove.Status);
        Assert.False(await service.IsFavoritedAsync(dream.ID, user.Id));
        Assert.Equal(0, await context.FavoriteDream.CountAsync());
    }

    [Fact]
    public async Task SetFavoriteHandlesConcurrentSavesWithoutDuplicates()
    {
        await using var db = await FavoriteTestDatabase.CreateAsync();
        var user = await db.CreateUserAsync("concurrent@dreams.com", "Concurrent");
        var cloud = await db.CreateCloudAsync("Cloud One", "cloud-one");
        var dreamer = await db.CreateUserAsync("dreamer@dreams.com", "Dreamer");
        var dream = await db.CreateDreamAsync(cloud, dreamer.Id, "Concurrent Dream", DreamStatus.Active);

        var tasks = Enumerable.Range(0, 4).Select(async _ =>
        {
            using var scope = db.CreateScope();
            var service = scope.ServiceProvider.GetRequiredService<IFavoriteDreamService>();
            return await service.SetFavoriteAsync(cloud.ID, dream.ID, user.Id, CreatePrincipal(user.Id), isFavorite: true);
        });

        var results = await Task.WhenAll(tasks);
        Assert.All(results, r => Assert.Equal(FavoriteDreamServiceStatus.Success, r.Status));

        using var verifyScope = db.CreateScope();
        var context = verifyScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Assert.Equal(1, await context.FavoriteDream.CountAsync(f => f.UserID == user.Id && f.DreamID == dream.ID));
    }

    [Fact]
    public async Task SetFavoriteEnforcesReadAuthorizationAndCloudScopeWithoutMembershipRequirement()
    {
        await using var db = await FavoriteTestDatabase.CreateAsync();
        var outsider = await db.CreateUserAsync("outsider@dreams.com", "Outsider");
        var dreamer = await db.CreateUserAsync("dreamer@dreams.com", "Dreamer");
        var admin = await db.CreateUserAsync("admin@dreams.com", "Admin");

        var cloud1 = await db.CreateCloudAsync("Cloud One", "cloud-one");
        var cloud2 = await db.CreateCloudAsync("Cloud Two", "cloud-two");
        var publicDream = await db.CreateDreamAsync(cloud1, dreamer.Id, "Public Dream", DreamStatus.ReadyForFunding);
        var draftDream = await db.CreateDreamAsync(cloud1, dreamer.Id, "Draft Dream", DreamStatus.Draft);
        var hiddenDream = await db.CreateDreamAsync(cloud1, dreamer.Id, "Hidden Dream", DreamStatus.Hidden);

        using var scope = db.CreateScope();
        var service = scope.ServiceProvider.GetRequiredService<IFavoriteDreamService>();

        // Non-member (no JOINED_CLOUD_CLAIM) can favorite a public dream.
        var publicResult = await service.SetFavoriteAsync(cloud1.ID, publicDream.ID, outsider.Id, CreatePrincipal(outsider.Id), true);
        Assert.Equal(FavoriteDreamServiceStatus.Success, publicResult.Status);

        // Non-dreamer non-admin cannot favorite Draft or Hidden dreams (neither save nor remove).
        Assert.Equal(FavoriteDreamServiceStatus.NotAllowed,
            (await service.SetFavoriteAsync(cloud1.ID, draftDream.ID, outsider.Id, CreatePrincipal(outsider.Id), true)).Status);
        Assert.Equal(FavoriteDreamServiceStatus.NotAllowed,
            (await service.SetFavoriteAsync(cloud1.ID, hiddenDream.ID, outsider.Id, CreatePrincipal(outsider.Id), true)).Status);
        Assert.Equal(FavoriteDreamServiceStatus.NotAllowed,
            (await service.SetFavoriteAsync(cloud1.ID, draftDream.ID, outsider.Id, CreatePrincipal(outsider.Id), false)).Status);

        // Dreamer can favorite their own Draft dream; Admin can favorite Hidden dream.
        Assert.Equal(FavoriteDreamServiceStatus.Success,
            (await service.SetFavoriteAsync(cloud1.ID, draftDream.ID, dreamer.Id, CreatePrincipal(dreamer.Id), true)).Status);
        Assert.Equal(FavoriteDreamServiceStatus.Success,
            (await service.SetFavoriteAsync(cloud1.ID, hiddenDream.ID, admin.Id, CreatePrincipal(admin.Id, Constants.AdminRole), true)).Status);

        // Mismatched Cloud returns NotFound.
        Assert.Equal(FavoriteDreamServiceStatus.NotFound,
            (await service.SetFavoriteAsync(cloud2.ID, publicDream.ID, outsider.Id, CreatePrincipal(outsider.Id), true)).Status);
    }

    [Fact]
    public async Task GetFavoritesFiltersDeletedAndPrivateDreamsOrdersNewestFirstAndProducesNoAuditLog()
    {
        await using var db = await FavoriteTestDatabase.CreateAsync();
        var user = await db.CreateUserAsync("viewer@dreams.com", "Viewer");
        var otherUser = await db.CreateUserAsync("other@dreams.com", "Other");
        var dreamer = await db.CreateUserAsync("dreamer@dreams.com", "Dreamer");

        var cloud1 = await db.CreateCloudAsync("Cloud Alpha", "cloud-alpha");
        var cloud2 = await db.CreateCloudAsync("Cloud Beta", "cloud-beta");
        var dream1 = await db.CreateDreamAsync(cloud1, dreamer.Id, "First Dream", DreamStatus.Active);
        var dream2 = await db.CreateDreamAsync(cloud2, dreamer.Id, "Second Dream", DreamStatus.PartiallyFunded);
        var userOwnDraft = await db.CreateDreamAsync(cloud1, user.Id, "My Draft Dream", DreamStatus.Draft);

        int auditCountBefore;
        using (var scope = db.CreateScope())
        {
            var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            auditCountBefore = await context.AuditLog.CountAsync();
        }

        using (var scope = db.CreateScope())
        {
            var service = scope.ServiceProvider.GetRequiredService<IFavoriteDreamService>();
            var principal = CreatePrincipal(user.Id);

            db.Clock.UtcNow = new DateTime(2026, 12, 1, 10, 0, 0, DateTimeKind.Utc);
            await service.SetFavoriteAsync(cloud1.ID, dream1.ID, user.Id, principal, true);

            db.Clock.UtcNow = new DateTime(2026, 12, 1, 12, 30, 0, DateTimeKind.Utc);
            await service.SetFavoriteAsync(cloud2.ID, dream2.ID, user.Id, principal, true);

            db.Clock.UtcNow = new DateTime(2026, 12, 1, 14, 0, 0, DateTimeKind.Utc);
            await service.SetFavoriteAsync(cloud1.ID, userOwnDraft.ID, user.Id, principal, true);

            // Other user favorites dream1 as well; must remain isolated.
            await service.SetFavoriteAsync(cloud1.ID, dream1.ID, otherUser.Id, CreatePrincipal(otherUser.Id), true);
        }

        // Verify AuditLog has zero new entries for FavoriteDream operations.
        using (var scope = db.CreateScope())
        {
            var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            Assert.Equal(auditCountBefore, await context.AuditLog.CountAsync());

            var service = scope.ServiceProvider.GetRequiredService<IFavoriteDreamService>();
            var list = await service.GetFavoritesForUserAsync(user.Id, isAdmin: false);
            Assert.Equal(["My Draft Dream", "Second Dream", "First Dream"], list.Select(f => f.DreamName).ToArray());
            Assert.Equal(new DateTime(2026, 12, 1, 15, 0, 0), list[0].FavoritedAt); // +1h ToLocal stub
            Assert.Equal("cloud-beta", list[1].CloudSlug);

            // Transition dream1 to Hidden: excluded for non-dreamer, visible for admin.
            var trackedDream1 = await context.Dream.SingleAsync(d => d.ID == dream1.ID);
            trackedDream1.Status = DreamStatus.Hidden;
            await context.SaveChangesAsync();

            var afterHidden = await service.GetFavoritesForUserAsync(user.Id, isAdmin: false);
            Assert.Equal(["My Draft Dream", "Second Dream"], afterHidden.Select(f => f.DreamName).ToArray());
            var asAdmin = await service.GetFavoritesForUserAsync(user.Id, isAdmin: true);
            Assert.Equal(["My Draft Dream", "Second Dream", "First Dream"], asAdmin.Select(f => f.DreamName).ToArray());

            // Soft-delete dream2: excluded from list; restoring brings it back.
            var trackedDream2 = await context.Dream.SingleAsync(d => d.ID == dream2.ID);
            trackedDream2.IsDeleted = true;
            await context.SaveChangesAsync();

            Assert.Equal(["My Draft Dream"], (await service.GetFavoritesForUserAsync(user.Id, isAdmin: false)).Select(f => f.DreamName).ToArray());

            trackedDream2.IsDeleted = false;
            await context.SaveChangesAsync();
            Assert.Equal(["My Draft Dream", "Second Dream"], (await service.GetFavoritesForUserAsync(user.Id, isAdmin: false)).Select(f => f.DreamName).ToArray());

            // Soft-delete cloud2: dream2 is excluded even though dream2.IsDeleted is false.
            var trackedCloud2 = await context.Cloud.SingleAsync(c => c.ID == cloud2.ID);
            trackedCloud2.IsDeleted = true;
            await context.SaveChangesAsync();
            Assert.Equal(["My Draft Dream"], (await service.GetFavoritesForUserAsync(user.Id, isAdmin: false)).Select(f => f.DreamName).ToArray());

            // Other user's favorite was unaffected by user's operations, and removing one doesn't affect otherUser.
            var auditCountBeforeRemove = await context.AuditLog.CountAsync();
            Assert.True(await service.RemoveFavoriteAsync(dream1.ID, user.Id));
            Assert.Equal(auditCountBeforeRemove, await context.AuditLog.CountAsync());
            Assert.True(await service.IsFavoritedAsync(dream1.ID, otherUser.Id));
        }
    }

    [Fact]
    public async Task DeletingUserCascadesFavoriteDreamsIncludingSoftDeletedDreams()
    {
        await using var db = await FavoriteTestDatabase.CreateAsync();
        var user = await db.CreateUserAsync("delete-me@dreams.com", "Delete Me");
        var otherUser = await db.CreateUserAsync("keep-me@dreams.com", "Keep Me");
        var dreamer = await db.CreateUserAsync("dreamer@dreams.com", "Dreamer");
        var cloud = await db.CreateCloudAsync("Cloud One", "cloud-one");
        var activeDream = await db.CreateDreamAsync(cloud, dreamer.Id, "Active Dream", DreamStatus.Active);
        var deletedDream = await db.CreateDreamAsync(cloud, dreamer.Id, "Deleted Dream", DreamStatus.Active);

        using (var scope = db.CreateScope())
        {
            var service = scope.ServiceProvider.GetRequiredService<IFavoriteDreamService>();
            await service.SetFavoriteAsync(cloud.ID, activeDream.ID, user.Id, CreatePrincipal(user.Id), true);
            await service.SetFavoriteAsync(cloud.ID, deletedDream.ID, user.Id, CreatePrincipal(user.Id), true);
            await service.SetFavoriteAsync(cloud.ID, activeDream.ID, otherUser.Id, CreatePrincipal(otherUser.Id), true);

            var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var tracked = await context.Dream.SingleAsync(d => d.ID == deletedDream.ID);
            tracked.IsDeleted = true;
            await context.SaveChangesAsync();
        }

        using (var scope = db.CreateScope())
        {
            var userManager = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
            var loadedUser = await userManager.FindByIdAsync(user.Id);
            Assert.NotNull(loadedUser);
            var deleteResult = await userManager.DeleteAsync(loadedUser!);
            Assert.True(deleteResult.Succeeded);
        }

        using (var scope = db.CreateScope())
        {
            var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            Assert.Equal(0, await context.FavoriteDream.IgnoreQueryFilters().CountAsync(f => f.UserID == user.Id));
            Assert.Equal(1, await context.FavoriteDream.CountAsync(f => f.UserID == otherUser.Id));
        }
    }

    [Fact]
    public async Task HttpWorkflowSupportsFavoriteToggleProfilePageIsolationAndSecurity()
    {
        var directory = Directory.CreateTempSubdirectory("dreams-favorite-requests-");
        try
        {
            await using var factory = new WebApplicationFactory<DreamController>();
            await using var app = WithIsolatedStorage(factory, directory);

            int cloud1Id, cloud2Id, dream1Id, dream2Id, draftDreamId;
            string cloud1Slug, cloud2Slug;

            await using (var scope = app.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                var users = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
                await db.Database.EnsureCreatedAsync();
                await SeedFavoriteTestDataAsync(scope.ServiceProvider);

                var admin = await users.FindByEmailAsync("admin@dreams.com");
                Assert.NotNull(admin);

                var cloud1 = new Cloud { Name = "First Cloud", Slug = "first-cloud" };
                db.Cloud.Add(cloud1);
                await db.SaveChangesAsync();

                var dream1 = new Dream
                {
                    Name = "First Cloud Dream",
                    Status = DreamStatus.Active,
                    CloudID = cloud1.ID,
                    Dreamers = [new Dreamer { UserID = admin.Id, IsMainDreamer = true }]
                };
                db.Dream.Add(dream1);
                await db.SaveChangesAsync();

                cloud1Id = cloud1.ID;
                cloud1Slug = cloud1.Slug;
                dream1Id = dream1.ID;

                var draftDream = new Dream
                {
                    Name = "Secret Draft Dream",
                    Status = DreamStatus.Draft,
                    CloudID = cloud1Id,
                    Dreamers = [new Dreamer { UserID = admin.Id, IsMainDreamer = true }]
                };
                var cloud2 = new Cloud { Name = "Second Cloud", Slug = "second-cloud" };
                var dream2 = new Dream
                {
                    Name = "Second Cloud Dream",
                    Status = DreamStatus.Active,
                    Cloud = cloud2,
                    Dreamers = [new Dreamer { UserID = admin.Id, IsMainDreamer = true }]
                };
                db.AddRange(draftDream, dream2);
                await db.SaveChangesAsync();
                cloud2Id = cloud2.ID;
                cloud2Slug = cloud2.Slug;
                dream2Id = dream2.ID;
                draftDreamId = draftDream.ID;

                // Create two confirmed users WITHOUT JOINED_CLOUD_CLAIM to verify membership is not required.
                foreach (var (email, name) in new[] { ("fan1@dreams.com", "Fan One"), ("fan2@dreams.com", "Fan Two") })
                {
                    var u = new User { Email = email, UserName = email, Name = name, EmailConfirmed = true };
                    Assert.True((await users.CreateAsync(u, "password1")).Succeeded);
                }
            }

            var dream1DetailsPath = $"/{cloud1Slug}/dream/details/{dream1Id}";
            var dream2DetailsPath = $"/{cloud2Slug}/dream/details/{dream2Id}";
            var setFavorite1Path = $"/{cloud1Slug}/dream/setfavorite/{dream1Id}";
            const string profileFavoritesPath = "/Identity/Account/Manage/FavoriteDreams";

            // 1. Anonymous user sees no favorite control or count, and cannot access profile or SetFavorite.
            using var anonClient = CreateClient(app);
            var anonDetailsHtml = await anonClient.GetStringAsync(dream1DetailsPath);
            Assert.DoesNotContain("favoriteDreamForm", anonDetailsHtml);
            Assert.DoesNotContain("Save to favorites", anonDetailsHtml);

            using var anonProfileGet = await anonClient.GetAsync(profileFavoritesPath);
            Assert.Equal(HttpStatusCode.Redirect, anonProfileGet.StatusCode);
            Assert.Equal("/Identity/Account/Login", anonProfileGet.Headers.Location?.AbsolutePath, ignoreCase: true);

            using var anonPost = await anonClient.PostAsync(setFavorite1Path, new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["isFavorite"] = "true"
            }));
            Assert.Equal(HttpStatusCode.Redirect, anonPost.StatusCode);
            Assert.Equal("/Identity/Account/Login", anonPost.Headers.Location?.AbsolutePath, ignoreCase: true);

            // 2. Signed-in non-member (fan1) can favorite dreams across two Clouds.
            using var fan1Client = await LogInAsync(app, "fan1@dreams.com");
            var detailsPage = await fan1Client.GetStringAsync(dream1DetailsPath);
            Assert.Contains("☆ Save to favorites", WebUtility.HtmlDecode(detailsPage));
            Assert.Contains("aria-pressed=\"false\"", detailsPage);

            // Missing/invalid antiforgery token is rejected with 400.
            using var badTokenResp = await fan1Client.PostAsync(setFavorite1Path, new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["isFavorite"] = "true",
                ["__RequestVerificationToken"] = "invalid-token"
            }));
            Assert.Equal(HttpStatusCode.BadRequest, badTokenResp.StatusCode);

            using var save1Resp = await SubmitFormAsync(fan1Client, Form(detailsPage, "favoriteDreamForm"), new Dictionary<string, string>
            {
                ["isFavorite"] = "true"
            });
            Assert.Equal(HttpStatusCode.Redirect, save1Resp.StatusCode);
            Assert.Equal(dream1DetailsPath, save1Resp.Headers.Location?.OriginalString, ignoreCase: true);

            var detailsAfterSave = await fan1Client.GetStringAsync(dream1DetailsPath);
            Assert.Contains("★ Favorited", WebUtility.HtmlDecode(detailsAfterSave));
            Assert.Contains("aria-pressed=\"true\"", detailsAfterSave);

            var dream2Page = await fan1Client.GetStringAsync(dream2DetailsPath);
            using var save2Resp = await SubmitFormAsync(fan1Client, Form(dream2Page, "favoriteDreamForm"), new Dictionary<string, string>
            {
                ["isFavorite"] = "true"
            });
            Assert.Equal(HttpStatusCode.Redirect, save2Resp.StatusCode);

            // Mismatched cloud returns 404; unauthorized Draft dream returns 403.
            using var mismatchCloudResp = await fan1Client.PostAsync($"/{cloud2Slug}/dream/setfavorite/{dream1Id}", new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["isFavorite"] = "true",
                ["__RequestVerificationToken"] = AntiforgeryToken(detailsAfterSave)
            }));
            Assert.Equal(HttpStatusCode.NotFound, mismatchCloudResp.StatusCode);

            using var forbiddenDraftResp = await fan1Client.PostAsync($"/{cloud1Slug}/dream/setfavorite/{draftDreamId}", new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["isFavorite"] = "true",
                ["__RequestVerificationToken"] = AntiforgeryToken(detailsAfterSave)
            }));
            Assert.Equal(HttpStatusCode.Redirect, forbiddenDraftResp.StatusCode);
            Assert.Equal("/Identity/Account/AccessDenied", forbiddenDraftResp.Headers.Location?.AbsolutePath, ignoreCase: true);

            // 3. My Profile navigation and FavoriteDreams page list both dreams with proper Cloud links.
            var manageIndexHtml = await fan1Client.GetStringAsync("/Identity/Account/Manage");
            Assert.Contains("href=\"/Identity/Account/Manage/FavoriteDreams\"", manageIndexHtml, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("Favorite dreams", manageIndexHtml);

            var fan1FavoritesHtml = await fan1Client.GetStringAsync(profileFavoritesPath);
            Assert.Contains("Second Cloud Dream", fan1FavoritesHtml);
            Assert.Contains($"href=\"{dream2DetailsPath}\"", fan1FavoritesHtml, StringComparison.OrdinalIgnoreCase);
            Assert.Contains($"href=\"/{cloud2Slug}/cloud\"", fan1FavoritesHtml, StringComparison.OrdinalIgnoreCase);
            Assert.Contains($"href=\"{dream1DetailsPath}\"", fan1FavoritesHtml, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(HttpStatusCode.OK, (await fan1Client.GetAsync($"/{cloud2Slug}/cloud")).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await fan1Client.GetAsync(dream2DetailsPath)).StatusCode);

            // 4. Second user sees neither fan1's favorites nor any favorite state/count on Dream Details.
            using var fan2Client = await LogInAsync(app, "fan2@dreams.com");
            var fan2DetailsHtml = await fan2Client.GetStringAsync(dream1DetailsPath);
            Assert.Contains("☆ Save to favorites", WebUtility.HtmlDecode(fan2DetailsHtml));
            Assert.DoesNotContain("★ Favorited", WebUtility.HtmlDecode(fan2DetailsHtml));

            var fan2FavoritesHtml = await fan2Client.GetStringAsync(profileFavoritesPath);
            Assert.Contains("You have not saved any favorite dreams yet.", fan2FavoritesHtml);
            Assert.DoesNotContain("Second Cloud Dream", fan2FavoritesHtml);

            // 5. Remove via profile page removes only the targeted dream, then unfavorite via Details removes the last one.
            var removeFormMatch = Regex.Match(
                fan1FavoritesHtml,
                $$"""<form\b[^>]*>(?:(?!</form>).)*?name="dreamId"\s+value="{{dream1Id}}"(?:(?!</form>).)*?</form>""",
                RegexOptions.Singleline);
            Assert.True(removeFormMatch.Success, "Expected Remove form for dream1.");
            using var removeResp = await SubmitFormAsync(fan1Client, removeFormMatch.Value, new Dictionary<string, string>
            {
                ["dreamId"] = dream1Id.ToString()
            });
            Assert.Equal(HttpStatusCode.Redirect, removeResp.StatusCode);

            var fan1FavoritesAfterRemove = await fan1Client.GetStringAsync(profileFavoritesPath);
            Assert.Contains("Removed dream from favorites.", fan1FavoritesAfterRemove);
            Assert.Contains("Second Cloud Dream", fan1FavoritesAfterRemove);
            Assert.DoesNotContain($"href=\"{dream1DetailsPath}\"", fan1FavoritesAfterRemove, StringComparison.OrdinalIgnoreCase);

            var detailsAfterProfileRemove = await fan1Client.GetStringAsync(dream1DetailsPath);
            Assert.Contains("☆ Save to favorites", WebUtility.HtmlDecode(detailsAfterProfileRemove));

            var dream2AfterSave = await fan1Client.GetStringAsync(dream2DetailsPath);
            using var unfavorite2Resp = await SubmitFormAsync(fan1Client, Form(dream2AfterSave, "favoriteDreamForm"), new Dictionary<string, string>
            {
                ["isFavorite"] = "false"
            });
            Assert.Equal(HttpStatusCode.Redirect, unfavorite2Resp.StatusCode);

            var fan1FavoritesEmpty = await fan1Client.GetStringAsync(profileFavoritesPath);
            Assert.Contains("You have not saved any favorite dreams yet.", fan1FavoritesEmpty);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private static async Task SeedFavoriteTestDataAsync(IServiceProvider services)
    {
        var db = services.GetRequiredService<ApplicationDbContext>();
        var userManager = services.GetRequiredService<UserManager<User>>();
        var roleManager = services.GetRequiredService<RoleManager<IdentityRole>>();

        var roleResult = await roleManager.CreateAsync(new IdentityRole(Constants.AdminRole));
        Assert.True(roleResult.Succeeded, string.Join("; ", roleResult.Errors.Select(error => error.Description)));

        var admin = new User
        {
            UserName = "admin@dreams.com",
            Email = "admin@dreams.com",
            Name = "Admin User",
            EmailConfirmed = true
        };
        var createResult = await userManager.CreateAsync(admin, "password1");
        Assert.True(createResult.Succeeded, string.Join("; ", createResult.Errors.Select(error => error.Description)));
        var addToRoleResult = await userManager.AddToRoleAsync(admin, Constants.AdminRole);
        Assert.True(addToRoleResult.Succeeded, string.Join("; ", addToRoleResult.Errors.Select(error => error.Description)));

        var descriptionField = new DreamApplicationField
        {
            Title = "Description",
            MaxCharacters = 10000,
            DisplayOrder = 0
        };
        var cloud = new Cloud
        {
            Name = "test",
            Slug = "test",
            TotalFundsAvailable = 1000m,
            DreamApplicationFields = [descriptionField]
        };
        db.Cloud.Add(cloud);
        await db.SaveChangesAsync();

        db.Dream.Add(new Dream
        {
            CloudID = cloud.ID,
            Name = "Test Dream",
            Status = DreamStatus.Active,
            ApplicationAnswers =
            [
                new DreamApplicationAnswer
                {
                    FieldID = descriptionField.ID,
                    Value = "This is a test dream used for favorite dream tests."
                }
            ],
            Dreamers = [new Dreamer { UserID = admin.Id, IsMainDreamer = true }]
        });
        await db.SaveChangesAsync();
    }

    private static ClaimsPrincipal CreatePrincipal(string userId, params string[] roles)
    {
        var claims = new List<Claim> { new(ClaimTypes.NameIdentifier, userId) };
        claims.AddRange(roles.Select(role => new Claim(ClaimTypes.Role, role)));
        return new ClaimsPrincipal(new ClaimsIdentity(claims, "TestAuth"));
    }

    private static WebApplicationFactory<DreamController> WithIsolatedStorage(
        WebApplicationFactory<DreamController> factory, DirectoryInfo directory) => factory.WithWebHostBuilder(builder =>
    {
        builder.UseEnvironment("Testing");
        builder.ConfigureServices(services =>
        {
            services.RemoveAll<IDbContextOptionsConfiguration<ApplicationDbContext>>();
            services.AddDbContext<ApplicationDbContext>(options =>
                options.UseSqlite($"Data Source={Path.Combine(directory.FullName, "dreams.db")};Pooling=False"));
        });
    });

    private static HttpClient CreateClient(WebApplicationFactory<DreamController> app) => app.CreateClient(new()
    {
        BaseAddress = new Uri("https://localhost"),
        AllowAutoRedirect = false
    });

    private static async Task<HttpClient> LogInAsync(WebApplicationFactory<DreamController> app, string email)
    {
        var client = CreateClient(app);
        const string path = "/Identity/Account/Login";
        var page = await client.GetStringAsync(path);
        using var login = await client.PostAsync(path, new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["Input.Email"] = email,
            ["Input.Password"] = "password1",
            ["__RequestVerificationToken"] = AntiforgeryToken(page)
        }));
        Assert.Equal(HttpStatusCode.Redirect, login.StatusCode);
        return client;
    }

    private static Task<HttpResponseMessage> SubmitFormAsync(
        HttpClient client,
        string form,
        Dictionary<string, string> fields)
    {
        var action = Regex.Match(form, """\baction="([^"]+)\x22""");
        Assert.True(action.Success, "Expected a form action.");
        fields["__RequestVerificationToken"] = AntiforgeryToken(form);
        return client.PostAsync(WebUtility.HtmlDecode(action.Groups[1].Value), new FormUrlEncodedContent(fields));
    }

    private static string Form(string page, string id)
    {
        var form = Regex.Match(page, $$"""<form\b[^>]*\bid="{{Regex.Escape(id)}}"[^>]*>.*?</form>""", RegexOptions.Singleline);
        Assert.True(form.Success, $"Expected form {id}.");
        return form.Value;
    }

    private static string AntiforgeryToken(string page)
    {
        var input = Regex.Match(page, """name="__RequestVerificationToken"[^>]*value="([^"]+)\x22""");
        Assert.True(input.Success, "Expected an antiforgery token in the page.");
        return WebUtility.HtmlDecode(input.Groups[1].Value);
    }

    private sealed class FavoriteTestDatabase : IAsyncDisposable
    {
        private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("dreams-fav-tests-");
        private readonly ServiceProvider _services;

        public TestClock Clock { get; } = new();

        private FavoriteTestDatabase()
        {
            var registrations = new ServiceCollection();
            registrations.AddLogging();
            registrations.AddOptions();
            registrations.AddHttpContextAccessor();
            registrations.AddAuthorizationCore();
            registrations.AddAuthentication();
            registrations.AddDbContext<ApplicationDbContext>(options =>
                options.UseSqlite($"Data Source={Path.Combine(_directory.FullName, "dreams.db")};Pooling=False"));
            registrations.AddIdentityCore<User>(options =>
                {
                    options.Password.RequireDigit = false;
                    options.Password.RequireLowercase = false;
                    options.Password.RequireNonAlphanumeric = false;
                    options.Password.RequireUppercase = false;
                    options.Password.RequiredLength = 6;
                    options.Password.RequiredUniqueChars = 1;
                })
                .AddRoles<IdentityRole>()
                .AddEntityFrameworkStores<ApplicationDbContext>();
            registrations.AddScoped<IAuthorizationHandler, UserIsMainDreamerAuthorizationHandler>();
            registrations.AddScoped<IAuthorizationHandler, UserIsCoDreamerAuthorizationHandler>();
            registrations.AddSingleton<IAuthorizationHandler, UserIsAdminAuthorizationHandler>();
            registrations.AddSingleton<IAppTime>(Clock);
            registrations.AddScoped<IFavoriteDreamService, FavoriteDreamService>();
            _services = registrations.BuildServiceProvider();
        }

        public static async Task<FavoriteTestDatabase> CreateAsync()
        {
            var db = new FavoriteTestDatabase();
            using var scope = db.CreateScope();
            var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            await context.Database.EnsureCreatedAsync();
            return db;
        }

        public IServiceScope CreateScope() => _services.CreateScope();

        public async Task<User> CreateUserAsync(string email, string name)
        {
            using var scope = CreateScope();
            var userManager = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
            var user = new User { Email = email, UserName = email, Name = name, EmailConfirmed = true };
            var result = await userManager.CreateAsync(user, "password1");
            Assert.True(result.Succeeded);
            return user;
        }

        public async Task<Cloud> CreateCloudAsync(string name, string slug)
        {
            using var scope = CreateScope();
            var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var cloud = new Cloud { Name = name, Slug = slug };
            context.Cloud.Add(cloud);
            await context.SaveChangesAsync();
            return cloud;
        }

        public async Task<Dream> CreateDreamAsync(Cloud cloud, string mainDreamerUserId, string name, DreamStatus status)
        {
            using var scope = CreateScope();
            var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var dream = new Dream
            {
                Name = name,
                CloudID = cloud.ID,
                Status = status,
                Dreamers = [new Dreamer { UserID = mainDreamerUserId, IsMainDreamer = true }]
            };
            context.Dream.Add(dream);
            await context.SaveChangesAsync();
            return dream;
        }

        public async ValueTask DisposeAsync()
        {
            await _services.DisposeAsync();
            _directory.Delete(recursive: true);
        }

        internal sealed class TestClock : IAppTime
        {
            public DateTime UtcNow { get; set; } = new(2026, 12, 1, 10, 0, 0, DateTimeKind.Utc);
            public DateTime Now => ToLocal(UtcNow);
            public DateTime ToLocal(DateTime utc) => utc.AddHours(1);
            public DateTime ToUtc(DateTime local) => local.AddHours(-1);
            public DateTime? ToLocal(DateTime? utc) => utc?.AddHours(1);
            public DateTime? ToUtc(DateTime? local) => local?.AddHours(-1);
        }
    }
}
