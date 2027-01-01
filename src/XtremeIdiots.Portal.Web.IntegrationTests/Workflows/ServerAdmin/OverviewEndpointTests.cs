using Moq;
using MX.Api.Abstractions;
using Newtonsoft.Json;
using System.Net;
using XtremeIdiots.Portal.Repository.Abstractions.Constants.V1;
using XtremeIdiots.Portal.Repository.Abstractions.Models.V1.Dashboard;
using XtremeIdiots.Portal.Repository.Abstractions.Models.V1.GameServers;
using XtremeIdiots.Portal.Repository.Abstractions.Models.V1.Players;
using XtremeIdiots.Portal.Web.IntegrationTests.Authentication;
using XtremeIdiots.Portal.Web.IntegrationTests.Hosting;
using XtremeIdiots.Portal.Web.IntegrationTests.Synchronization;
using XtremeIdiots.Portal.Web.Services;

namespace XtremeIdiots.Portal.Web.IntegrationTests.Workflows.ServerAdmin;

[Trait("Category", "HttpIntegration")]
public sealed class OverviewEndpointTests
{
    [Theory]
    [InlineData("/ServerAdmin/GetRconPlayers")]
    [InlineData("/ServerAdmin/GetOverviewStatistics")]
    [InlineData("/MapManager/Manage")]
    public async Task VoiceGameOperations_ReturnExplicitUnsupportedStatus(string path)
    {
        var scenario = new MapControlScenario();
        var properties = Newtonsoft.Json.Linq.JObject.FromObject(scenario.GameServer);
        properties[nameof(GameServerDto.GameType)] = nameof(GameType.TeamSpeak3);
        var voice = properties.ToObject<GameServerDto>()!;
        scenario.RepositoryClient.Setup(r => r.GameServers.V1.GetGameServer(scenario.GameServerId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<GameServerDto>(HttpStatusCode.OK, new ApiResponse<GameServerDto>(voice)));
        await using var host = await PortalWebTestHost.CreateAsync(scenario.ConfigureServices);
        host.Client.DefaultRequestHeaders.Add(TestAuthenticationDefaults.HeaderName, TestPrincipalProfiles.SeniorAdmin);

        using var response = await host.Client.GetAsync($"{path}/{scenario.GameServerId}");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("not supported", await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task VoiceMetadata_RemainsManageableWithoutGameSiegeControls()
    {
        var scenario = new MapControlScenario();
        var properties = Newtonsoft.Json.Linq.JObject.FromObject(scenario.GameServer);
        properties[nameof(GameServerDto.GameType)] = nameof(GameType.TeamSpeak3);
        properties[nameof(GameServerDto.Title)] = "Synthetic voice metadata";
        var voice = properties.ToObject<GameServerDto>()!;
        scenario.RepositoryClient.Setup(r => r.GameServers.V1.GetGameServer(scenario.GameServerId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<GameServerDto>(HttpStatusCode.OK, new ApiResponse<GameServerDto>(voice)));
        await using var host = await PortalWebTestHost.CreateAsync(scenario.ConfigureServices);
        host.Client.DefaultRequestHeaders.Add(TestAuthenticationDefaults.HeaderName, TestPrincipalProfiles.SeniorAdmin);

        using var response = await host.Client.GetAsync($"/GameServers/Details/{scenario.GameServerId}");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var html = await response.Content.ReadAsStringAsync();
        Assert.Contains(voice.Title!, html, StringComparison.Ordinal);
        Assert.DoesNotContain("Enable Siege Mode", html, StringComparison.Ordinal);
        Assert.Contains($"/GameServers/Edit/{scenario.GameServerId}", html, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("/ServerAdmin/ChatLogIndex")]
    [InlineData("/ServerAdmin/ServerEventsIndex")]
    public async Task GameEventSelectors_ExcludeVoice(string path)
    {
        var scenario = new MapControlScenario();
        await using var host = await PortalWebTestHost.CreateAsync(scenario.ConfigureServices);
        host.Client.DefaultRequestHeaders.Add(TestAuthenticationDefaults.HeaderName, TestPrincipalProfiles.SeniorAdmin);

        using var response = await host.Client.GetAsync(path);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var html = await response.Content.ReadAsStringAsync();
        Assert.Contains($"<option value=\"{GameType.CallOfDuty4}\">", html, StringComparison.Ordinal);
        Assert.DoesNotContain($"<option value=\"{GameType.TeamSpeak3}\">", html, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("/ServerAdmin", false)]
    [InlineData("/Status/AgentStatus", false)]
    [InlineData("/GameServers", true)]
    public async Task MixedInventory_PreservesGenericVoiceManagementButExcludesGameOperations(string path, bool includesVoice)
    {
        var scenario = new MapControlScenario();
        var properties = Newtonsoft.Json.Linq.JObject.FromObject(scenario.GameServer);
        properties[nameof(GameServerDto.GameServerId)] = Guid.NewGuid();
        properties[nameof(GameServerDto.GameType)] = nameof(GameType.TeamSpeak3);
        properties[nameof(GameServerDto.Title)] = "Synthetic voice inventory";
        properties[nameof(GameServerDto.AgentEnabled)] = true;
        var voice = properties.ToObject<GameServerDto>()!;
        scenario.RepositoryClient.Setup(r => r.GameServers.V1.GetGameServers(
                It.IsAny<GameType[]?>(), It.IsAny<Guid[]?>(), It.IsAny<GameServerFilter?>(),
                0, It.IsAny<int>(), GameServerOrder.ServerListPosition, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<CollectionModel<GameServerDto>>(HttpStatusCode.OK,
                new ApiResponse<CollectionModel<GameServerDto>>(new CollectionModel<GameServerDto>([voice, scenario.GameServer]))));
        await using var host = await PortalWebTestHost.CreateAsync(scenario.ConfigureServices);
        host.Client.DefaultRequestHeaders.Add(TestAuthenticationDefaults.HeaderName, TestPrincipalProfiles.SeniorAdmin);

        using var response = await host.Client.GetAsync(path);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var html = await response.Content.ReadAsStringAsync();
        Assert.Contains(scenario.GameServer.Title!, html, StringComparison.Ordinal);
        Assert.Equal(includesVoice, html.Contains(voice.Title!, StringComparison.Ordinal));
    }

    [Fact]
    public async Task DashboardUtilization_ExcludesVoiceServers()
    {
        var scenario = new MapControlScenario();
        var utilization = JsonConvert.DeserializeObject<ServerUtilizationCollectionDto>(JsonConvert.SerializeObject(new
        {
            Servers = new[]
            {
                new { ServerId = Guid.NewGuid(), Title = "Game utilization", GameType = "CallOfDuty4" },
                new { ServerId = Guid.NewGuid(), Title = "Voice utilization", GameType = "TeamSpeak3" }
            }
        }))!;
        scenario.RepositoryClient.Setup(r => r.Dashboard.V1.GetServerUtilization(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<ServerUtilizationCollectionDto>(HttpStatusCode.OK, new ApiResponse<ServerUtilizationCollectionDto>(utilization)));
        await using var host = await PortalWebTestHost.CreateAsync(scenario.ConfigureServices);
        host.Client.DefaultRequestHeaders.Add(TestAuthenticationDefaults.HeaderName, TestPrincipalProfiles.SeniorAdmin);

        using var response = await host.Client.GetAsync("/Dashboard/GetOverviewUtilization");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var html = await response.Content.ReadAsStringAsync();
        Assert.Contains("Game utilization", html, StringComparison.Ordinal);
        Assert.DoesNotContain("Voice utilization", html, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task PublicLivePlayersDistinguishesUpstreamFailureFromSuccessfulEmptySnapshot(bool upstreamUnavailable, bool metadataUnavailable)
    {
        var scenario = new MapControlScenario();
        var properties = Newtonsoft.Json.Linq.JObject.FromObject(scenario.GameServer);
        properties[nameof(GameServerDto.ServerListEnabled)] = true;
        var publicServer = properties.ToObject<GameServerDto>();
        var serverResult = metadataUnavailable
            ? new ApiResult<GameServerDto>(HttpStatusCode.ServiceUnavailable)
            : new ApiResult<GameServerDto>(HttpStatusCode.OK, new ApiResponse<GameServerDto>(publicServer));
        scenario.RepositoryClient.Setup(r => r.GameServers.V1.GetGameServer(scenario.GameServerId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(serverResult);
        var result = upstreamUnavailable
            ? new ApiResult<CollectionModel<LivePlayerDto>>(HttpStatusCode.ServiceUnavailable)
            : new ApiResult<CollectionModel<LivePlayerDto>>(HttpStatusCode.OK,
                new ApiResponse<CollectionModel<LivePlayerDto>>(new CollectionModel<LivePlayerDto>([])));
        scenario.RepositoryClient.Setup(r => r.LiveStatus.V1.GetGameServerLivePlayers(scenario.GameServerId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(result);
        await using var host = await PortalWebTestHost.CreateAsync(scenario.ConfigureServices);

        using var response = await host.Client.GetAsync($"/Servers/GetLivePlayers/{scenario.GameServerId}");
        var unavailable = upstreamUnavailable || metadataUnavailable;
        Assert.Equal(unavailable ? HttpStatusCode.ServiceUnavailable : HttpStatusCode.OK, response.StatusCode);
        var json = Newtonsoft.Json.Linq.JObject.Parse(await response.Content.ReadAsStringAsync());
        if (unavailable)
        {
            Assert.Equal("Live player data is currently unavailable.", json.Value<string>("error"));
            Assert.Null(json["data"]);
        }
        else
        {
            Assert.Empty(Assert.IsType<Newtonsoft.Json.Linq.JArray>(json["data"]));
        }
    }

    [Fact]
    public async Task PublicLivePlayersDoesNotExposeIdentityOrConnectionDetails()
    {
        var scenario = new MapControlScenario();
        var properties = Newtonsoft.Json.Linq.JObject.FromObject(scenario.GameServer);
        properties[nameof(GameServerDto.ServerListEnabled)] = true;
        scenario.RepositoryClient.Setup(r => r.GameServers.V1.GetGameServer(scenario.GameServerId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<GameServerDto>(HttpStatusCode.OK, new ApiResponse<GameServerDto>(properties.ToObject<GameServerDto>())));
        var livePlayer = JsonConvert.DeserializeObject<LivePlayerDto>(JsonConvert.SerializeObject(new
        {
            LivePlayerId = Guid.NewGuid(),
            PlayerId = Guid.NewGuid(),
            GameServerServerId = scenario.GameServerId,
            Name = "Player",
            Num = 1,
            IpAddress = "203.0.113.12",
            ConnectedAtUtc = DateTime.UtcNow,
            TelemetryProperties = new Dictionary<string, string> { ["private"] = "private-value" }
        }))!;
        scenario.RepositoryClient.Setup(r => r.LiveStatus.V1.GetGameServerLivePlayers(scenario.GameServerId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<CollectionModel<LivePlayerDto>>(HttpStatusCode.OK,
                new ApiResponse<CollectionModel<LivePlayerDto>>(new CollectionModel<LivePlayerDto>([livePlayer]))));
        await using var host = await PortalWebTestHost.CreateAsync(scenario.ConfigureServices);

        using var response = await host.Client.GetAsync($"/Servers/GetLivePlayers/{scenario.GameServerId}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var json = Newtonsoft.Json.Linq.JObject.Parse(await response.Content.ReadAsStringAsync());
        var player = Assert.IsType<Newtonsoft.Json.Linq.JObject>(Assert.Single((Newtonsoft.Json.Linq.JArray)json["data"]!));
        Assert.Equal(new[] { "countryCode", "countryName", "currentSessionObservedSeconds", "name", "num", "ping", "score" },
            player.Properties().Select(p => p.Name).OrderBy(name => name, StringComparer.Ordinal));
        Assert.Equal(Newtonsoft.Json.Linq.JTokenType.Null, player["currentSessionObservedSeconds"]!.Type);
    }

    [Fact]
    public async Task PublicLivePlayersDoesNotReadRosterForNonPublicServer()
    {
        var scenario = new MapControlScenario();
        var properties = Newtonsoft.Json.Linq.JObject.FromObject(scenario.GameServer);
        properties[nameof(GameServerDto.ServerListEnabled)] = false;
        scenario.RepositoryClient.Setup(r => r.GameServers.V1.GetGameServer(scenario.GameServerId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<GameServerDto>(HttpStatusCode.OK, new ApiResponse<GameServerDto>(properties.ToObject<GameServerDto>())));
        await using var host = await PortalWebTestHost.CreateAsync(scenario.ConfigureServices);

        using var response = await host.Client.GetAsync($"/Servers/GetLivePlayers/{scenario.GameServerId}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var json = Newtonsoft.Json.Linq.JObject.Parse(await response.Content.ReadAsStringAsync());
        Assert.Empty(Assert.IsType<Newtonsoft.Json.Linq.JArray>(json["data"]));
        scenario.RepositoryClient.Verify(r => r.LiveStatus.V1.GetGameServerLivePlayers(scenario.GameServerId, It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task EmptyAgentStatusDoesNotRenderLoadingPanelOrRequestTelemetry()
    {
        var scenario = new MapControlScenario();
        scenario.RepositoryClient.Setup(r => r.GameServers.V1.GetGameServers(
                It.IsAny<GameType[]?>(), It.IsAny<Guid[]?>(), GameServerFilter.AgentEnabled,
                0, 100, GameServerOrder.ServerListPosition, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<CollectionModel<GameServerDto>>(HttpStatusCode.OK,
                new ApiResponse<CollectionModel<GameServerDto>>(new CollectionModel<GameServerDto>([]))));
        await using var host = await PortalWebTestHost.CreateAsync(scenario.ConfigureServices);
        host.Client.DefaultRequestHeaders.Add(TestAuthenticationDefaults.HeaderName, TestPrincipalProfiles.SeniorAdmin);

        using var response = await host.Client.GetAsync("/Status/AgentStatus");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var html = await response.Content.ReadAsStringAsync();
        Assert.Contains("No agent-enabled servers found.", html, StringComparison.Ordinal);
        Assert.DoesNotContain("Loading agent telemetry", html, StringComparison.Ordinal);
        Assert.DoesNotContain("GetOverviewTelemetry", html, StringComparison.Ordinal);
        Assert.DoesNotContain("overview-panels.js", html, StringComparison.Ordinal);
        scenario.AgentTelemetry.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DashboardDoesNotReportMissingOrUnavailableTelemetryAsActive(bool queryFails)
    {
        var scenario = new MapControlScenario();
        scenario.RepositoryClient.Setup(r => r.GameServers.V1.GetGameServers(
                It.IsAny<GameType[]?>(), It.IsAny<Guid[]?>(), GameServerFilter.AgentEnabled,
                0, 100, GameServerOrder.ServerListPosition, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<CollectionModel<GameServerDto>>(HttpStatusCode.OK,
                new ApiResponse<CollectionModel<GameServerDto>>(new CollectionModel<GameServerDto>([scenario.GameServer]))));
        var query = scenario.AgentTelemetry.Setup(t => t.GetAllServersStatusAsync(It.IsAny<CancellationToken>()));
        if (queryFails)
            query.ThrowsAsync(new InvalidOperationException("Telemetry unavailable"));
        else
            query.ReturnsAsync(Array.Empty<AgentServerSummary>());
        await using var host = await PortalWebTestHost.CreateAsync(scenario.ConfigureServices);
        host.Client.DefaultRequestHeaders.Add(TestAuthenticationDefaults.HeaderName, TestPrincipalProfiles.SeniorAdmin);

        using var response = await host.Client.GetAsync("/Dashboard/GetOverviewTelemetry");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var html = await response.Content.ReadAsStringAsync();
        if (queryFails)
        {
            Assert.Contains("Unavailable", html, StringComparison.Ordinal);
            Assert.DoesNotContain("Offline", html, StringComparison.Ordinal);
            Assert.DoesNotContain("Active", html, StringComparison.Ordinal);
        }
        else
        {
            Assert.Contains("0 Healthy", html, StringComparison.Ordinal);
            Assert.Contains("1 Unknown", html, StringComparison.Ordinal);
            Assert.DoesNotContain("1 Heartbeat overdue", html, StringComparison.Ordinal);
            Assert.DoesNotContain("Unavailable", html, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task ServerShellDoesNotCallTelemetryAndStillRendersDuringPendingPanelRequest()
    {
        var scenario = new MapControlScenario();
        var gate = new RequestGate(hold: true);
        scenario.AgentTelemetry.Setup(t => t.GetServerStatusAsync(scenario.GameServerId, It.IsAny<CancellationToken>()))
            .Returns(async (Guid _, CancellationToken token) =>
            {
                await gate.WaitAsync(token);
                return new AgentServerStatus { ActivityStatus = AgentActivityStatus.Active };
            });
        await using var host = await PortalWebTestHost.CreateAsync(scenario.ConfigureServices);
        host.Client.DefaultRequestHeaders.Add(TestAuthenticationDefaults.HeaderName, TestPrincipalProfiles.SeniorAdmin);
        using var shell = await host.Client.GetAsync($"/ServerAdmin/ServerDetail/{scenario.GameServerId}");
        Assert.Equal(HttpStatusCode.OK, shell.StatusCode);
        var html = await shell.Content.ReadAsStringAsync();
        Assert.Contains("sd-restartServer", html, StringComparison.Ordinal);
        Assert.Contains("GetOverviewStatistics", html, StringComparison.Ordinal);
        scenario.AgentTelemetry.Verify(t => t.GetServerStatusAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);

        var panel = host.Client.GetAsync($"/ServerAdmin/GetOverviewTelemetry/{scenario.GameServerId}");
        try
        {
            await gate.Entered.WaitAsync(TimeSpan.FromSeconds(5));
            using var secondShell = await host.Client.GetAsync($"/ServerAdmin/ServerDetail/{scenario.GameServerId}").WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(HttpStatusCode.OK, secondShell.StatusCode);
        }
        finally
        {
            gate.Release();
        }

        using var telemetry = await panel;
        Assert.Equal(HttpStatusCode.OK, telemetry.StatusCode);
        Assert.Contains("Healthy", await telemetry.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task PublicStatisticsRevalidateVisibilityEvenWithCachedOptionalDataAndNeverFetchAdminTelemetry()
    {
        var scenario = new MapControlScenario();
        var serverJson = JsonConvert.SerializeObject(scenario.GameServer);
        var properties = Newtonsoft.Json.Linq.JObject.Parse(serverJson);
        properties[nameof(GameServerDto.ServerListEnabled)] = true;
        var publicServer = properties.ToObject<GameServerDto>();
        scenario.RepositoryClient.Setup(r => r.GameServers.V1.GetGameServer(scenario.GameServerId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<GameServerDto>(HttpStatusCode.OK, new ApiResponse<GameServerDto>(publicServer)));
        await using var host = await PortalWebTestHost.CreateAsync(scenario.ConfigureServices);

        using var visible = await host.Client.GetAsync($"/Servers/GetOverviewStatistics/{scenario.GameServerId}");
        Assert.Equal(HttpStatusCode.OK, visible.StatusCode);
        Assert.Contains("Server statistics are currently unavailable", await visible.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        scenario.RepositoryClient.Setup(r => r.GameServers.V1.GetGameServer(scenario.GameServerId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<GameServerDto>(HttpStatusCode.OK, new ApiResponse<GameServerDto>(scenario.GameServer)));
        using var hidden = await host.Client.GetAsync($"/Servers/GetOverviewStatistics/{scenario.GameServerId}");
        Assert.Equal(HttpStatusCode.Redirect, hidden.StatusCode);
        Assert.Equal("/Errors/Display/404", hidden.Headers.Location?.ToString());
        Assert.DoesNotContain("data-chart-data", await hidden.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        scenario.AgentTelemetry.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task OptionalAdminPanelsRequireAuthenticationAndExistingFeaturePolicies()
    {
        var scenario = new MapControlScenario();
        await using var host = await PortalWebTestHost.CreateAsync(scenario.ConfigureServices);
        foreach (var path in new[]
        {
            $"/ServerAdmin/GetOverviewStatistics/{scenario.GameServerId}",
            $"/ServerAdmin/GetOverviewTelemetry/{scenario.GameServerId}",
            $"/ServerAdmin/GetOverviewBanFileMonitors/{scenario.GameServerId}",
            $"/ServerAdmin/GetRconPlayerSessions/{scenario.GameServerId}",
            "/Dashboard/GetOverviewSummary", "/Dashboard/GetOverviewLeaderboard", "/Dashboard/GetOverviewTrend",
            "/Dashboard/GetOverviewUtilization", "/Dashboard/GetOverviewTelemetry", "/Status/GetOverviewTelemetry"
        })
        {
            using var anonymous = await host.Client.GetAsync(path);
            Assert.Equal(HttpStatusCode.Redirect, anonymous.StatusCode);
            Assert.Contains("Login", anonymous.Headers.Location?.ToString(), StringComparison.OrdinalIgnoreCase);
        }

        using var request = new HttpRequestMessage(HttpMethod.Get, $"/ServerAdmin/GetOverviewStatistics/{scenario.GameServerId}");
        request.Headers.Add(TestAuthenticationDefaults.HeaderName, TestPrincipalProfiles.GameServerWriterWithoutRcon);
        using var denied = await host.Client.SendAsync(request);
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        using var sessionRequest = new HttpRequestMessage(HttpMethod.Get, $"/ServerAdmin/GetRconPlayerSessions/{scenario.GameServerId}");
        sessionRequest.Headers.Add(TestAuthenticationDefaults.HeaderName, TestPrincipalProfiles.GameServerWriterWithoutRcon);
        using var deniedSessions = await host.Client.SendAsync(sessionRequest);
        Assert.Equal(HttpStatusCode.Forbidden, deniedSessions.StatusCode);
        foreach (var (path, expectedStatus) in new[]
        {
            ($"/ServerAdmin/GetOverviewTelemetry/{scenario.GameServerId}?detailed=true", HttpStatusCode.Redirect),
            ($"/ServerAdmin/GetOverviewBanFileMonitors/{scenario.GameServerId}", HttpStatusCode.Forbidden)
        })
        {
            using var restricted = new HttpRequestMessage(HttpMethod.Get, path);
            restricted.Headers.Add(TestAuthenticationDefaults.HeaderName, TestPrincipalProfiles.LiveServerKick);
            using var response = await host.Client.SendAsync(restricted);
            Assert.Equal(expectedStatus, response.StatusCode);
            if (expectedStatus == HttpStatusCode.Redirect)
                Assert.Equal("/Errors/Display/403", response.Headers.Location?.ToString());
        }

        scenario.AgentTelemetry.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData(TestPrincipalProfiles.LiveServerKick, false)]
    [InlineData(TestPrincipalProfiles.SeniorAdmin, true)]
    public async Task DetailedTelemetryAlwaysRequiresPermissionEvenAfterBasicCacheWarm(string principal, bool canReadDetailed)
    {
        var scenario = new MapControlScenario();
        scenario.AgentTelemetry.Setup(t => t.GetServerStatusAsync(scenario.GameServerId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AgentServerStatus
            {
                ActivityStatus = AgentActivityStatus.Active,
                PlayersConnectedLastHour = 123,
                BansDetectedLast24h = 42,
                ModerationTriggersLast24h = 57,
                LastMapName = "restricted-telemetry-map"
            });
        await using var host = await PortalWebTestHost.CreateAsync(scenario.ConfigureServices);
        host.Client.DefaultRequestHeaders.Add(TestAuthenticationDefaults.HeaderName, principal);

        using var basic = await host.Client.GetAsync($"/ServerAdmin/GetOverviewTelemetry/{scenario.GameServerId}?detailed=false");
        Assert.Equal(HttpStatusCode.OK, basic.StatusCode);
        var basicHtml = await basic.Content.ReadAsStringAsync();
        Assert.Contains("Healthy", basicHtml, StringComparison.Ordinal);
        Assert.DoesNotContain("Players Connected/Hour", basicHtml, StringComparison.Ordinal);
        Assert.DoesNotContain("Bans Detected", basicHtml, StringComparison.Ordinal);
        Assert.DoesNotContain("Moderation Triggers", basicHtml, StringComparison.Ordinal);
        Assert.DoesNotContain("restricted-telemetry-map", basicHtml, StringComparison.Ordinal);

        using var detailed = await host.Client.GetAsync($"/ServerAdmin/GetOverviewTelemetry/{scenario.GameServerId}?detailed=true");
        if (canReadDetailed)
        {
            Assert.Equal(HttpStatusCode.OK, detailed.StatusCode);
            var html = await detailed.Content.ReadAsStringAsync();
            Assert.Contains("Players Connected/Hour", html, StringComparison.Ordinal);
            Assert.Contains("Bans Detected", html, StringComparison.Ordinal);
            Assert.Contains("Moderation Triggers", html, StringComparison.Ordinal);
            Assert.Contains("restricted-telemetry-map", html, StringComparison.Ordinal);
        }
        else
        {
            Assert.Equal(HttpStatusCode.Redirect, detailed.StatusCode);
            Assert.Equal("/Errors/Display/403", detailed.Headers.Location?.ToString());
            Assert.DoesNotContain("restricted-telemetry-map", await detailed.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        }

        scenario.AgentTelemetry.Verify(t => t.GetServerStatusAsync(scenario.GameServerId, It.IsAny<CancellationToken>()), Times.Once);
    }
}
