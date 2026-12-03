using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Moq;
using MX.Api.Abstractions;
using System.Net;
using XtremeIdiots.Portal.Integrations.Servers.Abstractions.Models.V1.Maps;
using XtremeIdiots.Portal.Integrations.Servers.Api.Client.V1;
using XtremeIdiots.Portal.Repository.Abstractions.Constants.V1;
using XtremeIdiots.Portal.Repository.Abstractions.Models.V1.GameServers;
using XtremeIdiots.Portal.Repository.Abstractions.Models.V1.LiveStatus;
using XtremeIdiots.Portal.Repository.Abstractions.Models.V1.MapRotations;
using XtremeIdiots.Portal.Repository.Abstractions.Models.V1.Maps;
using XtremeIdiots.Portal.Repository.Api.Client.V1;
using XtremeIdiots.Portal.Web.IntegrationTests.Authentication;
using XtremeIdiots.Portal.Web.IntegrationTests.Hosting;

namespace XtremeIdiots.Portal.Web.IntegrationTests.FeatureAccess;

[Trait("Category", "HttpIntegration")]
public sealed class MapManagerAccessTests : IAsyncLifetime
{
    private readonly Guid serverId = Guid.NewGuid();
    private readonly Mock<IRepositoryApiClient> repository = new() { DefaultValue = DefaultValue.Mock };
    private readonly Mock<IServersApiClient> servers = new() { DefaultValue = DefaultValue.Mock };
    private PortalWebTestHost host = null!;

    public async Task InitializeAsync()
    {
        servers.Setup(x => x.Maps.V1.GetLoadedServerMapsFromHost(serverId))
            .ReturnsAsync(new ApiResult<ServerMapsCollectionDto>(HttpStatusCode.OK,
                new ApiResponse<ServerMapsCollectionDto>(new ServerMapsCollectionDto([]))));
        repository.Setup(x => x.Maps.V1.GetMaps(It.IsAny<GameType?>(), It.IsAny<string[]?>(), null,
            null, 0, 50, MapsOrder.MapNameAsc, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<CollectionModel<MapDto>>(HttpStatusCode.OK,
                new ApiResponse<CollectionModel<MapDto>>(new CollectionModel<MapDto>([]))));
        repository.Setup(x => x.MapRotations.V1.GetServerAssignments(null, serverId, null, 0, 20, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<CollectionModel<MapRotationServerAssignmentDto>>(HttpStatusCode.OK,
                new ApiResponse<CollectionModel<MapRotationServerAssignmentDto>>(new CollectionModel<MapRotationServerAssignmentDto>([]))));
        repository.Setup(x => x.MapRotations.V1.GetEffectiveServerRotation(serverId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<PublicServerRotationDto>(HttpStatusCode.OK,
                new ApiResponse<PublicServerRotationDto>(new PublicServerRotationDto { GameServerId = serverId })));
        repository.Setup(x => x.LiveStatus.V1.GetGameServerLiveStatus(serverId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<GameServerLiveStatusDto>(HttpStatusCode.NotFound));
        host = await PortalWebTestHost.CreateAsync(services =>
        {
            services.RemoveAll<IRepositoryApiClient>();
            services.AddSingleton(repository.Object);
            services.RemoveAll<IServersApiClient>();
            services.AddSingleton(servers.Object);
        });
    }

    public async Task DisposeAsync()
    {
        await host.DisposeAsync();
    }

    [Theory]
    [InlineData(TestPrincipalProfiles.HeadAdminCod5, GameType.CallOfDuty5, true)]
    [InlineData(TestPrincipalProfiles.GameAdmin, GameType.CallOfDuty4, true)]
    [InlineData(TestPrincipalProfiles.GameAdmin, GameType.CallOfDuty4x, true)]
    [InlineData(TestPrincipalProfiles.HeadAdminCod5, GameType.CallOfDuty4, false)]
    [InlineData(TestPrincipalProfiles.GameAdmin, GameType.CallOfDuty5, false)]
    [InlineData(TestPrincipalProfiles.Moderator, GameType.CallOfDuty4, false)]
    public async Task Manage_UsesResolvedServerGameTypeForAccess(string profile, GameType gameType, bool allowed)
    {
        var server = Newtonsoft.Json.JsonConvert.DeserializeObject<GameServerDto>(
            Newtonsoft.Json.JsonConvert.SerializeObject(new
            {
                GameServerId = serverId,
                GameType = gameType,
                Title = "Synthetic map server",
                Hostname = "192.0.2.10",
                QueryPort = 28960
            }));
        repository.Setup(x => x.GameServers.V1.GetGameServer(serverId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<GameServerDto>(HttpStatusCode.OK, new ApiResponse<GameServerDto>(server)));
        using var request = new HttpRequestMessage(HttpMethod.Get, $"/MapManager/Manage/{serverId}");
        request.Headers.Add(TestAuthenticationDefaults.HeaderName, profile);

        using var response = await host.Client.SendAsync(request);

        Assert.Equal(allowed ? HttpStatusCode.OK : HttpStatusCode.Redirect, response.StatusCode);
        if (allowed)
            Assert.Contains("Synthetic map server", await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        else
            Assert.Equal("/Errors/Display/401", response.Headers.Location?.ToString());
        servers.Verify(x => x.Maps.V1.GetLoadedServerMapsFromHost(serverId), allowed ? Times.Once() : Times.Never());
    }

    [Fact]
    public async Task Manage_RequiresAuthenticationBeforeLoadingServer()
    {
        using var response = await host.Client.GetAsync($"/MapManager/Manage/{serverId}");

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Contains("/Identity/Login?ReturnUrl=", response.Headers.Location?.OriginalString, StringComparison.Ordinal);
        repository.Verify(x => x.GameServers.V1.GetGameServer(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never());
        servers.Verify(x => x.Maps.V1.GetLoadedServerMapsFromHost(It.IsAny<Guid>()), Times.Never());
    }

    [Theory]
    [InlineData(TestPrincipalProfiles.HeadAdminCod5, GameType.CallOfDuty5, true)]
    [InlineData(TestPrincipalProfiles.GameAdmin, GameType.CallOfDuty4, true)]
    [InlineData(TestPrincipalProfiles.GameAdmin, GameType.CallOfDuty5, false)]
    [InlineData(TestPrincipalProfiles.Moderator, GameType.CallOfDuty4, false)]
    public async Task RotationHealth_RequiresTheResolvedServersReadAccess(string profile, GameType gameType, bool allowed)
    {
        var server = Newtonsoft.Json.JsonConvert.DeserializeObject<GameServerDto>(
            Newtonsoft.Json.JsonConvert.SerializeObject(new { GameServerId = serverId, GameType = gameType, Title = "Synthetic server" }));
        repository.Setup(x => x.GameServers.V1.GetGameServer(serverId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<GameServerDto>(HttpStatusCode.OK, new ApiResponse<GameServerDto>(server)));
        using var request = new HttpRequestMessage(HttpMethod.Get, $"/MapManager/GetRotationHealth/{serverId}");
        request.Headers.Add(TestAuthenticationDefaults.HeaderName, profile);

        using var response = await host.Client.SendAsync(request);

        Assert.Equal(allowed ? HttpStatusCode.OK : HttpStatusCode.Redirect, response.StatusCode);
        repository.Verify(x => x.MapRotations.V1.GetServerAssignments(null, serverId, null, 0, 20, It.IsAny<CancellationToken>()),
            allowed ? Times.Once() : Times.Never());
        servers.Verify(x => x.Maps.V1.GetLoadedServerMapsFromHost(It.IsAny<Guid>()), Times.Never);
        if (allowed)
        {
            Assert.True(response.Headers.CacheControl?.NoStore);
            var json = Newtonsoft.Json.Linq.JObject.Parse(await response.Content.ReadAsStringAsync());
            Assert.Equal(["assignments", "assignmentsAvailable", "mapFiles", "snapshot"], json.Properties().Select(item => item.Name).Order(StringComparer.Ordinal));
        }
    }

    [Fact]
    public async Task RotationHealth_RequiresAuthenticationBeforeLoadingServer()
    {
        using var response = await host.Client.GetAsync($"/MapManager/GetRotationHealth/{serverId}");
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Contains("/Identity/Login?ReturnUrl=", response.Headers.Location?.OriginalString, StringComparison.Ordinal);
        repository.Verify(x => x.GameServers.V1.GetGameServer(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Manage_ObservedMapNameMatchesCatalogueMetadataIgnoringCase()
    {
        var server = Newtonsoft.Json.JsonConvert.DeserializeObject<GameServerDto>(
            Newtonsoft.Json.JsonConvert.SerializeObject(new { GameServerId = serverId, GameType = GameType.CallOfDuty4, Title = "Synthetic server" }));
        var map = Newtonsoft.Json.JsonConvert.DeserializeObject<MapDto>(
            Newtonsoft.Json.JsonConvert.SerializeObject(new { MapId = Guid.NewGuid(), MapName = "mp_custom", MapStatus = MapHealthStatus.Blacklisted }));
        repository.Setup(x => x.GameServers.V1.GetGameServer(serverId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<GameServerDto>(HttpStatusCode.OK, new ApiResponse<GameServerDto>(server)));
        repository.Setup(x => x.Maps.V1.GetMaps(It.IsAny<GameType?>(), It.IsAny<string[]?>(), null,
            null, 0, 50, MapsOrder.MapNameAsc, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<CollectionModel<MapDto>>(HttpStatusCode.OK,
                new ApiResponse<CollectionModel<MapDto>>(new CollectionModel<MapDto>([map!]))));
        repository.Setup(x => x.MapRotations.V1.GetEffectiveServerRotation(serverId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<PublicServerRotationDto>(HttpStatusCode.OK,
                new ApiResponse<PublicServerRotationDto>(new PublicServerRotationDto
                {
                    GameServerId = serverId,
                    IsAvailable = true,
                    Source = RotationSource.ServerObserved,
                    Maps = [new() { MapName = "MP_CUSTOM", GameMode = "WaR" }]
                })));
        using var request = new HttpRequestMessage(HttpMethod.Get, $"/MapManager/Manage/{serverId}");
        request.Headers.Add(TestAuthenticationDefaults.HeaderName, TestPrincipalProfiles.GameAdmin);

        using var response = await host.Client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var html = await response.Content.ReadAsStringAsync();
        Assert.Contains("MP_CUSTOM", html, StringComparison.Ordinal);
        Assert.Contains("WaR", html, StringComparison.Ordinal);
        Assert.Contains("Blacklisted", html, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Manage_UsesEntryIdOrNativeGameTypeForSharedMapNames(bool hasEntryId)
    {
        var server = Newtonsoft.Json.JsonConvert.DeserializeObject<GameServerDto>(
            Newtonsoft.Json.JsonConvert.SerializeObject(new { GameServerId = serverId, GameType = GameType.CallOfDuty4x, Title = "Synthetic server" }));
        var selected = Newtonsoft.Json.JsonConvert.DeserializeObject<MapDto>(
            Newtonsoft.Json.JsonConvert.SerializeObject(new
            {
                MapId = Guid.NewGuid(),
                GameType = hasEntryId ? GameType.CallOfDuty4 : GameType.CallOfDuty4x,
                MapName = "mp_shared",
                MapStatus = MapHealthStatus.Blacklisted,
                MapImageUri = "https://example.test/selected.png"
            }))!;
        var other = Newtonsoft.Json.JsonConvert.DeserializeObject<MapDto>(
            Newtonsoft.Json.JsonConvert.SerializeObject(new
            {
                MapId = Guid.NewGuid(),
                GameType = hasEntryId ? GameType.CallOfDuty4x : GameType.CallOfDuty4,
                MapName = "MP_SHARED",
                MapStatus = MapHealthStatus.OK,
                MapImageUri = "https://example.test/other.png"
            }))!;
        repository.Setup(x => x.GameServers.V1.GetGameServer(serverId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<GameServerDto>(HttpStatusCode.OK, new ApiResponse<GameServerDto>(server)));
        repository.Setup(x => x.Maps.V1.GetMaps(It.IsAny<GameType?>(), It.IsAny<string[]?>(), null,
            null, 0, 50, MapsOrder.MapNameAsc, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<CollectionModel<MapDto>>(HttpStatusCode.OK,
                new ApiResponse<CollectionModel<MapDto>>(new CollectionModel<MapDto>([other, selected]))));
        repository.Setup(x => x.MapRotations.V1.GetEffectiveServerRotation(serverId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<PublicServerRotationDto>(HttpStatusCode.OK,
                new ApiResponse<PublicServerRotationDto>(new PublicServerRotationDto
                {
                    GameServerId = serverId,
                    IsAvailable = true,
                    Source = RotationSource.ServerObserved,
                    Maps = [new() { MapId = hasEntryId ? selected.MapId : null, MapName = "Mp_Shared" }]
                })));
        using var request = new HttpRequestMessage(HttpMethod.Get, $"/MapManager/Manage/{serverId}");
        request.Headers.Add(TestAuthenticationDefaults.HeaderName, TestPrincipalProfiles.GameAdmin);

        using var response = await host.Client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var html = await response.Content.ReadAsStringAsync();
        Assert.Contains("1 Blacklisted", html, StringComparison.Ordinal);
        Assert.Contains("https://example.test/selected.png", html, StringComparison.Ordinal);
        Assert.DoesNotContain("https://example.test/other.png", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Manage_DoesNotSubstituteSameNamedMetadataWhenEntryIdIsUnavailable()
    {
        var missingId = Guid.NewGuid();
        var server = Newtonsoft.Json.JsonConvert.DeserializeObject<GameServerDto>(
            Newtonsoft.Json.JsonConvert.SerializeObject(new { GameServerId = serverId, GameType = GameType.CallOfDuty4x, Title = "Synthetic server" }));
        var other = Newtonsoft.Json.JsonConvert.DeserializeObject<MapDto>(
            Newtonsoft.Json.JsonConvert.SerializeObject(new
            {
                MapId = Guid.NewGuid(),
                GameType = GameType.CallOfDuty4x,
                MapName = "mp_shared",
                MapStatus = MapHealthStatus.Blacklisted,
                MapImageUri = "https://example.test/other.png"
            }))!;
        repository.Setup(x => x.GameServers.V1.GetGameServer(serverId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<GameServerDto>(HttpStatusCode.OK, new ApiResponse<GameServerDto>(server)));
        repository.Setup(x => x.Maps.V1.GetMaps(It.IsAny<GameType?>(), It.IsAny<string[]?>(), null,
            null, 0, 50, MapsOrder.MapNameAsc, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<CollectionModel<MapDto>>(HttpStatusCode.OK,
                new ApiResponse<CollectionModel<MapDto>>(new CollectionModel<MapDto>([other]))));
        repository.Setup(x => x.Maps.V1.GetMap(missingId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<MapDto>(HttpStatusCode.NotFound));
        repository.Setup(x => x.MapRotations.V1.GetEffectiveServerRotation(serverId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<PublicServerRotationDto>(HttpStatusCode.OK,
                new ApiResponse<PublicServerRotationDto>(new PublicServerRotationDto
                {
                    GameServerId = serverId,
                    IsAvailable = true,
                    Source = RotationSource.PortalManaged,
                    Maps = [new() { MapId = missingId, MapName = "mp_shared" }]
                })));
        using var request = new HttpRequestMessage(HttpMethod.Get, $"/MapManager/Manage/{serverId}");
        request.Headers.Add(TestAuthenticationDefaults.HeaderName, TestPrincipalProfiles.GameAdmin);

        using var response = await host.Client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var html = await response.Content.ReadAsStringAsync();
        Assert.DoesNotContain("Blacklisted", html, StringComparison.Ordinal);
        Assert.DoesNotContain("https://example.test/other.png", html, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Manage_UsesEffectiveRotationWithoutInventingAnActiveAssignment(bool available)
    {
        var server = Newtonsoft.Json.JsonConvert.DeserializeObject<GameServerDto>(
            Newtonsoft.Json.JsonConvert.SerializeObject(new { GameServerId = serverId, GameType = GameType.CallOfDuty4, Title = "Synthetic server" }));
        repository.Setup(x => x.GameServers.V1.GetGameServer(serverId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<GameServerDto>(HttpStatusCode.OK, new ApiResponse<GameServerDto>(server)));
        repository.Setup(x => x.MapRotations.V1.GetEffectiveServerRotation(serverId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<PublicServerRotationDto>(HttpStatusCode.OK,
                new ApiResponse<PublicServerRotationDto>(new PublicServerRotationDto
                {
                    GameServerId = serverId,
                    IsAvailable = available,
                    Source = available ? RotationSource.ServerObserved : null,
                    Maps = available ? [new() { MapName = "mp_repeat", GameMode = "war" },
                        new() { MapName = "mp_repeat", GameMode = "dm" }] : []
                })));
        using var request = new HttpRequestMessage(HttpMethod.Get, $"/MapManager/Manage/{serverId}");
        request.Headers.Add(TestAuthenticationDefaults.HeaderName, TestPrincipalProfiles.GameAdmin);

        using var response = await host.Client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var html = await response.Content.ReadAsStringAsync();
        if (available)
        {
            Assert.Contains("Server observed", html, StringComparison.Ordinal);
            Assert.Contains("war", html, StringComparison.Ordinal);
            Assert.Contains("dm", html, StringComparison.Ordinal);
            Assert.Equal(2, System.Text.RegularExpressions.Regex.Count(html, "data-map-file-status=\"mp_repeat\""));
            Assert.DoesNotContain("sv_mapRotation (from RCON)", html, StringComparison.Ordinal);
        }
        else
        {
            Assert.Contains("No map rotation data available.", html, StringComparison.Ordinal);
        }
    }
}
