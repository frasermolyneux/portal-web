using Microsoft.Playwright;
using XtremeIdiots.Portal.Web.IntegrationTests.Authentication;
using XtremeIdiots.Portal.Web.IntegrationTests.Playwright;

namespace XtremeIdiots.Portal.Web.IntegrationTests.Workflows.Voice;

[Trait("Category", "Browser")]
public sealed class VoiceBrowserTests
{
    [Theory]
    [InlineData(1440, "light")]
    [InlineData(390, "dark")]
    public async Task SampleTreeAndProfileRenderSafely(int width, string theme)
    {
        var scenario = new VoiceScenario();
        await using var browser = await BrowserFixture.CreateAsync(TestPrincipalProfiles.HeadAdmin, scenario.Configure);
        await browser.Page.SetViewportSizeAsync(width, 1000);
        await browser.Page.GotoAsync(new Uri(browser.Host.BaseAddress, "/Voice").AbsoluteUri);
        await browser.Page.Locator("[data-theme-picker]").SelectOptionAsync(theme);
        await Assertions.Expect(browser.Page.Locator("html")).ToHaveAttributeAsync("data-bs-theme", theme);
        await Assertions.Expect(browser.Page.GetByRole(AriaRole.Heading, new() { Name = "TeamSpeak", Exact = true })).ToBeVisibleAsync();
        await Assertions.Expect(browser.Page.Locator(".ibox-content")).ToContainTextAsync("Sample Fraser");
        await Assertions.Expect(browser.Page.Locator(".ibox-content script")).ToHaveCountAsync(0);
        await Assertions.Expect(browser.Page.Locator(".ibox-content a")).ToHaveCountAsync(0);
        await browser.Page.Locator(".wrapper-content").EvaluateAsync("""
            async root => {
                const animations = root.getAnimations();
                await Promise.all(animations.map(animation => animation.finished));
                // Remove retained fill effects before measuring the non-animated layout.
                animations.forEach(animation => animation.cancel());
            }
            """);
        await browser.Page.WaitForFunctionAsync("() => document.documentElement.scrollWidth <= innerWidth");
        await Screenshot(browser.Page, $"voice-public-{width}-{theme}");
        await browser.Page.GetByRole(AriaRole.Link, new() { Name = "Elevated view", Exact = true }).ClickAsync();
        await Assertions.Expect(browser.Page.Locator(".ibox-content")).ToContainTextAsync("Elevated-only topic");
        await Screenshot(browser.Page, $"voice-elevated-{width}-{theme}");
        await browser.Page.GetByRole(AriaRole.Link, new() { Name = "Sample Fraser", Exact = true }).ClickAsync();
        await Assertions.Expect(browser.Page.Locator("h5")).ToContainTextAsync("Voice profile - Sample Fraser");
        await Assertions.Expect(browser.Page.Locator(".ibox-content")).ToContainTextAsync("Not observed closed");
        await Assertions.Expect(browser.Page.GetByRole(AriaRole.Link, new() { Name = "More sessions" })).ToBeVisibleAsync();
        await Screenshot(browser.Page, $"voice-profile-{width}-{theme}");
        browser.AssertNoBrowserErrors();
    }

    private async static Task Screenshot(IPage page, string name)
    {
        if (Environment.GetEnvironmentVariable("PORTAL_VOICE_SCREENSHOT_DIRECTORY") is not { Length: > 0 } directory)
            return;
        Directory.CreateDirectory(directory);
        await page.ScreenshotAsync(new()
        {
            Path = Path.Combine(directory, name + ".png"), FullPage = true,
            Animations = ScreenshotAnimations.Disabled
        });
    }
}
