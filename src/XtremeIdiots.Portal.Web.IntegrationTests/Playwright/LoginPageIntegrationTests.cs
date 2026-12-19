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
        Assert.True(await fixture.Page.EvaluateAsync<bool>("""
            () => {
                const link = document.querySelector('.skip-to-main');
                const box = link.getBoundingClientRect();
                return document.elementFromPoint(box.left + box.width / 2, box.top + box.height / 2) === link;
            }
            """));
        await fixture.Page.Keyboard.PressAsync("Enter");
        await Assertions.Expect(fixture.Page.Locator("#page-wrapper")).ToBeFocusedAsync();
        await fixture.Page.GetByLabel("Theme").SelectOptionAsync("dark");
        await fixture.Page.GetByTestId("topnav-menu-toggle").ClickAsync();
        await Assertions.Expect(fixture.Page.Locator("#sideNav")).ToHaveClassAsync(new System.Text.RegularExpressions.Regex("\\bshow\\b"));
        await Assertions.Expect(fixture.Page.GetByTestId("nav-home")).ToBeVisibleAsync();
        Assert.True(await fixture.Page.EvaluateAsync<bool>("document.documentElement.scrollWidth <= document.documentElement.clientWidth"));
        fixture.AssertNoBrowserErrors();
    }

    [Theory]
    [InlineData("light")]
    [InlineData("dark")]
    public async Task ControlsAndStatusBadgesMaintainTextContrast(string theme)
    {
        await using var fixture = await BrowserFixture.CreateAsync();
        await fixture.Page.GotoAsync(new Uri(fixture.Host.BaseAddress, "/Identity/Login").AbsoluteUri);
        await fixture.Page.GetByLabel("Theme").SelectOptionAsync(theme);
        await fixture.Page.EvaluateAsync("""
            () => {
                const host = document.createElement('div');
                host.innerHTML = '<button class="btn btn-outline-secondary" id="contrast-button">Secondary</button>' +
                    ['primary', 'success', 'danger', 'info', 'warning'].map(
                        name => '<span class="badge bg-' + name + '">Status</span>').join('') +
                    ['admin', 'moderation', 'operations'].map(
                        name => '<span class="badge role-' + name + '">Role</span>').join('') +
                    ['success', 'danger', 'info', 'warning'].map(
                        name => '<div class="alert alert-' + name + '">Status <span class="text-muted">Details</span></div>').join('') +
                    '<div class="ibox-content" id="status-contrast">' +
                    ['success', 'danger', 'info', 'warning'].map(
                        name => '<span class="text-' + name + '">Status</span>').join('') + '</div>';
                document.body.append(host);
            }
            """);
        var button = fixture.Page.Locator("#contrast-button");
        await button.HoverAsync();
        await Assertions.Expect(button).ToHaveCSSAsync("background-color",
            theme == "dark" ? "rgb(211, 225, 230)" : "rgb(41, 56, 70)");
        var elements = fixture.Page.Locator("#contrast-button, .badge");
        for (var index = 0; index < await elements.CountAsync(); index++)
        {
            var ratio = await elements.Nth(index).EvaluateAsync<double>("""
                element => {
                    const styles = getComputedStyle(element);
                    function luminance(value) {
                        const channels = value.match(/\d+/g).slice(0, 3).map(Number).map(channel => {
                            const s = channel / 255;
                            return s <= 0.04045 ? s / 12.92 : Math.pow((s + 0.055) / 1.055, 2.4);
                        });
                        return 0.2126 * channels[0] + 0.7152 * channels[1] + 0.0722 * channels[2];
                    }
                    const foreground = luminance(styles.color);
                    const background = luminance(styles.backgroundColor);
                    return (Math.max(foreground, background) + 0.05) / (Math.min(foreground, background) + 0.05);
                }
                """);
            Assert.True(ratio >= 4.5, $"Contrast ratio {ratio:F2} is below 4.5 for element {index} in {theme} mode.");
        }

        var alerts = fixture.Page.Locator(".alert");
        for (var index = 0; index < await alerts.CountAsync(); index++)
        {
            var ratios = await alerts.Nth(index).EvaluateAsync<double[]>("""
                element => {
                    function luminance(value) {
                        const channels = value.match(/\d+/g).slice(0, 3).map(Number).map(channel => {
                            const s = channel / 255;
                            return s <= 0.04045 ? s / 12.92 : Math.pow((s + 0.055) / 1.055, 2.4);
                        });
                        return 0.2126 * channels[0] + 0.7152 * channels[1] + 0.0722 * channels[2];
                    }
                    const background = luminance(getComputedStyle(element).backgroundColor);
                    return [element, element.querySelector('.text-muted')].map(text => {
                        const foreground = luminance(getComputedStyle(text).color);
                        return (Math.max(foreground, background) + 0.05) / (Math.min(foreground, background) + 0.05);
                    });
                }
                """);
            Assert.All(ratios, ratio => Assert.True(ratio >= 4.5, $"Alert contrast {ratio:F2} is below 4.5 in {theme} mode."));
        }

        var statusRatios = await fixture.Page.Locator("#status-contrast").EvaluateAsync<double[]>("""
            element => {
                function luminance(value) {
                    const channels = value.match(/\d+/g).slice(0, 3).map(Number).map(channel => {
                        const s = channel / 255;
                        return s <= 0.04045 ? s / 12.92 : Math.pow((s + 0.055) / 1.055, 2.4);
                    });
                    return 0.2126 * channels[0] + 0.7152 * channels[1] + 0.0722 * channels[2];
                }
                const background = luminance(getComputedStyle(element).backgroundColor);
                return [...element.children].map(text => {
                    const foreground = luminance(getComputedStyle(text).color);
                    return (Math.max(foreground, background) + 0.05) / (Math.min(foreground, background) + 0.05);
                });
            }
            """);
        Assert.All(statusRatios, ratio => Assert.True(ratio >= 4.5, $"Status contrast {ratio:F2} is below 4.5 in {theme} mode."));

        fixture.AssertNoBrowserErrors();
    }
}
