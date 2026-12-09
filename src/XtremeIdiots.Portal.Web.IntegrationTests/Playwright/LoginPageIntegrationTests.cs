using Microsoft.Playwright;

namespace XtremeIdiots.Portal.Web.IntegrationTests.Playwright;

[Trait("Category", "Browser")]
public class LoginPageIntegrationTests
{
    [Fact]
    public async Task LoginPage_RendersInChromium()
    {
        await using var fixture = await BrowserFixture.CreateAsync();

        var response = await fixture.Page.GotoAsync(new Uri(fixture.Host.BaseAddress, "/Identity/Login").AbsoluteUri);
        var loginButton = fixture.Page.GetByRole(AriaRole.Button, new PageGetByRoleOptions
        {
            Name = "XtremeIdiots Login",
        });

        Assert.NotNull(response);
        Assert.True(response.Ok);
        await Assertions.Expect(fixture.Page).ToHaveTitleAsync("Login - XI Portal");
        await Assertions.Expect(loginButton).ToBeVisibleAsync();
        fixture.AssertNoBrowserErrors();
    }

    [Fact]
    public async Task ThemePreferenceFollowsSystemAndPersistsExplicitSelection()
    {
        await using var fixture = await BrowserFixture.CreateAsync();
        await fixture.Page.EmulateMediaAsync(new() { ColorScheme = ColorScheme.Dark });
        await fixture.Page.GotoAsync(new Uri(fixture.Host.BaseAddress, "/Identity/Login").AbsoluteUri);
        var picker = fixture.Page.GetByLabel("Theme");
        await Assertions.Expect(fixture.Page.Locator("html")).ToHaveAttributeAsync("data-bs-theme", "dark");
        await Assertions.Expect(picker).ToHaveValueAsync("system");
        await picker.SelectOptionAsync("light");
        await Assertions.Expect(fixture.Page.Locator("html")).ToHaveAttributeAsync("data-bs-theme", "light");
        await fixture.Page.ReloadAsync();
        await Assertions.Expect(picker).ToHaveValueAsync("light");
        await Assertions.Expect(fixture.Page.Locator("html")).ToHaveAttributeAsync("data-bs-theme", "light");
        await picker.SelectOptionAsync("system");
        await Assertions.Expect(fixture.Page.Locator("html")).ToHaveAttributeAsync("data-bs-theme", "dark");
        await fixture.Page.EmulateMediaAsync(new() { ColorScheme = ColorScheme.Light });
        await Assertions.Expect(fixture.Page.Locator("html")).ToHaveAttributeAsync("data-bs-theme", "light");
        fixture.AssertNoBrowserErrors();
    }

    [Fact]
    public async Task ThemeWorksWhenStorageIsUnavailable()
    {
        await using var fixture = await BrowserFixture.CreateAsync();
        await fixture.Page.AddInitScriptAsync("Object.defineProperty(window, 'localStorage', { get() { throw new Error('unavailable'); } });");
        await fixture.Page.GotoAsync(new Uri(fixture.Host.BaseAddress, "/Identity/Login").AbsoluteUri);
        await fixture.Page.GetByLabel("Theme").SelectOptionAsync("dark");
        await Assertions.Expect(fixture.Page.Locator("html")).ToHaveAttributeAsync("data-bs-theme", "dark");
        await Assertions.Expect(fixture.Page.GetByRole(AriaRole.Button, new() { Name = "XtremeIdiots Login" })).ToBeVisibleAsync();
        fixture.AssertNoBrowserErrors();
    }

    [Theory]
    [InlineData("light")]
    [InlineData("dark")]
    public async Task LoginRemainsUsableAtMobileWidth(string theme)
    {
        await using var fixture = await BrowserFixture.CreateAsync();
        await fixture.Page.SetViewportSizeAsync(320, 720);
        await fixture.Page.GotoAsync(new Uri(fixture.Host.BaseAddress, "/Identity/Login").AbsoluteUri);
        await fixture.Page.GetByLabel("Theme").SelectOptionAsync(theme);
        await Assertions.Expect(fixture.Page.GetByRole(AriaRole.Button, new() { Name = "XtremeIdiots Login" })).ToBeVisibleAsync();
        Assert.True(await fixture.Page.EvaluateAsync<bool>("document.documentElement.scrollWidth <= document.documentElement.clientWidth"));
        fixture.AssertNoBrowserErrors();
    }

    [Fact]
    public async Task MobileNavigationAndThemeControlRemainAccessible()
    {
        await using var fixture = await BrowserFixture.CreateAsync();
        await fixture.Page.SetViewportSizeAsync(320, 720);
        await fixture.Page.RouteAsync("https://www.xtremeidiots.com/**", route => route.FulfillAsync(new() { Status = 200, Body = "" }));
        await fixture.Page.RouteAsync("**/Banners/GetGameServers", route => route.FulfillAsync(new() { ContentType = "application/json", Body = "[]" }));
        await fixture.Page.GotoAsync(fixture.Host.BaseAddress.AbsoluteUri);
        await fixture.Page.GetByRole(AriaRole.Link, new() { Name = "Skip to main content" }).FocusAsync();
        await fixture.Page.Keyboard.PressAsync("Enter");
        await Assertions.Expect(fixture.Page.Locator("#page-wrapper")).ToBeFocusedAsync();
        await fixture.Page.GetByLabel("Theme").SelectOptionAsync("dark");
        await fixture.Page.GetByTestId("topnav-menu-toggle").ClickAsync();
        await Assertions.Expect(fixture.Page.Locator("#sideNav")).ToHaveClassAsync(new System.Text.RegularExpressions.Regex("\\bshow\\b"));
        await Assertions.Expect(fixture.Page.GetByTestId("nav-home")).ToBeVisibleAsync();
        Assert.True(await fixture.Page.EvaluateAsync<bool>("document.documentElement.scrollWidth <= document.documentElement.clientWidth"));
        fixture.AssertNoBrowserErrors();
    }
}
