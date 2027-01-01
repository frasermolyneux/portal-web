using Microsoft.Extensions.DependencyInjection;
using Moq;
using MX.Api.Abstractions;
using Newtonsoft.Json;
using System.Net;
using XtremeIdiots.Portal.Repository.Abstractions.Constants.V1;
using XtremeIdiots.Portal.Repository.Abstractions.Models.V1.Dashboard;
using XtremeIdiots.Portal.Repository.Abstractions.Models.V1.GameServers;
using XtremeIdiots.Portal.Repository.Abstractions.Models.V1.LiveStatus;
using XtremeIdiots.Portal.Repository.Api.Client.V1;
using XtremeIdiots.Portal.Web.IntegrationTests.Authentication;
using XtremeIdiots.Portal.Web.IntegrationTests.Hosting;

namespace XtremeIdiots.Portal.Web.IntegrationTests.FeatureAccess;

[Trait("Category", "HttpIntegration")]
public sealed class DashboardMixedInventoryHttpTests
{
    [Fact]
    public async Task Summary_DisplaysGameOnlyCountsAcrossAllInventoryPages()
    {
        await using var host = await PortalWebTestHost.CreateAsync();
        var repository = Mock.Get(host.Services.GetRequiredService<IRepositoryApiClient>());
        var games = Enumerable.Range(0, 201).Select(index => Fixture<GameServerDto>(new
        {
            GameServerId = Guid.NewGuid(),
            GameType = GameType.CallOfDuty4,
            AgentEnabled = index < 2
        })).ToArray();
        var voiceId = Guid.NewGuid();
        var inventory = new[] { Fixture<GameServerDto>(new { GameServerId = voiceId, GameType = GameType.TeamSpeak3, AgentEnabled = true }) }
            .Concat(games).ToArray();
        repository.Setup(r => r.Dashboard.V1.GetDashboardSummary(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<DashboardSummaryDto>(HttpStatusCode.OK, new ApiResponse<DashboardSummaryDto>(
                Fixture<DashboardSummaryDto>(new { TotalServers = 3, OnlineServerCount = 3, TotalPlayersOnline = 111, UnclaimedBanCount = 23 }))));
        repository.Setup(r => r.GameServers.V1.GetGameServers(It.IsAny<GameType[]?>(), null, null,
                It.IsAny<int>(), 200, GameServerOrder.ServerListPosition, It.IsAny<CancellationToken>()))
            .ReturnsAsync((GameType[]? types, Guid[]? _, GameServerFilter? _, int skip, int take, GameServerOrder? _, CancellationToken _) =>
            {
                Assert.NotNull(types);
                Assert.Equal(Enum.GetValues<GameType>().Where(game => game != GameType.TeamSpeak3), types);
                var matching = inventory.Where(server => types.Contains(server.GameType)).ToArray();
                return new ApiResult<CollectionModel<GameServerDto>>(HttpStatusCode.OK,
                    new ApiResponse<CollectionModel<GameServerDto>>(new CollectionModel<GameServerDto>(matching.Skip(skip).Take(take)))
                    { Pagination = new ApiPagination(inventory.Length, matching.Length, skip, take) });
            });
        repository.Setup(r => r.LiveStatus.V1.GetAllGameServerLiveStatuses(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<CollectionModel<GameServerLiveStatusDto>>(HttpStatusCode.OK,
                new ApiResponse<CollectionModel<GameServerLiveStatusDto>>(new CollectionModel<GameServerLiveStatusDto>(
                [
                    Fixture<GameServerLiveStatusDto>(new { ServerId = games[0].GameServerId, IsOnline = true, CurrentPlayers = 5 }),
                    Fixture<GameServerLiveStatusDto>(new { ServerId = games[200].GameServerId, IsOnline = true, CurrentPlayers = 7 }),
                    Fixture<GameServerLiveStatusDto>(new { ServerId = games[1].GameServerId, IsOnline = false, CurrentPlayers = 100 }),
                    Fixture<GameServerLiveStatusDto>(new { ServerId = voiceId, IsOnline = true, CurrentPlayers = 99 })
                ]))));
        host.Client.DefaultRequestHeaders.Add(TestAuthenticationDefaults.HeaderName, TestPrincipalProfiles.SeniorAdmin);

        using var response = await host.Client.GetAsync("/Dashboard/GetOverviewSummary");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var html = WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());
        Assert.Contains(">1</span> <small class=\"text-muted fs-6\">/ 2</small>", html, StringComparison.Ordinal);
        Assert.Contains(">12</h2>", html, StringComparison.Ordinal);
        Assert.Contains(">23</h2>", html, StringComparison.Ordinal);
        Assert.DoesNotContain(">111</h2>", html, StringComparison.Ordinal);
        repository.Verify(r => r.GameServers.V1.GetGameServers(It.IsAny<GameType[]?>(), null, null, 200, 200,
            GameServerOrder.ServerListPosition, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Summary_MissingInventoryEvidenceDoesNotHideModeration()
    {
        await using var host = await PortalWebTestHost.CreateAsync();
        var repository = Mock.Get(host.Services.GetRequiredService<IRepositoryApiClient>());
        repository.Setup(r => r.Dashboard.V1.GetDashboardSummary(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<DashboardSummaryDto>(HttpStatusCode.OK, new ApiResponse<DashboardSummaryDto>(
                Fixture<DashboardSummaryDto>(new { TotalServers = 50, TotalPlayersOnline = 100, UnclaimedBanCount = 23 }))));
        repository.Setup(r => r.GameServers.V1.GetGameServers(It.IsAny<GameType[]?>(), null, null,
                0, 200, GameServerOrder.ServerListPosition, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<CollectionModel<GameServerDto>>(HttpStatusCode.OK,
                new ApiResponse<CollectionModel<GameServerDto>>(new CollectionModel<GameServerDto>([]))));
        repository.Setup(r => r.LiveStatus.V1.GetAllGameServerLiveStatuses(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<CollectionModel<GameServerLiveStatusDto>>(HttpStatusCode.OK,
                new ApiResponse<CollectionModel<GameServerLiveStatusDto>>(new CollectionModel<GameServerLiveStatusDto>([]))));
        host.Client.DefaultRequestHeaders.Add(TestAuthenticationDefaults.HeaderName, TestPrincipalProfiles.SeniorAdmin);

        using var response = await host.Client.GetAsync("/Dashboard/GetOverviewSummary");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var html = WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());
        Assert.Contains(">—</span>", html, StringComparison.Ordinal);
        Assert.Contains(">—</h2>", html, StringComparison.Ordinal);
        Assert.Contains(">23</h2>", html, StringComparison.Ordinal);
        Assert.DoesNotContain(">100</h2>", html, StringComparison.Ordinal);
    }

    private static T Fixture<T>(object value) => JsonConvert.DeserializeObject<T>(JsonConvert.SerializeObject(value))!;

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task Summary_ThrownDependenciesKeepModerationAndUnavailableGameCounts(bool failLive, bool timeout)
    {
        await using var host = await PortalWebTestHost.CreateAsync();
        var repository = Mock.Get(host.Services.GetRequiredService<IRepositoryApiClient>());
        repository.Setup(r => r.Dashboard.V1.GetDashboardSummary(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<DashboardSummaryDto>(HttpStatusCode.OK, new ApiResponse<DashboardSummaryDto>(
                Fixture<DashboardSummaryDto>(new { TotalPlayersOnline = 100, UnclaimedBanCount = 23 }))));
        var inventory = repository.Setup(r => r.GameServers.V1.GetGameServers(It.IsAny<GameType[]?>(), null, null,
            0, 200, GameServerOrder.ServerListPosition, It.IsAny<CancellationToken>()));
        if (!failLive)
            inventory.ThrowsAsync(timeout ? new TaskCanceledException("Dependency timeout") : new HttpRequestException("Inventory failure"));
        else
            inventory.ReturnsAsync(new ApiResult<CollectionModel<GameServerDto>>(HttpStatusCode.OK,
                new ApiResponse<CollectionModel<GameServerDto>>(new CollectionModel<GameServerDto>([]))
                { Pagination = new ApiPagination(0, 0, 0, 200) }));
        var live = repository.Setup(r => r.LiveStatus.V1.GetAllGameServerLiveStatuses(It.IsAny<CancellationToken>()));
        if (failLive)
            live.ThrowsAsync(new HttpRequestException("Live failure"));
        else
            live.ReturnsAsync(new ApiResult<CollectionModel<GameServerLiveStatusDto>>(HttpStatusCode.OK,
                new ApiResponse<CollectionModel<GameServerLiveStatusDto>>(new CollectionModel<GameServerLiveStatusDto>([]))));
        host.Client.DefaultRequestHeaders.Add(TestAuthenticationDefaults.HeaderName, TestPrincipalProfiles.SeniorAdmin);

        using var response = await host.Client.GetAsync("/Dashboard/GetOverviewSummary");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var html = WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());
        Assert.Contains(">—</span>", html, StringComparison.Ordinal);
        Assert.Contains(">—</h2>", html, StringComparison.Ordinal);
        Assert.Contains(">23</h2>", html, StringComparison.Ordinal);
        Assert.DoesNotContain(">100</h2>", html, StringComparison.Ordinal);
        repository.Verify(r => r.LiveStatus.V1.GetAllGameServerLiveStatuses(It.IsAny<CancellationToken>()), Times.Once);
    }
}
