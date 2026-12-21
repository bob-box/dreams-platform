using Borderland.Dreams.Authorization;
using Borderland.Dreams.E2E.Tests.Infrastructure;
using Borderland.Dreams.Enums;
using Microsoft.Playwright;

namespace Borderland.Dreams.E2E.Tests.Tests;

public sealed class SmokeTests(PlaywrightFixture playwrightFixture) : E2ETestBase(playwrightFixture)
{
    [Fact]
    [Trait("Category", "Smoke")]
    [Trait("TestId", "E2E-001")]
    public Task HomePageListsCloudsAndNavigatesToCloudWithoutErrors() => RunTestAsync(async () =>
    {
        await CreateSeedBuilder()
            .WithCloud("Borderland 2026", slug: "borderland-2026", totalFundsAvailable: 50000m)
            .WithUser("dreamer@dreams.test", "Test Dreamer", roles: [Constants.MemberRole])
            .WithMembership("dreamer@dreams.test", "borderland-2026", walletBalance: 100m)
            .WithDream("borderland-2026", "Solar Lantern Forest", "dreamer@dreams.test", DreamStatus.Active)
            .SaveAsync();

        var page = await CreatePageAsync("anonymous");

        var homeResponse = await page.GotoAsync("/");
        Assert.NotNull(homeResponse);
        Assert.Equal(200, homeResponse.Status);

        await Assertions.Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Clouds List" })).ToBeVisibleAsync();

        var cloudRow = page.Locator("table tbody tr", new() { HasTextString = "Borderland 2026" });
        await Assertions.Expect(cloudRow).ToBeVisibleAsync();

        await cloudRow.GetByRole(AriaRole.Link, new() { Name = "Go to Cloud" }).ClickAsync();
        await page.WaitForURLAsync("**/borderland-2026/cloud");

        await Assertions.Expect(
            page.GetByRole(AriaRole.Heading, new() { Name = "Borderland 2026 - Dreams List" }))
            .ToBeVisibleAsync();
        await Assertions.Expect(page.Locator("#dream-table")).ToContainTextAsync("Solar Lantern Forest");

        AssertNoBrowserErrors(page);
    });

    [Fact]
    [Trait("Category", "Smoke")]
    [Trait("TestId", "E2E-002")]
    public Task CloudInfoPageRendersSanitizedRichText() => RunTestAsync(async () =>
    {
        const string unsafeHtml = """
            <h2>Welcome to Borderland 2026</h2>
            <p>Read the <strong>funding guidelines</strong> before applying.</p>
            <p><a href="https://theborderland.se">Visit Borderland</a></p>
            <script>window.__xssExecuted = true;</script>
            <img onerror="window.__xssExecuted = true" alt="unsafe" />
            <a href="javascript:window.__xssExecuted=true" onclick="window.__xssExecuted=true">Unsafe link</a>
            """;

        await CreateSeedBuilder()
            .WithCloud("Borderland 2026", slug: "borderland-2026", infoHtml: unsafeHtml)
            .SaveAsync();

        var page = await CreatePageAsync("anonymous");

        var response = await page.GotoAsync("/borderland-2026/cloud/info");
        Assert.NotNull(response);
        Assert.Equal(200, response.Status);

        await Assertions.Expect(
            page.GetByRole(AriaRole.Heading, new() { Name = "Info: Borderland 2026" }))
            .ToBeVisibleAsync();

        var article = page.Locator("article");
        await Assertions.Expect(article).ToBeVisibleAsync();
        await Assertions.Expect(article.Locator("h2")).ToHaveTextAsync("Welcome to Borderland 2026");
        await Assertions.Expect(article.Locator("strong")).ToHaveTextAsync("funding guidelines");
        await Assertions.Expect(
            article.GetByRole(AriaRole.Link, new() { Name = "Visit Borderland" }))
            .ToHaveAttributeAsync("href", "https://theborderland.se");
        await Assertions.Expect(article.Locator("script")).ToHaveCountAsync(0);

        var articleHtml = await article.InnerHTMLAsync();
        Assert.DoesNotContain("<script", articleHtml, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("onerror", articleHtml, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("onclick", articleHtml, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("javascript:", articleHtml, StringComparison.OrdinalIgnoreCase);

        var xssExecuted = await page.EvaluateAsync<bool>("() => Boolean(window.__xssExecuted)");
        Assert.False(xssExecuted);

        AssertNoBrowserErrors(page);
    });
}
