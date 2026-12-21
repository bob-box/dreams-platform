# Borderland Dreams

This repository is rebuilding the Dreams platform for The Borderland festival. See [README.md](README.md) for domain terminology and development setup.

- [Legacy Dreams platform (Cobudget)](https://dreams.theborderland.se/)
- [New test deployment](http://bl-dreams.runasp.net/)
- [GitHub repository](https://github.com/bob-box/dreams-platform)

## Track issue work locally

- Before working on an issue, copy its full description verbatim into the gitignored `plans/` directory.
- Keep an implementation checklist in `plans/` and check off each task as you complete it.
- Always include a test plan in `plans/`. List automated (unit/integration and E2E) and manual checks as applicable, check off each test after it passes, and record any blocked or skipped checks. When E2E tests are optional under the E2E testing policy, record the explicit justification in the test plan.

## Review legacy behavior before every new feature

1. Before implementing a feature, review the relevant workflow on the legacy platform. Check how users reach it, who can act, what rules and deadlines apply, and what happens after each action. Check the affected roles and edge cases where relevant.
2. Compare the legacy workflow with the current code and, when accessible, the new test deployment. Use observed legacy behavior as the default for equivalent functionality and follow explicitly requested changes. Use read-only checks on the live legacy platform.
3. If a workflow is inaccessible, review available legacy source or documentation and record what remains unverified. If there is no legacy equivalent, record what you checked and the assumptions you used.
4. In the change summary or PR, record the legacy workflow and evidence reviewed, the behavior carried over, and any intentional differences or gaps in verification.

## Coding standards

- Use the existing .NET 10 ASP.NET Core MVC structure. Keep request handling in controllers, business rules in services, and rendering in Razor views. Reuse view models, mappers, shared Razor components, and assets in `wwwroot`. Follow the existing Identity Razor Pages structure for account flows.
- Match neighboring C# conventions for naming, namespaces, formatting, and dependency injection. Use nullable annotations, await database and network I/O, and register new dependencies in `Program.cs` when needed. Keep diffs focused and reuse existing services before adding abstractions.
- Enforce Cloud scope, membership requirements, and role or ownership rules server-side using the existing authorization patterns. Check Main Dreamer, Co-dreamer, and admin permissions where relevant. Reuse HTML sanitization when rendering user-authored rich text.
- Use `IAppTime` for deadlines and scheduling. Preserve consistency between wallets, funding allocations, dream statuses, and funding rounds on retries or partial failures. Follow the existing Hangfire patterns for scheduled work.
- Use EF Core through `ApplicationDbContext`. For schema changes, include the migration and model snapshot under `Borderland.Dreams.Web/Data/Migrations` and check the upgrade against existing data. Keep credentials and local database files out of source control.

## E2E testing policy

- **When E2E tests are required**: Add or update Playwright E2E tests in `Borderland.Dreams.E2E.Tests` for any change that adds or modifies user-facing workflows, Razor views, client-side JavaScript/AJAX behavior, MVC routes or redirects, authentication/authorization or role boundaries, multi-role interactions, Cloud isolation, or deadline/funding UI transitions.
- **When E2E tests are optional**: Pure backend/service refactors, isolated calculation or unit-level bug fixes, documentation/config-only changes, or internal changes with no user-facing workflow impact. When skipping new E2E tests, record an explicit justification in the `plans/` test plan and still run the existing E2E suite to guard against regressions.
- **Authoring standards**:
  - Place E2E tests under `Borderland.Dreams.E2E.Tests/Tests/`, inherit from `E2ETestBase`, and wrap each test body in `RunTestAsync(...)` so Playwright traces and screenshots are saved to `TestResults/playwright/` on failure.
  - Seed isolated per-test data with `E2ESeedBuilder`; control time with `Clock` (`TestClock`), outbound emails with `EmailSender` (`FakeEmailSender`), and membership lookups with `MembershipCheck` (`FakeMembershipCheckService`).
  - Prefer accessible role/label locators and Playwright web-first assertions (`Assertions.Expect(...)`). Avoid fixed sleeps and brittle CSS/XPath selectors.
  - Use separate browser contexts (`CreateContextAsync` / `CreatePageAsync`) for multi-role tests and assert zero console and uncaught page errors with `AssertNoBrowserErrors(page)`.

## Verify changes

From the repository root with the .NET 10 SDK installed:

```sh
dotnet build Borderland.Dreams.sln --configuration Release
dotnet test Borderland.Dreams.Tests --configuration Release
dotnet test Borderland.Dreams.E2E.Tests --configuration Release
dotnet run --project Borderland.Dreams.Web
```

First-time Playwright Chromium setup (after building `Borderland.Dreams.E2E.Tests` in `Release`):

```sh
pwsh Borderland.Dreams.E2E.Tests/bin/Release/net10.0/playwright.ps1 install chromium
```

On Linux, pass `--with-deps` (`playwright.ps1 install chromium --with-deps`) to install OS dependencies. On machines without PowerShell (`pwsh`), run the bundled Playwright CLI under `Borderland.Dreams.E2E.Tests/bin/Release/net10.0/.playwright/` (`install chromium`).

Run the app for changes that affect a user workflow. Exercise the affected roles, Cloud boundaries, and deadline or funding transitions as applicable, using local test data. Add focused xUnit coverage in `Borderland.Dreams.Tests` and Playwright E2E coverage in `Borderland.Dreams.E2E.Tests` per the E2E testing policy above. Report any checks you could not run.
