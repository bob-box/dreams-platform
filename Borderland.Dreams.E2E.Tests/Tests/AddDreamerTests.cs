using Borderland.Dreams.Data;
using Borderland.Dreams.E2E.Tests.Infrastructure;
using Borderland.Dreams.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Playwright;

namespace Borderland.Dreams.E2E.Tests.Tests;

public sealed class AddDreamerTests(PlaywrightFixture playwrightFixture) : E2ETestBase(playwrightFixture)
{
    private const string Slug = "borderland-2026";
    private const string MainEmail = "main@dreams.test";
    private const string FriendEmail = "friend@dreams.test";

    [Fact]
    public Task CoDreamerCanBeAddedWhileCreatingDream() => RunTestAsync(async () =>
    {
        await SeedAsync();
        var page = await LogInAsync();
        await page.GotoAsync($"/{Slug}/dream/create");

        await SearchDreamerAsync(page, FriendEmail);

        await Assertions.Expect(DreamerRow(page, "Friend")).ToContainTextAsync("Co-Dreamer");
        await Assertions.Expect(page.Locator("#add-dreamer-modal")).ToBeHiddenAsync();
        await page.Locator("#Name").FillAsync("Shared Dream");
        await page.GetByRole(AriaRole.Button, new() { Name = "Create", Exact = true }).ClickAsync();
        await page.WaitForURLAsync("**/dream/details/**");

        AssertNoBrowserErrors(page);
        await AssertDreamersAsync("Shared Dream");
    });

    [Fact]
    public Task CoDreamerCanBeAddedWhileEditingDream() => RunTestAsync(async () =>
    {
        var seed = await SeedAsync();
        var page = await LogInAsync();
        await page.GotoAsync($"/{Slug}/dream/edit/{seed.GetDream(Slug, "Existing Dream").ID}");

        await SearchDreamerAsync(page, FriendEmail);

        await Assertions.Expect(DreamerRow(page, "Friend")).ToBeVisibleAsync();
        await Assertions.Expect(page.Locator("#add-dreamer-modal")).ToBeHiddenAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Save" }).ClickAsync();
        await page.WaitForURLAsync(url => !url.Contains("/edit", StringComparison.OrdinalIgnoreCase));

        AssertNoBrowserErrors(page);
        await AssertDreamersAsync("Existing Dream");
    });

    [Fact]
    public Task AddDreamerModalExplainsWhyDreamerCannotBeAdded() => RunTestAsync(async () =>
    {
        await SeedAsync();
        var page = await LogInAsync();
        await page.GotoAsync($"/{Slug}/dream/create");
        var validation = page.Locator("#dreamer-email-validation");

        await SearchDreamerAsync(page, "unknown@dreams.test");
        await Assertions.Expect(validation).ToHaveTextAsync("User not found.");

        await SubmitSearchAsync(page, FriendEmail);
        await Assertions.Expect(DreamerRow(page, "Friend")).ToHaveCountAsync(1);
        await Assertions.Expect(page.Locator("#add-dreamer-modal")).ToBeHiddenAsync();

        await SearchDreamerAsync(page, FriendEmail);
        await Assertions.Expect(validation).ToHaveTextAsync("This user is already a dreamer for this dream.");
        await Assertions.Expect(DreamerRow(page, "Friend")).ToHaveCountAsync(1);

        // A response without a JSON body, like a rejected antiforgery token
        await page.RouteAsync(
            url => url.EndsWith("/finddreamer", StringComparison.OrdinalIgnoreCase),
            route => route.FulfillAsync(new() { Status = 400, Body = "" }));
        await SubmitSearchAsync(page, FriendEmail);
        await Assertions.Expect(validation).ToContainTextAsync("Please reload the page");

        Assert.Empty(GetPageErrors(page));
    });

    private Task<E2ESeedResult> SeedAsync() => CreateSeedBuilder()
        .WithCloud(
            "Borderland 2026",
            slug: Slug,
            dreamCreatePeriodStartUtc: Clock.UtcNow.AddDays(-1),
            dreamCreatePeriodEndUtc: Clock.UtcNow.AddDays(1),
            dreamEditDeadlineUtc: Clock.UtcNow.AddDays(2))
        .WithUser(MainEmail, "Main")
        .WithUser(FriendEmail, "Friend")
        .WithMembership(MainEmail, Slug)
        .WithMembership(FriendEmail, Slug)
        .WithDream(Slug, "Existing Dream", MainEmail, DreamStatus.Draft)
        .SaveAsync();

    private async Task<IPage> LogInAsync()
    {
        var page = await CreatePageAsync("main-dreamer");
        await page.GotoAsync("/Identity/Account/Login");
        await page.GetByLabel("Email").FillAsync(MainEmail);
        await page.GetByLabel("Password").FillAsync(E2ESeedBuilder.DefaultPassword);
        await page.Locator("#login-submit").ClickAsync();
        await page.WaitForURLAsync(url => !url.Contains("/Login", StringComparison.OrdinalIgnoreCase));
        return page;
    }

    private static async Task SearchDreamerAsync(IPage page, string email)
    {
        await page.GetByRole(AriaRole.Button, new() { Name = "Add dreamer" }).ClickAsync();
        await SubmitSearchAsync(page, email);
    }

    private static async Task SubmitSearchAsync(IPage page, string email)
    {
        var modal = page.Locator("#add-dreamer-modal");
        // The input is focused when the modal has finished opening
        await Assertions.Expect(modal.GetByLabel("Search for Dreamer")).ToBeFocusedAsync();
        await modal.GetByLabel("Search for Dreamer").FillAsync(email);
        await modal.GetByLabel("Search for Dreamer").PressAsync("Enter");
    }

    private static ILocator DreamerRow(IPage page, string name) =>
        page.Locator("table.dreamers-table tbody tr", new() { HasTextString = name });

    private async Task AssertDreamersAsync(string dreamName)
    {
        await using var scope = Factory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var dreamers = await db.Dream
            .IgnoreQueryFilters()
            .Where(d => d.Name == dreamName)
            .SelectMany(d => d.Dreamers)
            .Select(d => new { d.User.Email, d.IsMainDreamer })
            .ToListAsync();

        Assert.Equal(2, dreamers.Count);
        Assert.Contains(dreamers, d => d.Email == MainEmail && d.IsMainDreamer);
        Assert.Contains(dreamers, d => d.Email == FriendEmail && !d.IsMainDreamer);
    }
}
