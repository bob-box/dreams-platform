using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Microsoft.Playwright;

namespace Borderland.Dreams.E2E.Tests.Infrastructure;

[Collection(PlaywrightCollection.Name)]
public abstract class E2ETestBase : IAsyncLifetime
{
    private readonly PlaywrightFixture _playwrightFixture;
    private readonly List<TrackedContext> _contexts = [];
    private readonly ConcurrentDictionary<IPage, ConcurrentQueue<string>> _consoleErrors = new();
    private readonly ConcurrentDictionary<IPage, ConcurrentQueue<string>> _pageErrors = new();
    private bool _artifactsCaptured;

    protected E2ETestBase(PlaywrightFixture playwrightFixture)
    {
        _playwrightFixture = playwrightFixture;
    }

    protected E2EWebApplicationFactory Factory { get; private set; } = null!;
    protected TestClock Clock => Factory.Clock;
    protected FakeEmailSender EmailSender => Factory.EmailSender;
    protected FakeMembershipCheckService MembershipCheck => Factory.MembershipCheck;
    protected Uri BaseAddress => Factory.BaseAddress;

    public virtual async Task InitializeAsync()
    {
        Factory = new E2EWebApplicationFactory();
        await Factory.InitializeAsync();
    }

    public virtual async Task DisposeAsync()
    {
        try
        {
            foreach (var tracked in _contexts)
            {
                try
                {
                    if (!_artifactsCaptured && tracked.TracingStarted)
                    {
                        await tracked.Context.Tracing.StopAsync();
                    }
                }
                catch
                {
                    // Best-effort cleanup during teardown.
                }

                try
                {
                    await tracked.Context.CloseAsync();
                }
                catch
                {
                    // Best-effort cleanup during teardown.
                }
            }
        }
        finally
        {
            _contexts.Clear();
            _consoleErrors.Clear();
            _pageErrors.Clear();

            if (Factory is not null)
            {
                await Factory.DisposeAsync();
            }
        }
    }

    protected E2ESeedBuilder CreateSeedBuilder() => new(Factory);

    protected async Task<IBrowserContext> CreateContextAsync(
        string? label = null,
        BrowserNewContextOptions? options = null)
    {
        options ??= new BrowserNewContextOptions();
        options.BaseURL ??= Factory.BaseAddress.ToString();

        var context = await _playwrightFixture.Browser.NewContextAsync(options);
        await context.Tracing.StartAsync(new TracingStartOptions
        {
            Screenshots = true,
            Snapshots = true,
            Sources = true
        });

        var contextLabel = string.IsNullOrWhiteSpace(label)
            ? $"context-{_contexts.Count + 1}"
            : SanitizeFileName(label);

        _contexts.Add(new TrackedContext(contextLabel, context, TracingStarted: true));
        return context;
    }

    protected async Task<IPage> CreatePageAsync(
        string? label = null,
        BrowserNewContextOptions? options = null)
    {
        var context = await CreateContextAsync(label, options);
        return await CreatePageAsync(context);
    }

    protected async Task<IPage> CreatePageAsync(IBrowserContext context)
    {
        var page = await context.NewPageAsync();
        var consoleErrors = _consoleErrors.GetOrAdd(page, _ => new ConcurrentQueue<string>());
        var pageErrors = _pageErrors.GetOrAdd(page, _ => new ConcurrentQueue<string>());

        page.Console += (_, message) =>
        {
            if (string.Equals(message.Type, "error", StringComparison.OrdinalIgnoreCase))
            {
                consoleErrors.Enqueue(message.Text);
            }
        };

        page.PageError += (_, error) =>
        {
            pageErrors.Enqueue(error);
        };

        return page;
    }

    protected IReadOnlyList<string> GetConsoleErrors(IPage page) =>
        _consoleErrors.TryGetValue(page, out var errors) ? errors.ToArray() : [];

    protected IReadOnlyList<string> GetPageErrors(IPage page) =>
        _pageErrors.TryGetValue(page, out var errors) ? errors.ToArray() : [];

    protected void AssertNoBrowserErrors(IPage page)
    {
        var consoleErrors = GetConsoleErrors(page);
        var pageErrors = GetPageErrors(page);

        Assert.True(
            consoleErrors.Count == 0,
            $"Unexpected browser console errors:{Environment.NewLine}{string.Join(Environment.NewLine, consoleErrors)}");

        Assert.True(
            pageErrors.Count == 0,
            $"Unexpected uncaught page errors:{Environment.NewLine}{string.Join(Environment.NewLine, pageErrors)}");
    }

    protected async Task RunTestAsync(
        Func<Task> testBody,
        [CallerMemberName] string testName = "")
    {
        try
        {
            await testBody();
        }
        catch
        {
            await CaptureFailureArtifactsAsync(testName);
            throw;
        }
    }

    private async Task CaptureFailureArtifactsAsync(string testName)
    {
        if (_artifactsCaptured || _contexts.Count == 0)
            return;

        _artifactsCaptured = true;

        var artifactsRoot = ResolveArtifactsRoot();
        var folderName = $"{SanitizeFileName(GetType().Name)}_{SanitizeFileName(testName)}_{DateTime.UtcNow:yyyyMMdd_HHmmss_fff}";
        var testArtifactsDir = Path.Combine(artifactsRoot, folderName);
        Directory.CreateDirectory(testArtifactsDir);

        for (var contextIndex = 0; contextIndex < _contexts.Count; contextIndex++)
        {
            var tracked = _contexts[contextIndex];
            var pages = tracked.Context.Pages;

            for (var pageIndex = 0; pageIndex < pages.Count; pageIndex++)
            {
                var page = pages[pageIndex];
                if (page.IsClosed)
                    continue;

                var screenshotName = _contexts.Count == 1 && pages.Count == 1
                    ? "failure.png"
                    : $"{tracked.Label}-page-{pageIndex + 1}.png";
                var screenshotPath = Path.Combine(testArtifactsDir, screenshotName);

                try
                {
                    await page.ScreenshotAsync(new PageScreenshotOptions
                    {
                        Path = screenshotPath,
                        FullPage = true
                    });
                }
                catch
                {
                    // Best-effort screenshot capture.
                }
            }

            if (tracked.TracingStarted)
            {
                var traceName = _contexts.Count == 1
                    ? "trace.zip"
                    : $"{tracked.Label}-trace.zip";
                var tracePath = Path.Combine(testArtifactsDir, traceName);

                try
                {
                    await tracked.Context.Tracing.StopAsync(new TracingStopOptions
                    {
                        Path = tracePath
                    });
                }
                catch
                {
                    // Best-effort trace capture.
                }
            }
        }
    }

    private static string ResolveArtifactsRoot()
    {
        var configured = Environment.GetEnvironmentVariable("E2E_ARTIFACTS_DIR");
        if (!string.IsNullOrWhiteSpace(configured))
            return Path.GetFullPath(configured);

        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "Borderland.Dreams.sln")))
            {
                return Path.Combine(directory.FullName, "TestResults", "playwright");
            }

            directory = directory.Parent;
        }

        return Path.Combine(Directory.GetCurrentDirectory(), "TestResults", "playwright");
    }

    private static string SanitizeFileName(string value)
    {
        var sanitized = Regex.Replace(value, @"[^a-zA-Z0-9._-]+", "_").Trim('_');
        return string.IsNullOrEmpty(sanitized) ? "test" : sanitized;
    }

    private sealed record TrackedContext(string Label, IBrowserContext Context, bool TracingStarted);
}
