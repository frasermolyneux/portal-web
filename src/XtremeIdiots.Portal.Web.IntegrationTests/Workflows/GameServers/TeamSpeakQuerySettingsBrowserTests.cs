using Microsoft.Playwright;
using Moq;
using MX.Api.Abstractions;
using Newtonsoft.Json;
using System.Net;
using System.Text.Json;
using XtremeIdiots.Portal.Repository.Abstractions.Models.V1.Configurations;
using XtremeIdiots.Portal.Web.IntegrationTests.Authentication;
using XtremeIdiots.Portal.Web.IntegrationTests.Playwright;

namespace XtremeIdiots.Portal.Web.IntegrationTests.Workflows.GameServers;

[Trait("Category", "Browser")]
public sealed class TeamSpeakQuerySettingsBrowserTests
{
    [Fact]
    public async Task QueryForm_SavesIndependentlyAndNeverDisplaysSavedPassword()
    {
        var scenario = TeamSpeakQuerySettingsHttpTests.Scenario();
        string? written = null;
        scenario.RepositoryClient.Setup(client => client.GameServerConfigurations.V1.UpsertConfiguration(
                scenario.GameServerId, "teamspeak-query", It.IsAny<UpsertConfigurationDto>(), It.IsAny<CancellationToken>()))
            .Callback<Guid, string, UpsertConfigurationDto, CancellationToken>((_, _, dto, _) =>
            {
                written = dto.Configuration;
                var saved = JsonConvert.DeserializeObject<ConfigurationDto>(
                    JsonConvert.SerializeObject(new { Namespace = "teamspeak-query", Configuration = written }))!;
                TeamSpeakQuerySettingsHttpTests.SetQueryConfiguration(scenario, saved);
            })
            .ReturnsAsync(new ApiResult(HttpStatusCode.OK));
        await using var browser = await BrowserFixture.CreateAsync(TestPrincipalProfiles.SeniorAdmin, scenario.ConfigureServices);
        var page = browser.Page;
        await page.SetViewportSizeAsync(1440, 1000);
        await page.GotoAsync(new Uri(browser.Host.BaseAddress, $"/GameServers/Edit/{scenario.GameServerId}").AbsoluteUri);
        var section = page.GetByTestId("teamspeak-query-settings");
        await Assertions.Expect(section).ToBeVisibleAsync();
        await Assertions.Expect(page.Locator("#TeamSpeakQuery_Password")).ToHaveValueAsync("");
        await Assertions.Expect(page.Locator("#vpn-protection-tab-btn")).ToHaveCountAsync(0);
        await page.Locator("#TeamSpeakQuery_PublicHostname").FillAsync("updated.voice.example.invalid");
        var path = $"/GameServers/SaveTeamSpeakQuery/{scenario.GameServerId}";

        var response = await page.RunAndWaitForResponseAsync(
            () => page.GetByTestId("teamspeak-query-save").ClickAsync(),
            result => result.Request.Method == "POST" && new Uri(result.Url).AbsolutePath.Equals(path, StringComparison.OrdinalIgnoreCase));

        Assert.Equal(302, response.Status);
        Assert.NotNull(written);
        using var document = JsonDocument.Parse(written);
        Assert.Equal("synthetic-saved-query-password", document.RootElement.GetProperty("password").GetString());
        await Assertions.Expect(page.Locator("#TeamSpeakQuery_PublicHostname")).ToHaveValueAsync("updated.voice.example.invalid");
        await Assertions.Expect(page.Locator("#TeamSpeakQuery_Password")).ToHaveValueAsync("");
        Assert.DoesNotContain("synthetic-saved-query-password", await page.ContentAsync(), StringComparison.Ordinal);
        if (Environment.GetEnvironmentVariable("PORTAL_VOICE_SCREENSHOT_DIRECTORY") is { Length: > 0 } directory)
        {
            Directory.CreateDirectory(directory);
            await page.ScreenshotAsync(new()
            {
                Path = Path.Combine(directory, "teamspeak-query-editor.png"),
                FullPage = true,
                Animations = ScreenshotAnimations.Disabled
            });
        }

        browser.AssertNoBrowserErrors();
    }
}
