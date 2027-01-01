using Microsoft.Playwright;
using Moq;
using MX.Api.Abstractions;
using Newtonsoft.Json.Linq;
using System.Collections.Concurrent;
using System.Net;
using XtremeIdiots.Portal.Repository.Abstractions.Constants.V1;
using XtremeIdiots.Portal.Repository.Abstractions.Models.V1.GameServers;
using XtremeIdiots.Portal.Repository.Abstractions.Models.V1.LiveStatus;
using XtremeIdiots.Portal.Repository.Abstractions.Models.V1.Players;
using XtremeIdiots.Portal.Web.IntegrationTests.Authentication;
using XtremeIdiots.Portal.Web.IntegrationTests.Playwright;
using XtremeIdiots.Portal.Web.IntegrationTests.Synchronization;
using XtremeIdiots.Portal.Web.Services;

namespace XtremeIdiots.Portal.Web.IntegrationTests.Workflows.ServerAdmin;

[Trait("Category", "Browser")]
public sealed class OverviewPanelTests
{
    [Fact]
    public async Task GoogleOverviewChartRedrawsForThemeWithoutLosingSelection()
    {
        await using var browser = await BrowserFixture.CreateAsync();
        await browser.Page.GotoAsync(new Uri(browser.Host.BaseAddress, "/Identity/Login").AbsoluteUri);
        await browser.Page.EvaluateAsync("""
            () => {
                const container = document.createElement('div');
                container.dataset.overviewChart = 'players';
                container.innerHTML = '<span data-chart-data>{"playerCounts":[{"timestamp":"2026-01-01T00:00:00Z","playerCount":7}]}</span>';
                document.body.append(container);
                const timeline = document.createElement('div');
                timeline.dataset.overviewChart = 'timeline';
                timeline.innerHTML = '<span data-chart-data>{"mapTimeline":[]}</span>';
                document.body.append(timeline);
                function Chart() { this.selection = []; this.drawCount = 0; window.testOverviewChart = this; }
                Chart.prototype.getSelection = function () { return this.selection; };
                Chart.prototype.setSelection = function (selection) { this.selection = selection; };
                Chart.prototype.draw = function (data, options) {
                    this.drawCount++;
                    this.options = options;
                    if (this.ready) { const ready = this.ready; this.ready = null; ready(); }
                };
                function Timeline() { this.drawCount = 0; window.testTimeline = this; }
                Timeline.prototype.getSelection = function () { return []; };
                Timeline.prototype.draw = function () { this.drawCount++; };
                window.google = {
                    charts: { load() {}, setOnLoadCallback(callback) { callback(); } },
                    visualization: {
                        DataTable: function () { this.addColumn = () => {}; this.addRows = () => {}; },
                        LineChart: Chart,
                        Timeline: Timeline,
                        events: { addOneTimeListener(chart, name, callback) { chart.ready = callback; } }
                    }
                };
            }
            """);
        await browser.Page.AddScriptTagAsync(new() { Url = new Uri(browser.Host.BaseAddress, "/js/overview-panels.js").AbsoluteUri });
        await browser.Page.EvaluateAsync("document.dispatchEvent(new Event('shown.bs.tab'))");
        Assert.Equal(1, await browser.Page.EvaluateAsync<int>("window.testOverviewChart.drawCount"));
        await browser.Page.EvaluateAsync("window.testOverviewChart.setSelection([{ row: 0 }])");
        await browser.Page.GetByLabel("Theme").SelectOptionAsync("dark");
        Assert.Equal(2, await browser.Page.EvaluateAsync<int>("window.testOverviewChart.drawCount"));
        Assert.Equal(2, await browser.Page.EvaluateAsync<int>("window.testTimeline.drawCount"));
        Assert.Equal(0, await browser.Page.EvaluateAsync<int>("window.testOverviewChart.getSelection()[0].row"));
        Assert.Equal("#19262e", await browser.Page.EvaluateAsync<string>("window.testOverviewChart.options.backgroundColor"));
        Assert.Equal("#76ddc4", await browser.Page.EvaluateAsync<string>("window.testOverviewChart.options.colors[0]"));

        await browser.Page.EvaluateAsync("document.querySelector('[data-overview-chart]').style.display = 'none'");
        await browser.Page.GetByLabel("Theme").SelectOptionAsync("light");
        Assert.Equal(2, await browser.Page.EvaluateAsync<int>("window.testOverviewChart.drawCount"));
        await browser.Page.EvaluateAsync("""
            () => {
                document.querySelector('[data-overview-chart]').style.display = '';
                document.dispatchEvent(new Event('shown.bs.tab'));
            }
            """);
        Assert.Equal(3, await browser.Page.EvaluateAsync<int>("window.testOverviewChart.drawCount"));
        Assert.Equal(0, await browser.Page.EvaluateAsync<int>("window.testOverviewChart.getSelection()[0].row"));
        Assert.NotEqual("#19262e", await browser.Page.EvaluateAsync<string>("window.testOverviewChart.options.backgroundColor"));
        Assert.Equal("#16826c", await browser.Page.EvaluateAsync<string>("window.testOverviewChart.options.colors[0]"));
        browser.AssertNoBrowserErrors();
    }

    [Theory]
    [InlineData("data")]
    [InlineData("empty")]
    [InlineData("missing")]
    [InlineData("error")]
    public async Task PublicServerActivityIsAnOverviewGraphWithHonestFallbacks(string result)
    {
        var scenario = new MapControlScenario();
        var server = JObject.FromObject(scenario.GameServer);
        server[nameof(GameServerDto.ServerListEnabled)] = true;
        scenario.RepositoryClient.Setup(r => r.GameServers.V1.GetGameServer(scenario.GameServerId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<GameServerDto>(HttpStatusCode.OK, new ApiResponse<GameServerDto>(server.ToObject<GameServerDto>())));
        scenario.RepositoryClient.Setup(r => r.LiveStatus.V1.GetGameServerLiveStatus(scenario.GameServerId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<GameServerLiveStatusDto>(HttpStatusCode.NotFound));
        await using var browser = await BrowserFixture.CreateAsync(TestPrincipalProfiles.SeniorAdmin, scenario.ConfigureServices);
        await browser.Page.RouteAsync("**/Servers/GetOverviewStatistics/*", route =>
            route.FulfillAsync(new() { ContentType = "text/html", Body = "<p>No statistics</p>" }));
        await browser.Page.RouteAsync("**/Servers/GetPublicMapRotation/*", route =>
            route.FulfillAsync(new() { ContentType = "application/json", Body = /*lang=json,strict*/ """{"success":false,"maps":[]}""" }));
        await browser.Page.RouteAsync("**/api/Analytics/server/timeseries**", route =>
            route.FulfillAsync(new()
            {
                Status = result == "error" ? 503 : 200,
                ContentType = "application/json",
                Body = result == "data"
                    ? /*lang=json,strict*/ """{"bucket":"OneDay","recordedActivityCoverage":"unknown","recordedActivity":[{"bucketStartUtc":"2026-11-01T00:00:00Z","bucketEndUtc":"2026-11-02T00:00:00Z","recordedPlayers":7,"sessionStarts":4,"observedSeconds":9000}]}"""
                    : result == "missing"
                        ? /*lang=json,strict*/ """{"bucket":"OneDay","recordedActivityCoverage":"unknown"}"""
                        : /*lang=json,strict*/ """{"bucket":"OneDay","recordedActivityCoverage":"unknown","recordedActivity":[]}"""
            }));

        var response = await browser.Page.GotoAsync(new Uri(browser.Host.BaseAddress, $"/Servers/Details/{scenario.GameServerId}").AbsoluteUri);
        Assert.True(response?.Ok);
        var panel = browser.Page.Locator("#overview #analytics-embed-server");
        await Assertions.Expect(panel).ToBeVisibleAsync();
        Assert.True(await panel.EvaluateAsync<bool>("el => el.closest('#overview').lastElementChild.contains(el)"));
        await Assertions.Expect(panel.Locator("h5")).ToHaveTextAsync("Player Activity");
        await Assertions.Expect(panel.Locator("table, #analytics-embed-server-summary")).ToHaveCountAsync(0);
        await Assertions.Expect(browser.Page.Locator("#serverInfoTabs [role=tab]")).ToHaveCountAsync(3);

        if (result == "data")
        {
            await Assertions.Expect(panel.Locator("#analytics-embed-server-trend")).ToHaveAttributeAsync(
                "aria-label", "Active players per day (UTC). 2026-11-01: 7");
            Assert.Equal(7, await browser.Page.EvaluateAsync<int>("Chart.getChart('analytics-embed-server-trend').data.datasets[0].data[0]"));
            Assert.Equal("Active players", await browser.Page.EvaluateAsync<string>("Chart.getChart('analytics-embed-server-trend').data.datasets[0].label"));
            await Assertions.Expect(panel.Locator("#analytics-embed-server-coverage")).ToBeEmptyAsync();
        }
        else
        {
            var fallback = panel.Locator("#analytics-embed-server-trend-fallback");
            await Assertions.Expect(fallback).ToContainTextAsync(result == "empty"
                ? "No activity data available."
                : "Player activity is unavailable.");
            await Assertions.Expect(panel.Locator("#analytics-embed-server-coverage")).ToBeEmptyAsync();
        }

        await browser.Page.Locator("#maps-tab").ClickAsync();
        await Assertions.Expect(panel).ToBeHiddenAsync();
        await browser.Page.Locator("#overview-tab").ClickAsync();
        await Assertions.Expect(panel).ToBeVisibleAsync();
    }

    [Fact]
    public async Task ServerAnalyticsRendersRecordedPlayersAndTimeWithoutLegacyPresenceOrInferredActions()
    {
        var scenario = new MapControlScenario();
        scenario.RepositoryClient.Setup(r => r.GameServers.V1.GetGameServers(
                It.IsAny<GameType[]?>(), null, null, 0, 200, GameServerOrder.ServerListPosition, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<CollectionModel<GameServerDto>>(HttpStatusCode.OK,
                new ApiResponse<CollectionModel<GameServerDto>>(new CollectionModel<GameServerDto>([scenario.GameServer]))));
        await using var browser = await BrowserFixture.CreateAsync(TestPrincipalProfiles.SeniorAdmin, scenario.ConfigureServices);
        var requests = new ConcurrentQueue<string>();
        await browser.Page.RouteAsync("**/api/Analytics/server/*", route =>
        {
            requests.Enqueue(route.Request.Url);
            var body = route.Request.Url.Contains("/timeseries", StringComparison.Ordinal)
                ? /*lang=json,strict*/ """
                  {"bucket":"OneDay","recordedActivityCoverage":"unknown","series":[{"values":[{"value":999}]}],"recordedActivity":[
                    {"bucketStartUtc":"2026-11-01T00:00:00Z","bucketEndUtc":"2026-11-02T00:00:00Z",
                     "recordedPlayers":7,"sessionStarts":4,"observedSeconds":9000}]}
                  """
                : /*lang=json,strict*/ """{"lastUpdatedUtc":null,"byType":[],"topChatters":[],"maps":[]}""";
            return route.FulfillAsync(new() { ContentType = "application/json", Body = body });
        });

        var response = await browser.Page.GotoAsync(new Uri(browser.Host.BaseAddress, $"/Analytics/Server/{scenario.GameServerId}").AbsoluteUri);
        Assert.True(response?.Ok);
        var row = browser.Page.Locator("#server-trend-summary tbody tr");
        await Assertions.Expect(row).ToHaveCountAsync(1);
        await Assertions.Expect(row.Locator("td")).ToHaveTextAsync(["2026-11-01T00:00:00Z", "2026-11-02T00:00:00Z", "7", "4", "2.50"]);
        await Assertions.Expect(browser.Page.Locator("#server-trend-coverage")).ToHaveTextAsync("Recorded activity coverage: unknown.");
        await Assertions.Expect(browser.Page.Locator("#server-live")).ToContainTextAsync("Live status has not been observed.");
        await Assertions.Expect(browser.Page.Locator("#server-maps")).ToContainTextAsync("No data");
        Assert.Equal(7, await browser.Page.EvaluateAsync<int>("Chart.getChart('server-trend').data.datasets[0].data[0]"));
        Assert.Equal(5, requests.Count);
        await browser.Page.GetByLabel("Theme").SelectOptionAsync("light");
        var lightChartColor = await browser.Page.EvaluateAsync<string>("Chart.getChart('server-trend').data.datasets[0].borderColor");
        await browser.Page.GetByLabel("Theme").SelectOptionAsync("dark");
        await Assertions.Expect(browser.Page.Locator("html")).ToHaveAttributeAsync("data-bs-theme", "dark");
        Assert.Equal(7, await browser.Page.EvaluateAsync<int>("Chart.getChart('server-trend').data.datasets[0].data[0]"));
        Assert.NotEqual(lightChartColor, await browser.Page.EvaluateAsync<string>("Chart.getChart('server-trend').data.datasets[0].borderColor"));
        Assert.Equal(5, requests.Count);
        Assert.DoesNotContain(requests, url => url.Contains("/overview", StringComparison.Ordinal));
        Assert.Contains(requests, url => url.Contains("compareMode=None", StringComparison.Ordinal));
        await Assertions.Expect(browser.Page.Locator("#af-compare")).ToHaveCountAsync(0);
        await Assertions.Expect(browser.Page.Locator("#af-bucket option[value='FifteenMinutes']")).ToBeDisabledAsync();
        await browser.Page.SelectOptionAsync("#af-range", "24h");
        await Assertions.Expect(browser.Page.Locator("#af-bucket option[value='FifteenMinutes']")).ToBeEnabledAsync();
        await browser.Page.SelectOptionAsync("#af-bucket", "FifteenMinutes");
        await browser.Page.SelectOptionAsync("#af-range", "90d");
        await Assertions.Expect(browser.Page.Locator("#af-bucket")).ToHaveValueAsync("OneDay");
        await Assertions.Expect(browser.Page.Locator("#af-bucket option[value='OneHour']")).ToBeDisabledAsync();
        browser.AssertNoBrowserErrors();
    }

    [Fact]
    public async Task PublicLiveRosterWithoutConnectionEvidenceShowsUnknownSession()
    {
        var scenario = new MapControlScenario();
        var server = JObject.FromObject(scenario.GameServer);
        server[nameof(GameServerDto.ServerListEnabled)] = true;
        scenario.RepositoryClient.Setup(r => r.GameServers.V1.GetGameServer(scenario.GameServerId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<GameServerDto>(HttpStatusCode.OK, new ApiResponse<GameServerDto>(server.ToObject<GameServerDto>())));
        scenario.RepositoryClient.Setup(r => r.LiveStatus.V1.GetGameServerLiveStatus(scenario.GameServerId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<GameServerLiveStatusDto>(HttpStatusCode.NotFound));
        var player = Newtonsoft.Json.JsonConvert.DeserializeObject<LivePlayerDto>(
            Newtonsoft.Json.JsonConvert.SerializeObject(new { Name = "Public player", Num = 1, PlayerId = Guid.NewGuid() }))!;
        scenario.RepositoryClient.Setup(r => r.LiveStatus.V1.GetGameServerLivePlayers(scenario.GameServerId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<CollectionModel<LivePlayerDto>>(HttpStatusCode.OK,
                new ApiResponse<CollectionModel<LivePlayerDto>>(new CollectionModel<LivePlayerDto>([player]))));
        await using var browser = await BrowserFixture.CreateAsync(configureServices: scenario.ConfigureServices);
        await browser.Page.RouteAsync("**/Servers/GetOverviewStatistics/*", route =>
            route.FulfillAsync(new() { ContentType = "text/html", Body = "<p>No statistics</p>" }));
        await browser.Page.RouteAsync("**/Servers/GetPublicMapRotation/*", route =>
            route.FulfillAsync(new() { ContentType = "application/json", Body = /*lang=json,strict*/ """{"success":false,"maps":[]}""" }));
        var response = await browser.Page.GotoAsync(new Uri(browser.Host.BaseAddress, $"/Servers/Details/{scenario.GameServerId}").AbsoluteUri);
        Assert.True(response?.Ok);
        await Assertions.Expect(browser.Page.Locator("#analytics-embed-server")).ToHaveCountAsync(0);

        var row = browser.Page.Locator("#si-playersTable tbody tr");
        await Assertions.Expect(row).ToContainTextAsync("Public player");
        await Assertions.Expect(row).ToContainTextAsync("Unknown");
        browser.AssertNoBrowserErrors();
    }

    [Fact]
    public async Task PublicPlayerPollingReplacesSnapshotsAndShowsFailuresWithoutDuplicatingRows()
    {
        var scenario = new MapControlScenario();
        var publicServerJson = JObject.FromObject(scenario.GameServer);
        publicServerJson[nameof(GameServerDto.ServerListEnabled)] = true;
        var publicServer = publicServerJson.ToObject<GameServerDto>();
        scenario.RepositoryClient.Setup(r => r.GameServers.V1.GetGameServer(scenario.GameServerId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<GameServerDto>(HttpStatusCode.OK, new ApiResponse<GameServerDto>(publicServer)));
        scenario.RepositoryClient.Setup(r => r.LiveStatus.V1.GetGameServerLiveStatus(scenario.GameServerId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<GameServerLiveStatusDto>(HttpStatusCode.NotFound));
        await using var browser = await BrowserFixture.CreateAsync(configureServices: scenario.ConfigureServices);
        var scriptErrors = new ConcurrentQueue<string>();
        browser.Page.PageError += (_, error) => scriptErrors.Enqueue(error);
        var reads = 0;
        await browser.Page.RouteAsync("**/Servers/GetLivePlayers/*", async route =>
        {
            var read = Interlocked.Increment(ref reads);
            if (read is 1 or 4)
            {
                await route.FulfillAsync(new() { Status = 503, ContentType = "application/json", Body = "{}" });
                return;
            }

            string[] names = read switch
            {
                2 => ["Alpha", "Beta"],
                3 => ["Gamma"],
                _ => []
            };
            await route.FulfillAsync(new()
            {
                ContentType = "application/json",
                Body = Newtonsoft.Json.JsonConvert.SerializeObject(new
                {
                    data = names.Select((name, num) => new { num, name, score = 0, ping = 42, countryCode = (string?)null, currentSessionObservedSeconds = num == 0 ? (int?)7260 : null })
                })
            });
        });
        await browser.Page.RouteAsync("**/Servers/GetOverviewStatistics/*", route =>
            route.FulfillAsync(new() { ContentType = "text/html", Body = "<p>No statistics</p>" }));
        await browser.Page.RouteAsync("**/Servers/GetPublicMapRotation/*", route =>
            route.FulfillAsync(new() { ContentType = "application/json", Body = /*lang=json,strict*/ """{"success":false,"maps":[]}""" }));
        await browser.Page.Clock.InstallAsync();
        var response = await browser.Page.GotoAsync(new Uri(browser.Host.BaseAddress, $"/Servers/Details/{scenario.GameServerId}").AbsoluteUri);
        Assert.True(response?.Ok);
        var status = browser.Page.Locator("#si-playerRefreshStatus");
        var rows = browser.Page.Locator("#si-playersTable tbody tr");
        await Assertions.Expect(status).ToBeVisibleAsync();
        await Assertions.Expect(status).ToHaveTextAsync("Live player data unavailable. Retrying automatically.");

        await browser.Page.Clock.RunForAsync(60000);
        await Assertions.Expect(rows).ToHaveCountAsync(2);
        await Assertions.Expect(rows).ToContainTextAsync(["Alpha", "Beta"]);
        await Assertions.Expect(rows.Nth(0)).ToContainTextAsync("2h 1m");
        await Assertions.Expect(rows.Nth(1)).ToContainTextAsync("Unknown");
        await Assertions.Expect(status).ToBeHiddenAsync();
        await Assertions.Expect(browser.Page.Locator("#si-playerCount")).ToHaveTextAsync("2");
        await browser.Page.Clock.RunForAsync(30000);
        await Assertions.Expect(rows).ToHaveCountAsync(1);
        await Assertions.Expect(rows).ToContainTextAsync("Gamma");
        await Assertions.Expect(browser.Page.Locator("#si-playerCount")).ToHaveTextAsync("1");

        await browser.Page.Clock.RunForAsync(30000);
        await Assertions.Expect(status).ToContainTextAsync("Showing the last successful snapshot");
        await Assertions.Expect(rows).ToHaveCountAsync(1);
        await Assertions.Expect(rows).ToContainTextAsync("Gamma");
        await Assertions.Expect(rows).ToContainTextAsync("Unknown");
        await Assertions.Expect(rows).Not.ToContainTextAsync("2h 1m");
        await browser.Page.Clock.RunForAsync(60000);
        await Assertions.Expect(status).ToBeHiddenAsync();
        await Assertions.Expect(browser.Page.Locator("#si-playerCount")).ToHaveTextAsync("0");
        await Assertions.Expect(rows).ToContainTextAsync("No records found");
        Assert.Equal(5, Volatile.Read(ref reads));
        Assert.Empty(scriptErrors);
    }

    [Fact]
    public async Task AgentStatusFailureMarksRowsUnavailableAndRetryCanRecover()
    {
        var scenario = new MapControlScenario();
        scenario.RepositoryClient.Setup(r => r.GameServers.V1.GetGameServers(
                It.IsAny<GameType[]?>(), It.IsAny<Guid[]?>(), GameServerFilter.AgentEnabled,
                0, 100, GameServerOrder.ServerListPosition, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<CollectionModel<GameServerDto>>(HttpStatusCode.OK,
                new ApiResponse<CollectionModel<GameServerDto>>(new CollectionModel<GameServerDto>([scenario.GameServer]))));
        scenario.AgentTelemetry.Setup(t => t.GetAllServersStatusAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync([new AgentServerSummary
            {
                ServerId = scenario.GameServerId,
                ActivityStatus = AgentActivityStatus.Active,
                LastHeartbeatReceived = DateTime.UtcNow,
                EventsLastHour = 0
            }]);
        await using var browser = await BrowserFixture.CreateAsync(TestPrincipalProfiles.SeniorAdmin, scenario.ConfigureServices);
        var requests = 0;
        await browser.Page.RouteAsync("**/Status/GetOverviewTelemetry", async route =>
        {
            var failure = Interlocked.Increment(ref requests) < 3;
            if (failure)
            {
                await route.FulfillAsync(new() { Status = 503, ContentType = "text/html", Body = "" });
            }
            else
            {
                await route.ContinueAsync();
            }
        });

        var response = await browser.Page.GotoAsync(new Uri(browser.Host.BaseAddress, "/Status/AgentStatus").AbsoluteUri,
            new PageGotoOptions { WaitUntil = WaitUntilState.DOMContentLoaded });
        Assert.True(response?.Ok);
        var row = browser.Page.Locator($"[data-agent-server='{scenario.GameServerId}']");
        var status = row.Locator("[data-agent-field='status']");
        var panel = browser.Page.Locator("[data-overview-url*='GetOverviewTelemetry']");
        await Assertions.Expect(status).ToHaveTextAsync("Unavailable");
        await Assertions.Expect(row.Locator("[data-agent-field='events']")).ToHaveTextAsync("—");
        await Assertions.Expect(row.Locator("[data-agent-field='heartbeat']")).ToHaveTextAsync("—");
        await Assertions.Expect(browser.Page.Locator("#agent-status-counts")).ToBeEmptyAsync();

        await panel.GetByRole(AriaRole.Button, new() { Name = "Retry" }).ClickAsync();
        await Assertions.Expect(panel).Not.ToHaveAttributeAsync("aria-busy", "true");
        await Assertions.Expect(status).ToHaveTextAsync("Unavailable");
        await Assertions.Expect(row.Locator("[data-agent-field='events']")).ToHaveTextAsync("—");
        await panel.GetByRole(AriaRole.Button, new() { Name = "Retry" }).ClickAsync();
        await Assertions.Expect(status).ToHaveTextAsync("Healthy");
        await Assertions.Expect(row.Locator("[data-agent-field='events']")).ToHaveTextAsync("0");
        await Assertions.Expect(row.Locator("[data-agent-field='heartbeat']")).Not.ToHaveTextAsync("Not observed");
        await Assertions.Expect(row.Locator("[data-agent-field='lastEvent']")).ToHaveTextAsync("—");
        await Assertions.Expect(browser.Page.Locator("#agent-status-counts")).ToContainTextAsync("1 Healthy");
    }

    [Fact]
    public async Task AgentStatusWithoutHeartbeatShowsUnknownRatherThanOffline()
    {
        var scenario = new MapControlScenario();
        scenario.RepositoryClient.Setup(r => r.GameServers.V1.GetGameServers(
                It.IsAny<GameType[]?>(), It.IsAny<Guid[]?>(), GameServerFilter.AgentEnabled,
                0, 100, GameServerOrder.ServerListPosition, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<CollectionModel<GameServerDto>>(HttpStatusCode.OK,
                new ApiResponse<CollectionModel<GameServerDto>>(new CollectionModel<GameServerDto>([scenario.GameServer]))));
        scenario.AgentTelemetry.Setup(t => t.GetAllServersStatusAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);
        await using var browser = await BrowserFixture.CreateAsync(TestPrincipalProfiles.SeniorAdmin, scenario.ConfigureServices);

        var response = await browser.Page.GotoAsync(new Uri(browser.Host.BaseAddress, "/Status/AgentStatus").AbsoluteUri);

        Assert.True(response?.Ok);
        var row = browser.Page.Locator($"[data-agent-server='{scenario.GameServerId}']");
        await Assertions.Expect(row.Locator("[data-agent-field='status']")).ToHaveTextAsync("Unknown");
        await Assertions.Expect(row.Locator("[data-agent-field='heartbeat']")).ToHaveTextAsync("Not observed");
        await Assertions.Expect(browser.Page.Locator("#agent-status-counts")).ToContainTextAsync("1 Unknown");
        browser.AssertNoBrowserErrors();
    }

    [Fact]
    public async Task ServerControlsAndPlayersRenderWhileTelemetryIsGatedAndStatisticsFailIndependently()
    {
        var scenario = new PlayerModerationScenario();
        var telemetryGate = new RequestGate(hold: true);
        scenario.AgentTelemetry.Setup(t => t.GetServerStatusAsync(scenario.GameServerId, It.IsAny<CancellationToken>()))
            .Returns(async (Guid _, CancellationToken token) =>
            {
                await telemetryGate.WaitAsync(token);
                return new AgentServerStatus { ActivityStatus = AgentActivityStatus.Active, EventsLastHour = 17 };
            });
        await using var browser = await BrowserFixture.CreateAsync(TestPrincipalProfiles.LiveServerKick, scenario.ConfigureServices);
        try
        {
            var response = await browser.Page.GotoAsync(new Uri(browser.Host.BaseAddress, $"/ServerAdmin/ServerDetail/{scenario.GameServerId}").AbsoluteUri,
                new PageGotoOptions { WaitUntil = WaitUntilState.DOMContentLoaded });
            Assert.True(response?.Ok);
            await telemetryGate.Entered.WaitAsync(TimeSpan.FromSeconds(5));
            await Assertions.Expect(browser.Page.GetByTestId("player-kick")).ToBeEnabledAsync();
            var telemetry = browser.Page.Locator("[data-overview-url*='GetOverviewTelemetry']");
            await Assertions.Expect(telemetry).ToContainTextAsync("Loading agent telemetry");
            var statistics = browser.Page.Locator("[data-overview-url*='GetOverviewStatistics']").First;
            await Assertions.Expect(statistics).ToContainTextAsync("Server statistics are currently unavailable");
            await Assertions.Expect(statistics.GetByRole(AriaRole.Button, new() { Name = "Retry" })).ToBeVisibleAsync();

            telemetryGate.Release();
            await Assertions.Expect(telemetry).ToContainTextAsync("Healthy");
            await Assertions.Expect(telemetry).ToContainTextAsync("17");
            await Assertions.Expect(browser.Page.GetByTestId("player-kick")).ToBeEnabledAsync();
            browser.AssertNoBrowserErrors();
        }
        finally
        {
            telemetryGate.Release();
        }
    }

    [Fact]
    public async Task DashboardPanelsLoadIndependentlyAndFailedPanelCanRetry()
    {
        await using var browser = await BrowserFixture.CreateAsync(TestPrincipalProfiles.SeniorAdmin);
        var summaryGate = new RequestGate(hold: true);
        var leaderboardRequests = 0;
        await browser.Page.RouteAsync("**/Dashboard/GetOverviewSummary", async route =>
        {
            await summaryGate.WaitAsync();
            await route.FulfillAsync(new() { ContentType = "text/html", Body = "<p>Summary loaded</p>" });
        });
        await browser.Page.RouteAsync("**/Dashboard/GetOverviewLeaderboard", async route =>
        {
            var first = Interlocked.Increment(ref leaderboardRequests) == 1;
            await route.FulfillAsync(new() { Status = first ? 503 : 200, ContentType = "text/html", Body = first ? "" : "<p>Leaderboard loaded</p>" });
        });
        await browser.Page.RouteAsync("**/Dashboard/GetOverviewTrend", route =>
            route.FulfillAsync(new() { ContentType = "text/html", Body = "<p>Trend loaded</p>" }));
        try
        {
            var response = await browser.Page.GotoAsync(new Uri(browser.Host.BaseAddress, "/Dashboard").AbsoluteUri,
                new PageGotoOptions { WaitUntil = WaitUntilState.DOMContentLoaded });
            Assert.True(response?.Ok);
            await summaryGate.Entered.WaitAsync(TimeSpan.FromSeconds(5));
            await Assertions.Expect(browser.Page.Locator("[data-overview-url*='GetOverviewTrend']")).ToContainTextAsync("Trend loaded");
            var leaderboard = browser.Page.Locator("[data-overview-url*='GetOverviewLeaderboard']");
            await leaderboard.GetByRole(AriaRole.Button, new() { Name = "Retry" }).ClickAsync();
            await Assertions.Expect(leaderboard).ToContainTextAsync("Leaderboard loaded");
            summaryGate.Release();
            await Assertions.Expect(browser.Page.Locator("[data-overview-url*='GetOverviewSummary']")).ToContainTextAsync("Summary loaded");
        }
        finally
        {
            summaryGate.Release();
        }
    }
}
