using Microsoft.Playwright;
using Moq;
using MX.Api.Abstractions;
using System.Net;
using System.Text.RegularExpressions;
using XtremeIdiots.Portal.Integrations.Servers.Abstractions.Models.V1.Config;
using XtremeIdiots.Portal.Integrations.Servers.Abstractions.Models.V1.Maps;
using XtremeIdiots.Portal.Repository.Abstractions.Constants.V1;
using XtremeIdiots.Portal.Repository.Abstractions.Models.V1.LiveStatus;
using XtremeIdiots.Portal.Repository.Abstractions.Models.V1.MapRotations;
using XtremeIdiots.Portal.Repository.Abstractions.Models.V1.Maps;
using XtremeIdiots.Portal.Web.IntegrationTests.Authentication;
using XtremeIdiots.Portal.Web.IntegrationTests.Playwright;
using XtremeIdiots.Portal.Web.IntegrationTests.Synchronization;

namespace XtremeIdiots.Portal.Web.IntegrationTests.Workflows.ServerAdmin;

[Trait("Category", "Browser")]
public sealed class MapManagerBrowserTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MultipleAssignments_ShowMembershipsActivePlaylistsAndIndependentHealth(bool unavailableEvidence)
    {
        var scenario = AssignedScenario(unavailableEvidence);
        await using var browser = await BrowserFixture.CreateAsync(TestPrincipalProfiles.GameAdmin, scenario.ConfigureServices);
        var response = await browser.Page.GotoAsync(new Uri(browser.Host.BaseAddress, $"/MapManager/Manage/{scenario.GameServerId}").AbsoluteUri);
        Assert.True(response?.Ok);
        await browser.Page.Locator("#checkRotationHealth").ClickAsync();
        await Assertions.Expect(browser.Page.Locator("#rotationHealthStatus")).ToContainTextAsync("Health checks finished");

        await Assertions.Expect(browser.Page.Locator(".active-rotation")).ToHaveCountAsync(2);
        await Assertions.Expect(browser.Page.Locator(".active-rotation").First).ToContainTextAsync("scr_small_rotation");
        await Assertions.Expect(browser.Page.Locator(".active-rotation").Nth(1)).ToContainTextAsync("custom_playlist");
        await Assertions.Expect(browser.Page.Locator(".active-rotation").First.Locator("tbody tr")).ToHaveCountAsync(2);
        await Assertions.Expect(browser.Page.Locator(".active-rotation").First.Locator("tbody td:nth-child(3)")).ToHaveTextAsync(["war", "dm"]);
        await Assertions.Expect(browser.Page.Locator("#rotation-tab")).Not.ToContainTextAsync("No map rotation data");

        await browser.Page.Locator("#remote-tab-btn").ClickAsync();
        var memberships = browser.Page.Locator("#remoteMapsTable tbody tr").First;
        await Assertions.Expect(memberships).ToContainTextAsync("Small playlist (scr_small_rotation)");
        await Assertions.Expect(memberships).ToContainTextAsync("Custom playlist (custom_playlist)");
        await Assertions.Expect(memberships).ToContainTextAsync("Inactive playlist (scr_med_rotation)");
        await Assertions.Expect(memberships).Not.ToContainTextAsync("Not in assigned rotations");

        await browser.Page.Locator("#assignments-tab-btn").ClickAsync();
        var small = browser.Page.Locator("#assignments-tab tbody tr").Filter(new() { HasText = "Small playlist" });
        var custom = browser.Page.Locator("#assignments-tab tbody tr").Filter(new() { HasText = "Custom playlist" });
        if (unavailableEvidence)
        {
            await Assertions.Expect(small).ToContainTextAsync("File evidence unavailable");
            await Assertions.Expect(small).ToContainTextAsync("Configuration evidence unavailable");
            await Assertions.Expect(small).Not.ToContainTextAsync("Map files verified");
        }
        else
        {
            await Assertions.Expect(small).ToContainTextAsync("Map files verified");
            await Assertions.Expect(small).ToContainTextAsync("Target config matches assigned playlist");
            await Assertions.Expect(custom).ToContainTextAsync("Target config missing, ambiguous or different");
        }

        Assert.Empty(scenario.Commands);
        browser.AssertNoBrowserErrors();
    }

    [Fact]
    public async Task Manage_ChecksOnlyOnUserAction_RejectsDuplicatesAndAllowsRecheck()
    {
        var scenario = AssignedScenario(false, mapCount: 26);
        var gate = new RequestGate(hold: true);
        scenario.ServersClient.Setup(x => x.Maps.V1.VerifyServerMaps(scenario.GameServerId, It.IsAny<List<string>>(), It.IsAny<CancellationToken>()))
            .Returns(async (Guid _, List<string> _, CancellationToken token) =>
            {
                await gate.WaitAsync(token);
                return new ApiResult<MapVerificationCollectionDto>(HttpStatusCode.OK,
                    new ApiResponse<MapVerificationCollectionDto>(new MapVerificationCollectionDto([new MapVerificationResultDto("mp_repeat", false)])));
            });
        await using var browser = await BrowserFixture.CreateAsync(TestPrincipalProfiles.GameAdmin, scenario.ConfigureServices);
        try
        {
            var response = await browser.Page.GotoAsync(new Uri(browser.Host.BaseAddress, $"/MapManager/Manage/{scenario.GameServerId}").AbsoluteUri,
                new() { WaitUntil = WaitUntilState.DOMContentLoaded });
            Assert.True(response?.Ok);
            await Assertions.Expect(browser.Page.Locator(".active-rotation")).ToHaveCountAsync(2);
            await Assertions.Expect(browser.Page.Locator("#rotationHealthStatus")).ToContainTextAsync("not checked");
            await Assertions.Expect(browser.Page.Locator("#checkRotationHealth")).ToBeInViewportAsync();
            var checkBounds = await browser.Page.Locator("#checkRotationHealth").BoundingBoxAsync();
            var tabsBounds = await browser.Page.Locator("#mapManagerTabs").BoundingBoxAsync();
            Assert.NotNull(checkBounds);
            Assert.NotNull(tabsBounds);
            Assert.True(checkBounds.Y + checkBounds.Height <= tabsBounds.Y);
            await browser.Page.Locator("#remote-tab-btn").ClickAsync();
            await Assertions.Expect(browser.Page.Locator("#remoteMapsTable")).ToContainTextAsync("Small playlist");
            await browser.Page.Locator("#assignments-tab-btn").ClickAsync();
            await Assertions.Expect(browser.Page.Locator("#assignments-tab")).Not.ToContainTextAsync("Map files verified");
            await Assertions.Expect(browser.Page.Locator("#assignments-tab")).ToContainTextAsync("Configuration not checked");
            scenario.ServersClient.Verify(x => x.Maps.V1.VerifyServerMaps(It.IsAny<Guid>(), It.IsAny<List<string>>(), It.IsAny<CancellationToken>()), Times.Never);
            scenario.ServersClient.Verify(x => x.Config.V1.GetConfigFile(It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
            await browser.Page.Locator("#checkRotationHealth").ClickAsync();
            await gate.Entered.WaitAsync(TimeSpan.FromSeconds(10));
            await Assertions.Expect(browser.Page.Locator("#checkRotationHealth")).ToBeDisabledAsync();
            await Assertions.Expect(browser.Page.Locator("#rotationHealthStatus")).ToContainTextAsync("Checking files and configuration");
            await browser.Page.Locator("#checkRotationHealth").DispatchEventAsync("click");
            await browser.Page.Locator("#remote-tab-btn").ClickAsync();
            await browser.Page.Locator("#assignments-tab-btn").ClickAsync();
            scenario.ServersClient.Verify(x => x.Maps.V1.VerifyServerMaps(scenario.GameServerId, It.IsAny<List<string>>(), It.IsAny<CancellationToken>()), Times.Once);
            gate.Release();
            await Assertions.Expect(browser.Page.Locator("#rotationHealthStatus")).ToContainTextAsync("Health checks finished");
            await Assertions.Expect(browser.Page.Locator("#checkRotationHealth")).ToBeEnabledAsync();
            await Assertions.Expect(browser.Page.Locator("#checkRotationHealth")).ToHaveTextAsync("Recheck files and configuration");
            await Assertions.Expect(browser.Page.Locator("#assignments-tab")).ToContainTextAsync("files not verified");
            await Assertions.Expect(browser.Page.Locator("#assignments-tab")).ToContainTextAsync("Target config matches assigned playlist");
            await browser.Page.Locator("#rotation-tab-btn").ClickAsync();
            await Assertions.Expect(browser.Page.Locator(".active-rotation").First.Locator("[data-map-file-status]"))
                .ToContainTextAsync(Enumerable.Repeat("Files not verified", 25));
            await browser.Page.EvaluateAsync("() => { $('#mapRotationTable').DataTable().page('next').draw(false); }");
            await Assertions.Expect(browser.Page.Locator("#mapRotationTable [data-map-file-status]")).ToHaveCountAsync(1);
            await Assertions.Expect(browser.Page.Locator("#mapRotationTable [data-map-file-status]")).ToContainTextAsync("Files not verified");
            scenario.ServersClient.Verify(x => x.Maps.V1.VerifyServerMaps(scenario.GameServerId, It.IsAny<List<string>>(), It.IsAny<CancellationToken>()), Times.Once);
            await browser.Page.Locator("#checkRotationHealth").ClickAsync();
            await Assertions.Expect(browser.Page.Locator("#rotationHealthStatus")).ToContainTextAsync("Health checks finished");
            scenario.ServersClient.Verify(x => x.Maps.V1.VerifyServerMaps(scenario.GameServerId, It.IsAny<List<string>>(), It.IsAny<CancellationToken>()), Times.Exactly(2));
            Assert.Empty(scenario.Commands);
            browser.AssertNoBrowserErrors();
        }
        finally
        {
            gate.Release();
        }
    }

    [Fact]
    public async Task Manage_HealthForChangedTargetsOrPlaylistsStaysUnknown()
    {
        var scenario = AssignedScenario(false);
        await using var browser = await BrowserFixture.CreateAsync(TestPrincipalProfiles.GameAdmin, scenario.ConfigureServices);
        await browser.Page.RouteAsync("**/MapManager/GetRotationHealth/*", async route =>
        {
            var response = await route.FetchAsync();
            var json = Newtonsoft.Json.Linq.JObject.Parse(await response.TextAsync());
            json["snapshot"] = "changed-playlist";
            await route.FulfillAsync(new() { Response = response, Body = json.ToString() });
        });
        await browser.Page.GotoAsync(new Uri(browser.Host.BaseAddress, $"/MapManager/Manage/{scenario.GameServerId}").AbsoluteUri);
        await browser.Page.Locator("#checkRotationHealth").ClickAsync();
        await Assertions.Expect(browser.Page.Locator("#rotationHealthStatus")).ToContainTextAsync("Assignments or playlists changed");
        await browser.Page.Locator("#assignments-tab-btn").ClickAsync();
        await Assertions.Expect(browser.Page.Locator("#assignments-tab")).ToContainTextAsync("Configuration evidence unavailable");
        await Assertions.Expect(browser.Page.Locator("#assignments-tab")).Not.ToContainTextAsync("Map files verified");
        await Assertions.Expect(browser.Page.Locator("#assignments-tab")).Not.ToContainTextAsync("Target config matches");
        browser.AssertNoBrowserErrors();
    }

    [Fact]
    public async Task Manage_FailedRecheckClearsPreviousResultsAndAllowsRetry()
    {
        var scenario = AssignedScenario(false);
        await using var browser = await BrowserFixture.CreateAsync(TestPrincipalProfiles.GameAdmin, scenario.ConfigureServices);
        await browser.Page.GotoAsync(new Uri(browser.Host.BaseAddress, $"/MapManager/Manage/{scenario.GameServerId}").AbsoluteUri);
        await browser.Page.Locator("#checkRotationHealth").ClickAsync();
        await Assertions.Expect(browser.Page.Locator("#rotationHealthStatus")).ToContainTextAsync("Health checks finished");
        await browser.Page.Locator("#assignments-tab-btn").ClickAsync();
        await Assertions.Expect(browser.Page.Locator("#assignments-tab")).ToContainTextAsync("Map files verified");
        await browser.Page.RouteAsync("**/MapManager/GetRotationHealth/*",
            route => route.FulfillAsync(new() { Status = 503, ContentType = "application/json", Body = "{}" }));
        await browser.Page.Locator("#checkRotationHealth").ClickAsync();
        await Assertions.Expect(browser.Page.Locator("#rotationHealthStatus")).ToContainTextAsync("Health remains unknown");
        await Assertions.Expect(browser.Page.Locator("#assignments-tab")).ToContainTextAsync("File evidence unavailable");
        await Assertions.Expect(browser.Page.Locator("#assignments-tab")).ToContainTextAsync("Configuration evidence unavailable");
        await Assertions.Expect(browser.Page.Locator("#assignments-tab")).Not.ToContainTextAsync("Map files verified");
        await Assertions.Expect(browser.Page.Locator("#assignments-tab")).Not.ToContainTextAsync("Target config matches");
        await Assertions.Expect(browser.Page.Locator("#checkRotationHealth")).ToBeEnabledAsync();
        await browser.Page.UnrouteAsync("**/MapManager/GetRotationHealth/*");
        await browser.Page.Locator("#checkRotationHealth").ClickAsync();
        await Assertions.Expect(browser.Page.Locator("#rotationHealthStatus")).ToContainTextAsync("Health checks finished");
        await Assertions.Expect(browser.Page.Locator("#assignments-tab")).ToContainTextAsync("Map files verified");
        scenario.ServersClient.Verify(x => x.Maps.V1.VerifyServerMaps(It.IsAny<Guid>(), It.IsAny<List<string>>(), It.IsAny<CancellationToken>()), Times.Exactly(2));
    }

    [Fact]
    public async Task MapControl_ShowsMultipleActiveTargetsWithoutClaimingLivePlaylist()
    {
        var scenario = AssignedScenario(false);
        await using var browser = await BrowserFixture.CreateAsync(TestPrincipalProfiles.GameAdmin, scenario.ConfigureServices);
        await browser.Page.GotoAsync(new Uri(browser.Host.BaseAddress, $"/ServerAdmin/ServerDetail/{scenario.GameServerId}").AbsoluteUri);
        await browser.Page.Locator("#mapcontrol-tab").ClickAsync();
        var sections = browser.Page.Locator(".assigned-rotations section");
        await Assertions.Expect(sections).ToHaveCountAsync(2);
        await Assertions.Expect(sections.First).ToContainTextAsync("Small playlist (scr_small_rotation)");
        await Assertions.Expect(sections.Nth(1)).ToContainTextAsync("Custom playlist (custom_playlist)");
        await Assertions.Expect(sections.First.Locator(".map-card")).ToHaveCountAsync(2);
        await Assertions.Expect(sections.First.Locator(".map-card-body > .small")).ToHaveTextAsync(["war", "dm"]);
        await Assertions.Expect(sections.Locator(".badge")).ToHaveCountAsync(0);
        await Assertions.Expect(browser.Page.Locator(".assigned-rotations")).ToContainTextAsync("No assignment is identified as the currently live playlist");
        Assert.Empty(scenario.Commands);
        browser.AssertNoBrowserErrors();
    }

    private static MapControlScenario AssignedScenario(bool unavailableEvidence, int mapCount = 2)
    {
        var scenario = new MapControlScenario();
        var mapId = Guid.NewGuid();
        var map = Newtonsoft.Json.JsonConvert.DeserializeObject<MapDto>(Newtonsoft.Json.JsonConvert.SerializeObject(new
        {
            MapId = mapId,
            MapName = "mp_repeat",
            GameType = GameType.CallOfDuty4,
            MapStatus = MapHealthStatus.OK
        }))!;
        var definitions = new[]
        {
            (Title: "Small playlist", Variable: "scr_small_rotation", Active: true),
            (Title: "Custom playlist", Variable: "custom_playlist", Active: true),
            (Title: "Inactive playlist", Variable: "scr_med_rotation", Active: false)
        };
        var assignments = definitions.Select(item => new MapRotationServerAssignmentDto(Guid.NewGuid(), Guid.NewGuid(),
            scenario.GameServerId, DeploymentState.Synced, item.Active ? ActivationState.Active : ActivationState.Inactive,
            1, 1, "rotations.cfg", item.Variable, null, null, DateTime.UtcNow, DateTime.UtcNow, null)).ToList();
        foreach (var (assignment, definition) in assignments.Zip(definitions))
        {
            var rotation = Newtonsoft.Json.JsonConvert.DeserializeObject<MapRotationDto>(Newtonsoft.Json.JsonConvert.SerializeObject(new
            {
                assignment.MapRotationId,
                definition.Title,
                GameType = GameType.CallOfDuty4,
                GameMode = "dm",
                Version = 1,
                MapRotationMaps = Enumerable.Range(0, mapCount).Select(index =>
                    new { MapId = mapId, MapName = "mp_repeat", GameMode = index % 2 == 0 ? "war" : "dm", SortOrder = index }).ToArray()
            }))!;
            scenario.RepositoryClient.Setup(x => x.MapRotations.V1.GetMapRotation(assignment.MapRotationId, It.IsAny<CancellationToken>()))
                .ReturnsAsync(new ApiResult<MapRotationDto>(HttpStatusCode.OK, new ApiResponse<MapRotationDto>(rotation)));
        }

        scenario.RepositoryClient.Setup(x => x.MapRotations.V1.GetServerAssignments(null, scenario.GameServerId, null, 0, 20, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<CollectionModel<MapRotationServerAssignmentDto>>(HttpStatusCode.OK,
                new ApiResponse<CollectionModel<MapRotationServerAssignmentDto>>(new CollectionModel<MapRotationServerAssignmentDto>(assignments))));
        scenario.RepositoryClient.Setup(x => x.MapRotations.V1.GetEffectiveServerRotation(scenario.GameServerId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<PublicServerRotationDto>(HttpStatusCode.OK,
                new ApiResponse<PublicServerRotationDto>(new PublicServerRotationDto { GameServerId = scenario.GameServerId })));
        scenario.RepositoryClient.Setup(x => x.Maps.V1.GetMaps(It.IsAny<GameType?>(), It.IsAny<string[]?>(), null,
            null, 0, 50, MapsOrder.MapNameAsc, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<CollectionModel<MapDto>>(HttpStatusCode.OK,
                new ApiResponse<CollectionModel<MapDto>>(new CollectionModel<MapDto>([map]))));
        scenario.RepositoryClient.Setup(x => x.Maps.V1.GetMap(mapId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<MapDto>(HttpStatusCode.OK, new ApiResponse<MapDto>(map)));
        scenario.RepositoryClient.Setup(x => x.LiveStatus.V1.GetGameServerLiveStatus(scenario.GameServerId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<GameServerLiveStatusDto>(HttpStatusCode.NotFound));
        scenario.ServersClient.Setup(x => x.Maps.V1.GetLoadedServerMapsFromHost(scenario.GameServerId))
            .ReturnsAsync(new ApiResult<ServerMapsCollectionDto>(HttpStatusCode.OK,
                new ApiResponse<ServerMapsCollectionDto>(new ServerMapsCollectionDto([new ServerMapDto("mp_repeat", "/usermaps/mp_repeat", DateTime.UtcNow)]))));
        scenario.ServersClient.Setup(x => x.Maps.V1.VerifyServerMaps(scenario.GameServerId, It.IsAny<List<string>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(unavailableEvidence ? new ApiResult<MapVerificationCollectionDto>(HttpStatusCode.BadGateway)
                : new ApiResult<MapVerificationCollectionDto>(HttpStatusCode.OK,
                    new ApiResponse<MapVerificationCollectionDto>(new MapVerificationCollectionDto([new MapVerificationResultDto("mp_repeat", true)]))));
        scenario.ServersClient.Setup(x => x.Config.V1.GetConfigFile(scenario.GameServerId, "rotations.cfg", It.IsAny<CancellationToken>()))
            .ReturnsAsync(unavailableEvidence ? new ApiResult<ConfigFileContentDto>(HttpStatusCode.BadGateway)
                : new ApiResult<ConfigFileContentDto>(HttpStatusCode.OK, new ApiResponse<ConfigFileContentDto>(
                    new ConfigFileContentDto("rotations.cfg", "set scr_small_rotation \"" +
                        string.Join(" ", Enumerable.Range(0, mapCount).Select(index => $"gametype {(index % 2 == 0 ? "war" : "dm")} map mp_repeat")) + "\""))));
        return scenario;
    }

    [Fact]
    public async Task CurrentRotationTable_PreservesImageSortAndRemoteStatusPriority()
    {
        var scenario = new MapControlScenario();
        scenario.ServersClient.Setup(x => x.Maps.V1.GetLoadedServerMapsFromHost(scenario.GameServerId))
            .ReturnsAsync(new ApiResult<ServerMapsCollectionDto>(HttpStatusCode.OK,
                new ApiResponse<ServerMapsCollectionDto>(new ServerMapsCollectionDto([]))));
        scenario.RepositoryClient.Setup(x => x.Maps.V1.GetMaps(It.IsAny<GameType?>(), It.IsAny<string[]?>(), null,
            null, 0, 50, MapsOrder.MapNameAsc, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<CollectionModel<MapDto>>(HttpStatusCode.OK,
                new ApiResponse<CollectionModel<MapDto>>(new CollectionModel<MapDto>([]))));
        scenario.RepositoryClient.Setup(x => x.MapRotations.V1.GetServerAssignments(null, scenario.GameServerId, null, 0, 20, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<CollectionModel<MapRotationServerAssignmentDto>>(HttpStatusCode.OK,
                new ApiResponse<CollectionModel<MapRotationServerAssignmentDto>>(new CollectionModel<MapRotationServerAssignmentDto>([]))));
        scenario.RepositoryClient.Setup(x => x.MapRotations.V1.GetEffectiveServerRotation(scenario.GameServerId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<PublicServerRotationDto>(HttpStatusCode.OK,
                new ApiResponse<PublicServerRotationDto>(new PublicServerRotationDto
                {
                    GameServerId = scenario.GameServerId,
                    IsAvailable = true,
                    Source = RotationSource.ServerObserved,
                    Maps = [new() { MapName = "mp_first", GameMode = "war" }, new() { MapName = "mp_second", GameMode = "dm" }]
                })));
        scenario.RepositoryClient.Setup(x => x.LiveStatus.V1.GetGameServerLiveStatus(scenario.GameServerId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<GameServerLiveStatusDto>(HttpStatusCode.NotFound));

        await using var browser = await BrowserFixture.CreateAsync(TestPrincipalProfiles.GameAdmin, scenario.ConfigureServices);
        await browser.Page.SetViewportSizeAsync(1440, 900);
        var response = await browser.Page.GotoAsync(new Uri(browser.Host.BaseAddress, $"/MapManager/Manage/{scenario.GameServerId}").AbsoluteUri);
        Assert.True(response?.Ok);
        var table = browser.Page.Locator("#mapRotationTable");
        await Assertions.Expect(table).ToHaveClassAsync(new Regex(@"\bdataTable\b"));
        await Assertions.Expect(table.Locator("tbody tr")).ToHaveCountAsync(2);
        var initialOrder = await browser.Page.EvaluateAsync<string>("() => JSON.stringify($('#mapRotationTable').DataTable().order())");
        await table.Locator("thead th").Nth(6).ClickAsync();
        Assert.Equal(initialOrder, await browser.Page.EvaluateAsync<string>("() => JSON.stringify($('#mapRotationTable').DataTable().order())"));

        var prioritizedRemoteStatus = false;
        for (var width = 620; width >= 320; width -= 20)
        {
            await browser.Page.SetViewportSizeAsync(width, 900);
            await browser.Page.EvaluateAsync("() => { $('#mapRotationTable').DataTable().columns.adjust().responsive.recalc(); }");
            if (!await table.Locator("thead th").Nth(3).IsVisibleAsync()
                && await table.Locator("thead th").Nth(4).IsVisibleAsync())
            {
                prioritizedRemoteStatus = true;
                break;
            }
        }

        Assert.True(prioritizedRemoteStatus, "Remote status should remain visible after map files are hidden.");
        browser.AssertNoBrowserErrors();
    }
}
