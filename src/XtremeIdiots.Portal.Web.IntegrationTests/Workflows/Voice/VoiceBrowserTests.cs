using Microsoft.Playwright;
using Moq;
using XtremeIdiots.Portal.Repository.Abstractions.Constants.V1;
using XtremeIdiots.Portal.Repository.Abstractions.Models.V1.Voice;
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
        // The channel icon must load and decode under the portal's content security policy.
        await Assertions.Expect(browser.Page.Locator("img.voice-tree__icon")).ToHaveJSPropertyAsync("naturalWidth", 1);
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
        // A large tree, including its positioned screen-reader labels, must scroll inside the window, not the page.
        Assert.True(await browser.Page.EvaluateAsync<bool>("""
            () => {
                const page = document.documentElement;
                const height = page.scrollHeight;
                const tree = document.querySelector('.voice-tree');
                const rows = [...tree.children];
                for (let i = 0; i < 100; i++) rows.forEach(row => tree.append(row.cloneNode(true)));
                return page.scrollHeight === height && page.scrollWidth <= innerWidth;
            }
            """));
        // A repeating spacer clips its long text, so the hidden label after it must not widen the tree window.
        Assert.True(await browser.Page.EvaluateAsync<bool>("""
            () => {
                const tree = document.querySelector('.voice-tree-window');
                tree.querySelector('.voice-tree__spacer').innerHTML =
                    `<span aria-hidden="true">${'-'.repeat(400)}</span><span class="visually-hidden">-</span>`;
                return tree.scrollWidth <= tree.clientWidth;
            }
            """));
        await browser.Page.GetByRole(AriaRole.Link, new() { Name = "Elevated view", Exact = true }).ClickAsync();
        await Assertions.Expect(browser.Page.Locator(".ibox-content")).ToContainTextAsync("Elevated-only topic");
        await Screenshot(browser.Page, $"voice-elevated-{width}-{theme}");
        await browser.Page.GetByRole(AriaRole.Link, new() { Name = "Sample Fraser", Exact = true }).ClickAsync();
        await Assertions.Expect(browser.Page.GetByRole(AriaRole.Heading, new() { Name = "Voice profile - Sample Fraser" })).ToBeVisibleAsync();
        await Assertions.Expect(browser.Page.Locator("#voiceUniqueId")).ToHaveTextAsync(VoiceScenario.UniqueIdentifier);
        await Assertions.Expect(browser.Page.Locator(".table tbody")).ToContainTextAsync("Not observed closed");
        await Assertions.Expect(browser.Page.GetByRole(AriaRole.Link, new() { Name = "More sessions" })).ToBeVisibleAsync();
        await Screenshot(browser.Page, $"voice-profile-{width}-{theme}");
        await browser.Page.GetByRole(AriaRole.Link, new() { Name = "Back to voice clients" }).ClickAsync();
        var rows = browser.Page.Locator("#dataTable tbody");
        await Assertions.Expect(rows).ToContainTextAsync("<script>sample</script>");
        await Assertions.Expect(rows.Locator("script")).ToHaveCountAsync(0);
        await Assertions.Expect(rows.GetByRole(AriaRole.Link, new() { Name = "Sample Fraser", Exact = true }))
            .ToHaveAttributeAsync("href", $"/Voice/Profile/{VoiceScenario.IdentityId}");
        await Screenshot(browser.Page, $"voice-clients-{width}-{theme}");
        scenario.Repository.Verify(r => r.Voice.V1.GetProfiles(It.IsAny<string?>(), 0, It.IsAny<int>(),
            VoiceProfilesOrder.LastSeenDesc, It.IsAny<CancellationToken>()), Times.AtLeastOnce);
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
