using Azure;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;
using Microsoft.ApplicationInsights;
using Microsoft.ApplicationInsights.Extensibility;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Moq;
using MX.Api.Abstractions;
using MX.GeoLocation.Abstractions.Models.V1_1;
using MX.GeoLocation.Api.Client.V1;
using MX.Observability.ApplicationInsights.Auditing;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System.Net;
using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Serialization;
using XtremeIdiots.Portal.Integrations.Forums;
using XtremeIdiots.Portal.Integrations.Servers.Abstractions.Models.V1.Rcon;
using XtremeIdiots.Portal.Integrations.Servers.Api.Client.V1;
using XtremeIdiots.Portal.Repository.Abstractions.Constants.V1;
using XtremeIdiots.Portal.Repository.Abstractions.Models.V1;
using XtremeIdiots.Portal.Repository.Abstractions.Models.V1.AdminActions;
using XtremeIdiots.Portal.Repository.Abstractions.Models.V1.ChatMessages;
using XtremeIdiots.Portal.Repository.Abstractions.Models.V1.Configurations;
using XtremeIdiots.Portal.Repository.Abstractions.Models.V1.GameServers;
using XtremeIdiots.Portal.Repository.Abstractions.Models.V1.MapRotations;
using XtremeIdiots.Portal.Repository.Abstractions.Models.V1.Maps;
using XtremeIdiots.Portal.Repository.Abstractions.Models.V1.Players;
using XtremeIdiots.Portal.Repository.Api.Client.V1;
using XtremeIdiots.Portal.Settings.Contracts.V1.Contracts.Cod4xPlugin;
using XtremeIdiots.Portal.Web.Auth.Constants;
using XtremeIdiots.Portal.Web.Controllers;
using XtremeIdiots.Portal.Web.Services;
using XtremeIdiots.Portal.Web.ViewModels;
using SystemTextJsonSerializer = System.Text.Json.JsonSerializer;

namespace XtremeIdiots.Portal.Web.Tests.Controllers;

public class ServerAdminControllerTests
{
    private readonly static JsonSerializerOptions cod4xPluginJsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly Mock<IAuthorizationService> mockAuthorizationService = new();
    private readonly Mock<IRepositoryApiClient> mockRepositoryApiClient = new(MockBehavior.Default) { DefaultValue = DefaultValue.Mock };
    private readonly Mock<IServersApiClient> mockServersApiClient = new(MockBehavior.Default) { DefaultValue = DefaultValue.Mock };
    private readonly Mock<IGeoLocationApiClient> mockGeoLocationClient = new();
    private readonly Mock<IAdminActionTopics> mockAdminActionTopics = new();
    private readonly IMemoryCache memoryCache = new MemoryCache(new MemoryCacheOptions());
    private readonly DependencyReadCoordinator enrichmentCoordinator = new();
    private readonly TelemetryClient telemetryClient = new(new TelemetryConfiguration());
    private readonly Mock<ILogger<ServerAdminController>> mockLogger = new();
    private readonly Mock<IConfiguration> mockConfiguration = new();
    private readonly Mock<ICod4xArtifactClientFactory> mockArtifactClientFactory = new();
    private readonly Mock<BlobContainerClient> mockArtifactContainer = new();
    private readonly Mock<BlobClient> mockArtifactBlob = new();
    private readonly IAuditLogger auditLogger = new Mock<IAuditLogger>().Object;

    public ServerAdminControllerTests()
    {
        mockConfiguration.Setup(x => x["CoD4xPluginLifecycle:ArtifactsStorageAccountName"]).Returns("testartifacts");
        mockConfiguration.Setup(x => x["CoD4xPluginLifecycle:ArtifactsContainerName"]).Returns("plugins");
        mockArtifactClientFactory.Setup(x => x.Create(It.IsAny<Uri>(), It.IsAny<string?>())).Returns(mockArtifactContainer.Object);
        mockArtifactContainer.Setup(x => x.GetBlobClient(It.IsAny<string>())).Returns(mockArtifactBlob.Object);
        mockArtifactContainer.Setup(x => x.GetBlobsByHierarchyAsync(
                It.IsAny<BlobTraits>(), It.IsAny<BlobStates>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns(AsyncPageable<BlobHierarchyItem>.FromPages([]));
        mockArtifactBlob.Setup(x => x.ExistsAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(Response.FromValue(true, Mock.Of<Response>()));
    }

    private ServerAdminController CreateSut(ClaimsPrincipal? user = null)
    {
        var controller = new ServerAdminController(
            mockAuthorizationService.Object,
            mockRepositoryApiClient.Object,
            mockServersApiClient.Object,
            new IpIntelligenceService(mockGeoLocationClient.Object, memoryCache, enrichmentCoordinator, Mock.Of<ILogger<IpIntelligenceService>>()),
            new PlayerProfileService(mockRepositoryApiClient.Object, memoryCache, enrichmentCoordinator, Mock.Of<ILogger<PlayerProfileService>>()),
            mockAdminActionTopics.Object,
            memoryCache,
            new AdminServerRotationService(mockRepositoryApiClient.Object, mockServersApiClient.Object,
                Mock.Of<IMapMetadataService>(), enrichmentCoordinator, Mock.Of<ILogger<AdminServerRotationService>>()),
            mockArtifactClientFactory.Object,
            telemetryClient,
            mockLogger.Object,
            mockConfiguration.Object,
            auditLogger);

        var httpContext = new DefaultHttpContext
        {
            User = user ?? new ClaimsPrincipal(new ClaimsIdentity("TestAuth"))
        };
        controller.ControllerContext = new ControllerContext { HttpContext = httpContext };
        controller.TempData = new TempDataDictionary(httpContext, Mock.Of<ITempDataProvider>());

        return controller;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task VoiceServer_RejectsGameRconWithoutDispatch(bool sendCommand)
    {
        var id = Guid.NewGuid();
        mockRepositoryApiClient.Setup(x => x.GameServers.V1.GetGameServer(id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<GameServerDto>(HttpStatusCode.OK,
                new ApiResponse<GameServerDto>(CreateGameServerDto(id, GameType.TeamSpeak3))));
        mockAuthorizationService
            .Setup(x => x.AuthorizeAsync(It.IsAny<ClaimsPrincipal>(), It.IsAny<object>(), AuthPolicies.GameServers_Admin_Rcon))
            .ReturnsAsync(AuthorizationResult.Success());

        var controller = CreateSut();
        var result = sendCommand
            ? await controller.SendSayCommand(id, "Synthetic message")
            : await controller.GetRconPlayers(id);

        Assert.Contains("not supported", Assert.IsType<string>(Assert.IsType<BadRequestObjectResult>(result).Value), StringComparison.Ordinal);
        mockServersApiClient.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task VoiceServer_DetailRedirectsToGenericManagementWithoutGameStatus()
    {
        var id = Guid.NewGuid();
        mockRepositoryApiClient.Setup(x => x.GameServers.V1.GetGameServer(id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<GameServerDto>(HttpStatusCode.OK,
                new ApiResponse<GameServerDto>(CreateGameServerDto(id, GameType.TeamSpeak3))));

        var result = Assert.IsType<RedirectToActionResult>(await CreateSut().ServerDetail(id));

        Assert.Equal("GameServers", result.ControllerName);
        Assert.Equal("Details", result.ActionName);
        mockRepositoryApiClient.Verify(x => x.LiveStatus.V1.GetGameServerLiveStatus(
            It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
        mockServersApiClient.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task GetMapRotation_UsesRepositoryEntriesIncludingRepeatedMapsAndModes()
    {
        var id = ConfigureEnrichmentTarget();
        mockRepositoryApiClient.Setup(x => x.MapRotations.V1.GetEffectiveServerRotation(id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<PublicServerRotationDto>(HttpStatusCode.OK, new ApiResponse<PublicServerRotationDto>(
                new PublicServerRotationDto
                {
                    GameServerId = id, IsAvailable = true, Source = RotationSource.ServerObserved,
                    Maps = [new() { MapName = "mp_repeat", GameMode = "war" }, new() { MapName = "mp_repeat", GameMode = "dm" }]
                })));

        var json = JObject.FromObject(Assert.IsType<JsonResult>(await CreateSut().GetMapRotation(id)).Value!);
        Assert.True(json.Value<bool>("success"));
        Assert.Equal(["war", "dm"], json["maps"]!.Select(map => map.Value<string>("GameMode")!).ToArray());
        mockServersApiClient.Verify(x => x.Cod4Rcon.V1.GetMaps(It.IsAny<Guid>()), Times.Never);
    }

    [Fact]
    public async Task GetRconPlayers_ReturnsLiveIdentityWithoutEnrichment()
    {
        var id = ConfigureEnrichmentTarget();
        var result = Assert.IsType<JsonResult>(await CreateSut().GetRconPlayers(id));
        var player = Assert.Single(JObject.FromObject(result.Value!)["data"]!);

        Assert.Equal("Live player", player.Value<string>("name"));
        Assert.Equal("live-guid", player.Value<string>("guid"));
        Assert.Null(player["playerId"]);
        Assert.Equal(JTokenType.Null, player["currentSessionObservedSeconds"]!.Type);
        mockRepositoryApiClient.Verify(x => x.Players.V1.GetPlayerByGameType(
            It.IsAny<GameType>(), It.IsAny<string>(), It.IsAny<PlayerEntityOptions>()), Times.Never);
        mockGeoLocationClient.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task GetRconPlayerEnrichment_UsesExactLookupAndSharesCacheAcrossRequests()
    {
        var id = ConfigureEnrichmentTarget();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<ApiResult<PlayerDto>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var profile = JsonConvert.DeserializeObject<PlayerDto>(
                                 /*lang=json,strict*/
                                 """{"playerId":"99999999-9999-9999-9999-999999999999","gameType":"CallOfDuty4","guid":"live-guid","username":"Profile"}""")!;
        mockRepositoryApiClient
            .Setup(x => x.Players.V1.GetPlayerByGameType(GameType.CallOfDuty4, "live-guid", PlayerEntityOptions.Tags))
            .Returns(() =>
            {
                entered.TrySetResult();
                return release.Task;
            });

        var first = CreateSut().GetRconPlayerEnrichment(id, 7, "live-guid", "");
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var second = CreateSut().GetRconPlayerEnrichment(id, 7, "live-guid", "");
        try
        {
            Assert.IsType<JsonResult>(await CreateSut().GetRconPlayers(id).WaitAsync(TimeSpan.FromSeconds(1)));
        }
        finally
        {
            release.TrySetResult(new ApiResult<PlayerDto>(HttpStatusCode.OK, new ApiResponse<PlayerDto>(profile)));
        }

        foreach (var result in await Task.WhenAll(first, second))
        {
            var model = Assert.IsType<RconPlayerEnrichmentViewModel>(Assert.IsType<JsonResult>(result).Value);
            Assert.Equal(profile.PlayerId, model.PlayerId);
            Assert.Equal("available", model.ProfileStatus);
        }

        mockRepositoryApiClient.Verify(x => x.Players.V1.GetPlayerByGameType(
            GameType.CallOfDuty4, "live-guid", PlayerEntityOptions.Tags), Times.Once);
        mockRepositoryApiClient.Verify(x => x.Players.V1.GetPlayers(
            It.IsAny<GameType?>(), It.IsAny<PlayersFilter?>(), It.IsAny<string>(), It.IsAny<int>(), It.IsAny<int>(),
            It.IsAny<PlayersOrder?>(), It.IsAny<PlayerEntityOptions>()), Times.Never);
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound, "notFound")]
    [InlineData(HttpStatusCode.ServiceUnavailable, "unavailable")]
    public async Task GetRconPlayerEnrichment_CachesMissingAndFailedProfiles(HttpStatusCode status, string expected)
    {
        var id = ConfigureEnrichmentTarget();
        mockRepositoryApiClient
            .Setup(x => x.Players.V1.GetPlayerByGameType(GameType.CallOfDuty4, "live-guid", PlayerEntityOptions.Tags))
            .ReturnsAsync(new ApiResult<PlayerDto>(status));

        for (var i = 0; i < 2; i++)
        {
            var result = Assert.IsType<JsonResult>(await CreateSut().GetRconPlayerEnrichment(id, 7, "live-guid", ""));
            var model = Assert.IsType<RconPlayerEnrichmentViewModel>(result.Value);
            Assert.Equal(expected, model.ProfileStatus);
            Assert.Null(model.PlayerId);
            Assert.True(model.ExpiresAtUtc <= DateTime.UtcNow.AddMinutes(1));
        }

        mockRepositoryApiClient.Verify(x => x.Players.V1.GetPlayerByGameType(
            GameType.CallOfDuty4, "live-guid", PlayerEntityOptions.Tags), Times.Once);
    }

    [Theory]
    [InlineData("other-guid", "203.0.113.7")]
    [InlineData("live-guid", "203.0.113.8")]
    public async Task GetRconPlayerEnrichment_RejectsStaleIdentityOrIp(string playerGuid, string ipAddress)
    {
        var id = ConfigureEnrichmentTarget("203.0.113.7");
        Assert.IsType<NotFoundObjectResult>(await CreateSut().GetRconPlayerEnrichment(id, 7, playerGuid, ipAddress));
        mockRepositoryApiClient.Verify(x => x.Players.V1.GetPlayerByGameType(
            It.IsAny<GameType>(), It.IsAny<string>(), It.IsAny<PlayerEntityOptions>()), Times.Never);
        mockGeoLocationClient.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task GetRconPlayerEnrichment_RequiresResourceAuthorization()
    {
        var id = ConfigureEnrichmentTarget();
        mockAuthorizationService
            .Setup(x => x.AuthorizeAsync(It.IsAny<ClaimsPrincipal>(), It.IsAny<object>(), AuthPolicies.GameServers_Admin_Rcon))
            .ReturnsAsync(AuthorizationResult.Failed());

        Assert.IsType<UnauthorizedResult>(await CreateSut().GetRconPlayerEnrichment(id, 7, "live-guid", ""));
        mockRepositoryApiClient.Verify(x => x.Players.V1.GetPlayerByGameType(
            It.IsAny<GameType>(), It.IsAny<string>(), It.IsAny<PlayerEntityOptions>()), Times.Never);
    }

    [Fact]
    public async Task GetRconPlayerEnrichment_DoesNotReportMissingRiskDataAsSafe()
    {
        var id = ConfigureEnrichmentTarget("203.0.113.7");
        mockRepositoryApiClient
            .Setup(x => x.Players.V1.GetPlayerByGameType(GameType.CallOfDuty4, "live-guid", PlayerEntityOptions.Tags))
            .ReturnsAsync(new ApiResult<PlayerDto>(HttpStatusCode.NotFound));
        mockGeoLocationClient
            .Setup(x => x.GeoLookup.V1_1.GetIpIntelligence("203.0.113.7", It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<IpIntelligenceDto>(
                HttpStatusCode.OK, new ApiResponse<IpIntelligenceDto>(new IpIntelligenceDto())));

        var result = Assert.IsType<JsonResult>(await CreateSut().GetRconPlayerEnrichment(id, 7, "live-guid", "203.0.113.7"));
        var model = Assert.IsType<RconPlayerEnrichmentViewModel>(result.Value);
        Assert.Equal("unavailable", model.IpIntelligenceStatus);
        Assert.Null(model.ProxyCheckRiskScore);
        Assert.Null(model.IsProxy);
        Assert.Null(model.IsVpn);
    }

    [Fact]
    public async Task GetRconPlayerEnrichment_CacheHitsDoNotWaitForUnrelatedMisses()
    {
        var cachedServer = ConfigureEnrichmentTarget();
        mockRepositoryApiClient
            .Setup(x => x.Players.V1.GetPlayerByGameType(GameType.CallOfDuty4, "live-guid", PlayerEntityOptions.Tags))
            .ReturnsAsync(new ApiResult<PlayerDto>(HttpStatusCode.NotFound));
        Assert.IsType<JsonResult>(await CreateSut().GetRconPlayerEnrichment(cachedServer, 7, "live-guid", ""));

        var slowServer = ConfigureEnrichmentTarget(playerGuid: "slow-guid");
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<ApiResult<PlayerDto>>(TaskCreationOptions.RunContinuationsAsynchronously);
        mockRepositoryApiClient
            .Setup(x => x.Players.V1.GetPlayerByGameType(GameType.CallOfDuty4, "slow-guid", PlayerEntityOptions.Tags))
            .Returns(() =>
            {
                entered.TrySetResult();
                return release.Task;
            });
        var slow = CreateSut().GetRconPlayerEnrichment(slowServer, 7, "slow-guid", "");
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        try
        {
            var cached = await CreateSut().GetRconPlayerEnrichment(cachedServer, 7, "live-guid", "")
                .WaitAsync(TimeSpan.FromSeconds(1));
            Assert.IsType<JsonResult>(cached);
            Assert.False(slow.IsCompleted);
        }
        finally
        {
            release.TrySetResult(new ApiResult<PlayerDto>(HttpStatusCode.NotFound));
            await slow;
        }
    }

    [Fact]
    public async Task GetRconPlayerEnrichment_CachesProfileDependencyTimeouts()
    {
        var id = ConfigureEnrichmentTarget();
        mockRepositoryApiClient
            .Setup(x => x.Players.V1.GetPlayerByGameType(GameType.CallOfDuty4, "live-guid", PlayerEntityOptions.Tags))
            .ThrowsAsync(new TaskCanceledException("Dependency timeout"));
        for (var i = 0; i < 2; i++)
        {
            var result = Assert.IsType<JsonResult>(await CreateSut().GetRconPlayerEnrichment(id, 7, "live-guid", ""));
            Assert.Equal("unavailable", Assert.IsType<RconPlayerEnrichmentViewModel>(result.Value).ProfileStatus);
        }

        mockRepositoryApiClient.Verify(x => x.Players.V1.GetPlayerByGameType(
            GameType.CallOfDuty4, "live-guid", PlayerEntityOptions.Tags), Times.Once);
    }

    [Fact]
    public async Task GetRconPlayerEnrichment_PropagatesRequestCancellationButCachesIntelligenceTimeouts()
    {
        var id = ConfigureEnrichmentTarget("203.0.113.7");
        mockRepositoryApiClient
            .Setup(x => x.Players.V1.GetPlayerByGameType(GameType.CallOfDuty4, "live-guid", PlayerEntityOptions.Tags))
            .ReturnsAsync(new ApiResult<PlayerDto>(HttpStatusCode.NotFound));
        using var cancellation = new CancellationTokenSource();
        mockGeoLocationClient
            .Setup(x => x.GeoLookup.V1_1.GetIpIntelligence("203.0.113.7", It.IsAny<CancellationToken>()))
            .Returns(async (string _, CancellationToken token) =>
            {
                await cancellation.CancelAsync();
                return await Task.FromCanceled<ApiResult<IpIntelligenceDto>>(token);
            });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            CreateSut().GetRconPlayerEnrichment(id, 7, "live-guid", "203.0.113.7", cancellation.Token));

        mockGeoLocationClient
            .Setup(x => x.GeoLookup.V1_1.GetIpIntelligence("203.0.113.7", It.IsAny<CancellationToken>()))
            .ThrowsAsync(new TaskCanceledException("Dependency timeout"));
        for (var i = 0; i < 2; i++)
        {
            var result = Assert.IsType<JsonResult>(await CreateSut().GetRconPlayerEnrichment(id, 7, "live-guid", "203.0.113.7"));
            Assert.Equal("unavailable", Assert.IsType<RconPlayerEnrichmentViewModel>(result.Value).IpIntelligenceStatus);
        }

        mockGeoLocationClient.Verify(x => x.GeoLookup.V1_1.GetIpIntelligence(
            "203.0.113.7", It.IsAny<CancellationToken>()), Times.Exactly(2));
    }

    [Fact]
    public async Task GetRconPlayerEnrichment_ReturnsCachedTagsOnlyWithPlayerReadPermission()
    {
        var id = ConfigureEnrichmentTarget();
        var profile = JsonConvert.DeserializeObject<PlayerDto>(
            /*lang=json,strict*/
            """{"playerId":"99999999-9999-9999-9999-999999999999","gameType":"CallOfDuty4","guid":"live-guid","username":"Profile","tags":[{"tagId":"88888888-8888-8888-8888-888888888888","tag":{"name":"Trusted","tagHtml":"<span class=\"badge bg-success\">Trusted</span>"}}]}""")!;
        mockRepositoryApiClient
            .Setup(x => x.Players.V1.GetPlayerByGameType(GameType.CallOfDuty4, "live-guid", PlayerEntityOptions.Tags))
            .ReturnsAsync(new ApiResult<PlayerDto>(HttpStatusCode.OK, new ApiResponse<PlayerDto>(profile)));
        mockAuthorizationService
            .Setup(x => x.AuthorizeAsync(It.IsAny<ClaimsPrincipal>(), GameType.CallOfDuty4, AuthPolicies.Players_Read))
            .ReturnsAsync(AuthorizationResult.Success());

        var allowed = Assert.IsType<RconPlayerEnrichmentViewModel>(
            Assert.IsType<JsonResult>(await CreateSut().GetRconPlayerEnrichment(id, 7, "live-guid", "")).Value);
        var tag = Assert.Single(allowed.Tags);
        Assert.Equal(Guid.Parse("88888888-8888-8888-8888-888888888888"), tag.TagId);
        Assert.Equal("Trusted", tag.Name);
        Assert.Equal("<span class=\"badge bg-success\">Trusted</span>", tag.TagHtml);

        mockAuthorizationService
            .Setup(x => x.AuthorizeAsync(It.IsAny<ClaimsPrincipal>(), It.IsAny<object>(), AuthPolicies.Players_Read))
            .ReturnsAsync(AuthorizationResult.Success());
        mockAuthorizationService
            .Setup(x => x.AuthorizeAsync(It.IsAny<ClaimsPrincipal>(), GameType.CallOfDuty4, AuthPolicies.Players_Read))
            .ReturnsAsync(AuthorizationResult.Failed());
        var denied = Assert.IsType<RconPlayerEnrichmentViewModel>(
            Assert.IsType<JsonResult>(await CreateSut().GetRconPlayerEnrichment(id, 7, "live-guid", "")).Value);
        Assert.Empty(denied.Tags);
        mockRepositoryApiClient.Verify(x => x.Players.V1.GetPlayerByGameType(
            GameType.CallOfDuty4, "live-guid", PlayerEntityOptions.Tags), Times.Once);
        mockAuthorizationService.Verify(x => x.AuthorizeAsync(
            It.IsAny<ClaimsPrincipal>(), GameType.CallOfDuty4, AuthPolicies.Players_Read), Times.Exactly(2));
    }

    private Guid ConfigureEnrichmentTarget(string ipAddress = "", string playerGuid = "live-guid")
    {
        var id = Guid.NewGuid();
        mockRepositoryApiClient
            .Setup(x => x.GameServers.V1.GetGameServer(id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<GameServerDto>(HttpStatusCode.OK, new ApiResponse<GameServerDto>(CreateGameServerDto(id))));
        mockAuthorizationService
            .Setup(x => x.AuthorizeAsync(It.IsAny<ClaimsPrincipal>(), It.IsAny<object>(), AuthPolicies.GameServers_Admin_Rcon))
            .ReturnsAsync(AuthorizationResult.Success());
        mockAuthorizationService
            .Setup(x => x.AuthorizeAsync(It.IsAny<ClaimsPrincipal>(), It.IsAny<object>(), AuthPolicies.Players_Read))
            .ReturnsAsync(AuthorizationResult.Failed());
        var status = JsonConvert.DeserializeObject<RconStatusResponseDto>(JsonConvert.SerializeObject(new
        {
            Players = new[] { new { Num = 7, Guid = playerGuid, Name = "Live player", IpAddress = ipAddress, Rate = 25000 } }
        }));
        mockServersApiClient
            .Setup(x => x.Cod4Rcon.V1.Status(id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<RconStatusResponseDto>(HttpStatusCode.OK, new ApiResponse<RconStatusResponseDto>(status)));
        return id;
    }

    [Fact]
    public async Task SendSayCommand_WithLongMessage_ForwardsUntruncatedTrimmedMessage()
    {
        var serverId = Guid.NewGuid();
        var longMessage = new string('A', 400);
        var inputMessage = $"  {longMessage}  ";

        mockRepositoryApiClient
            .Setup(x => x.GameServers.V1.GetGameServer(serverId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<GameServerDto>(HttpStatusCode.OK, new ApiResponse<GameServerDto>(CreateGameServerDto(serverId, GameType.CallOfDuty4x))));

        mockAuthorizationService
            .Setup(x => x.AuthorizeAsync(It.IsAny<ClaimsPrincipal>(), It.IsAny<object>(), AuthPolicies.GameServers_Admin_Rcon))
            .ReturnsAsync(AuthorizationResult.Success());

        mockAuthorizationService
            .Setup(x => x.AuthorizeAsync(It.IsAny<ClaimsPrincipal>(), It.IsAny<object>(), AuthPolicies.GameServers_Admin_Rcon_Say))
            .ReturnsAsync(AuthorizationResult.Success());

        mockServersApiClient
            .Setup(x => x.CoD4xRcon.V1.Say(
                serverId,
                It.Is<CoD4xMessageRequestDto>(r => r.Message == longMessage),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<string>(HttpStatusCode.OK, new ApiResponse<string>("ok")));

        var sut = CreateSut();

        var result = await sut.SendSayCommand(serverId, inputMessage, CancellationToken.None);

        var jsonResult = Assert.IsType<JsonResult>(result);
        var payload = JObject.Parse(JsonConvert.SerializeObject(jsonResult.Value));
        Assert.True(payload.Value<bool>("success"));

        mockServersApiClient.Verify(x => x.CoD4xRcon.V1.Say(
            serverId,
            It.Is<CoD4xMessageRequestDto>(r => r.Message == longMessage),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task SendSayCommand_WithWhitespaceMessage_ReturnsValidationFailure()
    {
        var serverId = Guid.NewGuid();

        mockRepositoryApiClient
            .Setup(x => x.GameServers.V1.GetGameServer(serverId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<GameServerDto>(HttpStatusCode.OK, new ApiResponse<GameServerDto>(CreateGameServerDto(serverId, GameType.CallOfDuty4x))));

        mockAuthorizationService
            .Setup(x => x.AuthorizeAsync(It.IsAny<ClaimsPrincipal>(), It.IsAny<object>(), AuthPolicies.GameServers_Admin_Rcon))
            .ReturnsAsync(AuthorizationResult.Success());

        mockAuthorizationService
            .Setup(x => x.AuthorizeAsync(It.IsAny<ClaimsPrincipal>(), It.IsAny<object>(), AuthPolicies.GameServers_Admin_Rcon_Say))
            .ReturnsAsync(AuthorizationResult.Success());

        var sut = CreateSut();

        var result = await sut.SendSayCommand(serverId, "   ", CancellationToken.None);

        var jsonResult = Assert.IsType<JsonResult>(result);
        var payload = JObject.Parse(JsonConvert.SerializeObject(jsonResult.Value));
        Assert.False(payload.Value<bool>("success"));
        Assert.Equal("Message cannot be empty", payload.Value<string>("message"));

        mockServersApiClient.Verify(x => x.CoD4xRcon.V1.Say(
            It.IsAny<Guid>(),
            It.IsAny<CoD4xMessageRequestDto>(),
            It.IsAny<CancellationToken>()), Times.Never);
    }

    [Theory]
    [InlineData(GameType.CallOfDuty4, "RCON_MESSAGE_PARTIAL_FAILURE", "Dispatched 1 of 2 fragments. Do not retry the whole batch.")]
    [InlineData(GameType.CallOfDuty4x, "RCON_MESSAGE_PARTIAL_FAILURE", "Dispatched 1 of 2 fragments. Do not retry the whole batch.")]
    [InlineData(GameType.CallOfDuty4x, "RCON_OPERATION_FAILED", "Delivery outcome is unknown. Do not retry the whole batch.")]
    public async Task SendSayCommand_WithDeliveryFailure_ReturnsDeliveryDetails(GameType gameType, string errorCode, string detail)
    {
        var serverId = Guid.NewGuid();
        var error = new ApiError(errorCode, detail);

        mockRepositoryApiClient
            .Setup(x => x.GameServers.V1.GetGameServer(serverId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<GameServerDto>(HttpStatusCode.OK, new ApiResponse<GameServerDto>(CreateGameServerDto(serverId, gameType))));
        mockAuthorizationService
            .Setup(x => x.AuthorizeAsync(It.IsAny<ClaimsPrincipal>(), It.IsAny<object>(), AuthPolicies.GameServers_Admin_Rcon))
            .ReturnsAsync(AuthorizationResult.Success());
        mockAuthorizationService
            .Setup(x => x.AuthorizeAsync(It.IsAny<ClaimsPrincipal>(), It.IsAny<object>(), AuthPolicies.GameServers_Admin_Rcon_Say))
            .ReturnsAsync(AuthorizationResult.Success());
        mockServersApiClient
            .Setup(x => x.Cod4Rcon.V1.Say(serverId, It.IsAny<SayRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult(HttpStatusCode.BadGateway, new ApiResponse(error)));
        mockServersApiClient
            .Setup(x => x.CoD4xRcon.V1.Say(serverId, It.IsAny<CoD4xMessageRequestDto>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<string>(HttpStatusCode.BadGateway, new ApiResponse<string>(error)));

        var result = await CreateSut().SendSayCommand(serverId, "message", CancellationToken.None);

        var payload = JObject.Parse(JsonConvert.SerializeObject(Assert.IsType<JsonResult>(result).Value));
        Assert.False(payload.Value<bool>("success"));
        Assert.Equal(detail, payload.Value<string>("message"));
    }

    [Fact]
    public async Task SendSayCommand_WhenTransportFails_WarnsDeliveryIsUnconfirmed()
    {
        var serverId = Guid.NewGuid();
        mockRepositoryApiClient
            .Setup(x => x.GameServers.V1.GetGameServer(serverId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<GameServerDto>(HttpStatusCode.OK, new ApiResponse<GameServerDto>(CreateGameServerDto(serverId, GameType.CallOfDuty4x))));
        mockAuthorizationService
            .Setup(x => x.AuthorizeAsync(It.IsAny<ClaimsPrincipal>(), It.IsAny<object>(), AuthPolicies.GameServers_Admin_Rcon))
            .ReturnsAsync(AuthorizationResult.Success());
        mockAuthorizationService
            .Setup(x => x.AuthorizeAsync(It.IsAny<ClaimsPrincipal>(), It.IsAny<object>(), AuthPolicies.GameServers_Admin_Rcon_Say))
            .ReturnsAsync(AuthorizationResult.Success());
        mockServersApiClient
            .Setup(x => x.CoD4xRcon.V1.Say(serverId, It.IsAny<CoD4xMessageRequestDto>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new HttpRequestException("connection failed"));

        var result = await CreateSut().SendSayCommand(serverId, "message", CancellationToken.None);

        var payload = JObject.Parse(JsonConvert.SerializeObject(Assert.IsType<JsonResult>(result).Value));
        Assert.False(payload.Value<bool>("success"));
        Assert.Contains("could not be confirmed", payload.Value<string>("message"));
        Assert.Contains("before resending", payload.Value<string>("message"));
        mockServersApiClient.Verify(x => x.CoD4xRcon.V1.Say(
            serverId, It.IsAny<CoD4xMessageRequestDto>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task ServerDetail_WhenAuthorized_ShowsFeedEventsFlag()
    {
        var serverId = Guid.NewGuid();

        mockRepositoryApiClient
            .Setup(x => x.GameServers.V1.GetGameServer(serverId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<GameServerDto>(HttpStatusCode.OK, new ApiResponse<GameServerDto>(CreateGameServerDto(serverId, GameType.CallOfDuty4x))));

        mockRepositoryApiClient
            .Setup(x => x.LiveStatus.V1.GetGameServerLiveStatus(serverId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<Repository.Abstractions.Models.V1.LiveStatus.GameServerLiveStatusDto>(HttpStatusCode.OK));

        mockAuthorizationService
            .Setup(x => x.AuthorizeAsync(It.IsAny<ClaimsPrincipal>(), It.IsAny<object>(), It.IsAny<string>()))
            .ReturnsAsync(AuthorizationResult.Success());

        var sut = CreateSut();

        var result = await sut.ServerDetail(serverId, CancellationToken.None);

        var viewResult = Assert.IsType<ViewResult>(result);
        var model = Assert.IsType<ServerDetailViewModel>(viewResult.Model);

        Assert.True(model.CanViewFeedEvents);
    }

    [Fact]
    public async Task RequestCod4xPluginOperation_Install_WhenValid_QueuesOperationAndPreservesRuntimeState()
    {
        var serverId = Guid.NewGuid();
        var existingCod4xConfigJson = /*lang=json,strict*/ """
            {
              "schemaVersion": 1,
              "enabled": true,
              "pluginRootDirectory": "/plugins",
              "runtimeState": {
                "currentVersion": "1.2.3",
                "previousKnownGoodVersion": "1.2.2",
                "lastOperationId": "prev-op",
                "lastOperationStatus": "Succeeded",
                "lastOperationUtc": "2026-01-01T12:00:00Z",
                "lastError": null
              }
            }
            """;

        var existingCod4xConfiguration = JsonConvert.DeserializeObject<ConfigurationDto>(JsonConvert.SerializeObject(new
        {
            Namespace = Cod4xPluginSettingsConstants.Namespace,
            Configuration = existingCod4xConfigJson,
            LastModifiedUtc = DateTime.UtcNow
        }))!;

        mockRepositoryApiClient
            .Setup(x => x.GameServers.V1.GetGameServer(serverId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<GameServerDto>(HttpStatusCode.OK, new ApiResponse<GameServerDto>(CreateGameServerDto(serverId, GameType.CallOfDuty4x, GameServerPlatform.Windows))));

        mockAuthorizationService
            .Setup(x => x.AuthorizeAsync(It.IsAny<ClaimsPrincipal>(), It.IsAny<object>(), AuthPolicies.GameServers_Admin_CoD4xPluginLifecycle))
            .ReturnsAsync(AuthorizationResult.Success());

        mockRepositoryApiClient
            .Setup(x => x.GameServerConfigurations.V1.GetConfigurations(serverId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<CollectionModel<ConfigurationDto>>(
                HttpStatusCode.OK,
                new ApiResponse<CollectionModel<ConfigurationDto>>(new CollectionModel<ConfigurationDto>([existingCod4xConfiguration]))));

        UpsertConfigurationDto? capturedUpsertDto = null;
        mockRepositoryApiClient
            .Setup(x => x.GameServerConfigurations.V1.UpsertConfiguration(
                serverId,
                Cod4xPluginSettingsConstants.Namespace,
                It.IsAny<UpsertConfigurationDto>(),
                It.IsAny<CancellationToken>()))
            .Callback<Guid, string, UpsertConfigurationDto, CancellationToken>((_, _, dto, _) => capturedUpsertDto = dto)
            .ReturnsAsync(new ApiResult(HttpStatusCode.OK, new ApiResponse()));

        var sut = CreateSut();

        var result = await sut.RequestCod4xPluginOperation(
            serverId,
            Cod4xPluginOperationAction.Install,
            "1.2.4",
            CancellationToken.None);

        var jsonResult = Assert.IsType<JsonResult>(result);
        var payload = JObject.Parse(JsonConvert.SerializeObject(jsonResult.Value));
        Assert.True(payload.Value<bool>("success"));

        Assert.NotNull(capturedUpsertDto);
        Assert.NotNull(capturedUpsertDto!.Configuration);

        var serializedDocument = SystemTextJsonSerializer.Deserialize<Cod4xPluginSettingsDocument>(
            capturedUpsertDto.Configuration,
            cod4xPluginJsonOptions);

        Assert.NotNull(serializedDocument);
        Assert.NotNull(serializedDocument!.OperationRequest);
        Assert.Equal(Cod4xPluginOperationAction.Install, serializedDocument.OperationRequest!.Action);
        Assert.Equal("1.2.4", serializedDocument.OperationRequest.TargetVersion);
        Assert.NotNull(serializedDocument.OperationRequest.ExtensionData);
        Assert.True(serializedDocument.OperationRequest.ExtensionData!.TryGetValue("artifactPath", out var artifactPathElement));
        Assert.Equal(JsonValueKind.String, artifactPathElement.ValueKind);
        Assert.Contains("1.2.4", artifactPathElement.GetString(), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("portal-cod4x-plugin", artifactPathElement.GetString(), StringComparison.OrdinalIgnoreCase);
        var artifactPath = artifactPathElement.GetString()!;
        Assert.DoesNotContain('\\', artifactPath);
        Assert.Contains("/releases/1.2.4/", artifactPath, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("/windows/", artifactPath, StringComparison.OrdinalIgnoreCase);
        Assert.EndsWith(".dll", artifactPath, StringComparison.OrdinalIgnoreCase);
        Assert.False(serializedDocument.OperationRequest.ExtensionData.ContainsKey("artifactPathFallback"));
        Assert.True(serializedDocument.OperationRequest.ExtensionData.TryGetValue("artifactBlobPath", out var artifactBlobPathElement));
        Assert.Equal(JsonValueKind.String, artifactBlobPathElement.ValueKind);
        var artifactBlobPath = artifactBlobPathElement.GetString()!;
        Assert.Contains("/releases/1.2.4/", $"/{artifactBlobPath}", StringComparison.OrdinalIgnoreCase);
        Assert.Contains("/windows/", $"/{artifactBlobPath}", StringComparison.OrdinalIgnoreCase);
        Assert.EndsWith(".dll", artifactBlobPath, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("testartifacts", serializedDocument.OperationRequest.ExtensionData["artifactStorageAccountName"].GetString());
        Assert.Equal("plugins", serializedDocument.OperationRequest.ExtensionData["artifactContainerName"].GetString());

        Assert.NotNull(serializedDocument.RuntimeState);
        Assert.Equal("1.2.3", serializedDocument.RuntimeState!.CurrentVersion);
        Assert.Equal("1.2.2", serializedDocument.RuntimeState.PreviousKnownGoodVersion);
    }

    [Theory]
    [InlineData(GameServerPlatform.Linux, "linux", ".so", "/agent/artifacts")]
    [InlineData(GameServerPlatform.Windows, "windows", ".dll", "/agent/artifacts")]
    [InlineData(GameServerPlatform.Linux, "linux", ".so", "/")]
    public async Task RequestCod4xPluginOperation_Rollback_QueuesPreviousVersionBlobMetadata(
        GameServerPlatform platform, string folder, string extension, string root)
    {
        var serverId = Guid.NewGuid();
        ConfigureRollback(serverId, platform, "1.2.2");
        mockConfiguration.Setup(x => x["CoD4xPluginLifecycle:ArtifactRootPath"]).Returns(root);
        UpsertConfigurationDto? captured = null;
        mockRepositoryApiClient.Setup(x => x.GameServerConfigurations.V1.UpsertConfiguration(
                serverId, Cod4xPluginSettingsConstants.Namespace, It.IsAny<UpsertConfigurationDto>(), It.IsAny<CancellationToken>()))
            .Callback<Guid, string, UpsertConfigurationDto, CancellationToken>((_, _, dto, _) => captured = dto)
            .ReturnsAsync(new ApiResult(HttpStatusCode.OK, new ApiResponse()));

        var result = await CreateSut().RequestCod4xPluginOperation(serverId, Cod4xPluginOperationAction.Rollback, null);

        var payload = JObject.FromObject(Assert.IsType<JsonResult>(result).Value!);
        Assert.True(payload.Value<bool>("success"));
        var document = SystemTextJsonSerializer.Deserialize<Cod4xPluginSettingsDocument>(captured!.Configuration, cod4xPluginJsonOptions)!;
        var request = Assert.IsType<Cod4xPluginOperationRequest>(document.OperationRequest);
        Assert.Null(request.TargetVersion);
        var data = Assert.IsAssignableFrom<IDictionary<string, JsonElement>>(request.ExtensionData);
        var blobPath = $"releases/1.2.2/{folder}/x86/portal-cod4x-plugin{extension}";
        Assert.Equal(blobPath, data["artifactBlobPath"].GetString());
        Assert.Equal($"{root.TrimEnd('/')}/{blobPath}", data["artifactPath"].GetString());
        Assert.Equal("testartifacts", data["artifactStorageAccountName"].GetString());
        Assert.Equal("plugins", data["artifactContainerName"].GetString());
        Assert.Equal("1.2.2", document.RuntimeState!.PreviousKnownGoodVersion);
        mockArtifactContainer.Verify(x => x.GetBlobClient(blobPath), Times.Once);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("../bad")]
    public async Task RequestCod4xPluginOperation_Rollback_RejectsMissingOrInvalidPreviousVersion(string? version)
    {
        var serverId = Guid.NewGuid();
        ConfigureRollback(serverId, GameServerPlatform.Linux, version);

        var result = await CreateSut().RequestCod4xPluginOperation(serverId, Cod4xPluginOperationAction.Rollback, null);

        Assert.False(JObject.FromObject(Assert.IsType<JsonResult>(result).Value!).Value<bool>("success"));
        mockRepositoryApiClient.Verify(x => x.GameServerConfigurations.V1.UpsertConfiguration(
            It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<UpsertConfigurationDto>(), It.IsAny<CancellationToken>()), Times.Never);
        mockArtifactContainer.Verify(x => x.GetBlobClient(It.IsAny<string>()), Times.Never);
    }

    [Fact]
    public async Task RequestCod4xPluginOperation_Rollback_RejectsMissingBlob()
    {
        var serverId = Guid.NewGuid();
        ConfigureRollback(serverId, GameServerPlatform.Linux, "1.2.2");
        mockArtifactBlob.Setup(x => x.ExistsAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(Response.FromValue(false, Mock.Of<Response>()));

        var result = await CreateSut().RequestCod4xPluginOperation(serverId, Cod4xPluginOperationAction.Rollback, null);

        Assert.False(JObject.FromObject(Assert.IsType<JsonResult>(result).Value!).Value<bool>("success"));
        mockRepositoryApiClient.Verify(x => x.GameServerConfigurations.V1.UpsertConfiguration(
            It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<UpsertConfigurationDto>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Theory]
    [InlineData(Cod4xPluginOperationAction.Install)]
    [InlineData(Cod4xPluginOperationAction.Rollback)]
    public async Task RequestCod4xPluginOperation_RejectsMissingArtifactStorage(Cod4xPluginOperationAction action)
    {
        var serverId = Guid.NewGuid();
        ConfigureRollback(serverId, GameServerPlatform.Linux, "1.2.2");
        mockConfiguration.Setup(x => x["CoD4xPluginLifecycle:ArtifactsStorageAccountName"]).Returns((string?)null);
        mockConfiguration.Setup(x => x["CoD4xPluginLifecycle:ArtifactsContainerName"]).Returns((string?)null);

        var result = await CreateSut().RequestCod4xPluginOperation(serverId, action, "1.2.4");

        var payload = JObject.FromObject(Assert.IsType<JsonResult>(result).Value!);
        Assert.False(payload.Value<bool>("success"));
        Assert.Equal("Artifacts storage account or container name is not configured.", payload.Value<string>("message"));
        mockRepositoryApiClient.Verify(x => x.GameServerConfigurations.V1.UpsertConfiguration(
            It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<UpsertConfigurationDto>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Theory]
    [InlineData("relative/path")]
    [InlineData("/tmp/../other")]
    public async Task RequestCod4xPluginOperation_Rollback_RejectsInvalidArtifactRoot(string root)
    {
        var serverId = Guid.NewGuid();
        ConfigureRollback(serverId, GameServerPlatform.Linux, "1.2.2");
        mockConfiguration.Setup(x => x["CoD4xPluginLifecycle:ArtifactRootPath"]).Returns(root);

        var result = await CreateSut().RequestCod4xPluginOperation(serverId, Cod4xPluginOperationAction.Rollback, null);

        var payload = JObject.FromObject(Assert.IsType<JsonResult>(result).Value!);
        Assert.False(payload.Value<bool>("success"));
        Assert.Contains("absolute Linux path", payload.Value<string>("message"));
        mockRepositoryApiClient.Verify(x => x.GameServerConfigurations.V1.UpsertConfiguration(
            It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<UpsertConfigurationDto>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    private void ConfigureRollback(Guid serverId, GameServerPlatform platform, string? previousVersion)
    {
        var document = new Cod4xPluginSettingsDocument
        {
            RuntimeState = new Cod4xPluginRuntimeState { PreviousKnownGoodVersion = previousVersion }
        };
        var configuration = JsonConvert.DeserializeObject<ConfigurationDto>(JsonConvert.SerializeObject(new
        {
            Namespace = Cod4xPluginSettingsConstants.Namespace,
            Configuration = SystemTextJsonSerializer.Serialize(document, cod4xPluginJsonOptions)
        }))!;
        mockRepositoryApiClient.Setup(x => x.GameServers.V1.GetGameServer(serverId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<GameServerDto>(HttpStatusCode.OK,
                new ApiResponse<GameServerDto>(CreateGameServerDto(serverId, GameType.CallOfDuty4x, platform))));
        mockAuthorizationService.Setup(x => x.AuthorizeAsync(It.IsAny<ClaimsPrincipal>(), It.IsAny<object>(),
            AuthPolicies.GameServers_Admin_CoD4xPluginLifecycle)).ReturnsAsync(AuthorizationResult.Success());
        mockRepositoryApiClient.Setup(x => x.GameServerConfigurations.V1.GetConfigurations(serverId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<CollectionModel<ConfigurationDto>>(HttpStatusCode.OK,
                new ApiResponse<CollectionModel<ConfigurationDto>>(new CollectionModel<ConfigurationDto>([configuration]))));
    }

    [Fact]
    public async Task RequestCod4xPluginOperation_WhenExistingConfigContainsLegacyBooleanString_QueuesOperation()
    {
        var serverId = Guid.NewGuid();
        var existingCod4xConfigJson = /*lang=json,strict*/ """
            {
              "schemaVersion": 1,
              "enabled": "true",
              "pluginRootDirectory": "/plugins",
              "runtimeState": {
                "currentVersion": "1.2.3",
                "lastOperationId": "prev-op",
                "lastOperationStatus": "Succeeded"
              }
            }
            """;

        var existingCod4xConfiguration = JsonConvert.DeserializeObject<ConfigurationDto>(JsonConvert.SerializeObject(new
        {
            Namespace = Cod4xPluginSettingsConstants.Namespace,
            Configuration = existingCod4xConfigJson,
            LastModifiedUtc = DateTime.UtcNow
        }))!;

        mockRepositoryApiClient
            .Setup(x => x.GameServers.V1.GetGameServer(serverId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<GameServerDto>(HttpStatusCode.OK, new ApiResponse<GameServerDto>(CreateGameServerDto(serverId, GameType.CallOfDuty4x, GameServerPlatform.Windows))));

        mockAuthorizationService
            .Setup(x => x.AuthorizeAsync(It.IsAny<ClaimsPrincipal>(), It.IsAny<object>(), AuthPolicies.GameServers_Admin_CoD4xPluginLifecycle))
            .ReturnsAsync(AuthorizationResult.Success());

        mockRepositoryApiClient
            .Setup(x => x.GameServerConfigurations.V1.GetConfigurations(serverId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<CollectionModel<ConfigurationDto>>(
                HttpStatusCode.OK,
                new ApiResponse<CollectionModel<ConfigurationDto>>(new CollectionModel<ConfigurationDto>([existingCod4xConfiguration]))));

        mockRepositoryApiClient
            .Setup(x => x.GameServerConfigurations.V1.UpsertConfiguration(
                serverId,
                Cod4xPluginSettingsConstants.Namespace,
                It.IsAny<UpsertConfigurationDto>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult(HttpStatusCode.OK, new ApiResponse()));

        var sut = CreateSut();

        var result = await sut.RequestCod4xPluginOperation(
            serverId,
            Cod4xPluginOperationAction.Install,
            "1.2.4",
            CancellationToken.None);

        var jsonResult = Assert.IsType<JsonResult>(result);
        var payload = JObject.Parse(JsonConvert.SerializeObject(jsonResult.Value));
        Assert.True(payload.Value<bool>("success"));
    }

    [Fact]
    public async Task RequestCod4xPluginOperation_Install_WithUnsupportedPlatform_ReturnsFailure()
    {
        var serverId = Guid.NewGuid();

        mockRepositoryApiClient
            .Setup(x => x.GameServers.V1.GetGameServer(serverId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<GameServerDto>(HttpStatusCode.OK, new ApiResponse<GameServerDto>(
                CreateGameServerDto(serverId, GameType.CallOfDuty4x, GameServerPlatform.Unknown))));

        mockAuthorizationService
            .Setup(x => x.AuthorizeAsync(It.IsAny<ClaimsPrincipal>(), It.IsAny<object>(), AuthPolicies.GameServers_Admin_CoD4xPluginLifecycle))
            .ReturnsAsync(AuthorizationResult.Success());

        var sut = CreateSut();

        var result = await sut.RequestCod4xPluginOperation(
            serverId,
            Cod4xPluginOperationAction.Install,
            "1.2.4",
            CancellationToken.None);

        var jsonResult = Assert.IsType<JsonResult>(result);
        var payload = JObject.Parse(JsonConvert.SerializeObject(jsonResult.Value));

        Assert.False(payload.Value<bool>("success"));
        Assert.Contains("not supported", payload.Value<string>("message"), StringComparison.OrdinalIgnoreCase);

        mockRepositoryApiClient.Verify(x => x.GameServerConfigurations.V1.UpsertConfiguration(
            It.IsAny<Guid>(),
            It.IsAny<string>(),
            It.IsAny<UpsertConfigurationDto>(),
            It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task RequestCod4xPluginOperation_Install_WithInvalidArtifactStorageConfiguration_ReturnsFailure()
    {
        var serverId = Guid.NewGuid();

        mockRepositoryApiClient
            .Setup(x => x.GameServers.V1.GetGameServer(serverId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<GameServerDto>(HttpStatusCode.OK, new ApiResponse<GameServerDto>(
                CreateGameServerDto(serverId, GameType.CallOfDuty4x, GameServerPlatform.Linux))));
        mockAuthorizationService
            .Setup(x => x.AuthorizeAsync(It.IsAny<ClaimsPrincipal>(), It.IsAny<object>(), AuthPolicies.GameServers_Admin_CoD4xPluginLifecycle))
            .ReturnsAsync(AuthorizationResult.Success());
        mockConfiguration
            .Setup(x => x["CoD4xPluginLifecycle:ArtifactsStorageAccountName"])
            .Returns("INVALID ACCOUNT");
        mockConfiguration
            .Setup(x => x["CoD4xPluginLifecycle:ArtifactsContainerName"])
            .Returns("valid-container");

        var sut = CreateSut();
        var result = await sut.RequestCod4xPluginOperation(
            serverId,
            Cod4xPluginOperationAction.Install,
            "1.2.4",
            CancellationToken.None);

        var payload = JObject.Parse(JsonConvert.SerializeObject(Assert.IsType<JsonResult>(result).Value));
        Assert.False(payload.Value<bool>("success"));
        Assert.Equal("Artifacts storage account name is invalid.", payload.Value<string>("message"));
        mockRepositoryApiClient.Verify(x => x.GameServerConfigurations.V1.UpsertConfiguration(
            It.IsAny<Guid>(),
            It.IsAny<string>(),
            It.IsAny<UpsertConfigurationDto>(),
            It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public void TryResolveCod4xArtifactPlatform_WhenRequestedPlatformMissing_ReturnsFalse()
    {
        var resolved = ServerAdminController.TryResolveCod4xArtifactPlatform(
            GameServerPlatform.Windows,
            hasWindowsArtifacts: false,
            hasLinuxArtifacts: true,
            out var resolvedPlatform);

        Assert.False(resolved);
        Assert.Equal(GameServerPlatform.Unknown, resolvedPlatform);
    }

    [Fact]
    public void TryResolveCod4xArtifactPlatform_WhenRequestedPlatformPresent_ReturnsRequestedPlatform()
    {
        var resolved = ServerAdminController.TryResolveCod4xArtifactPlatform(
            GameServerPlatform.Linux,
            hasWindowsArtifacts: true,
            hasLinuxArtifacts: true,
            out var resolvedPlatform);

        Assert.True(resolved);
        Assert.Equal(GameServerPlatform.Linux, resolvedPlatform);
    }

    [Fact]
    public async Task RequestCod4xPluginOperation_Install_WithInvalidVersion_ReturnsValidationFailure()
    {
        var serverId = Guid.NewGuid();

        mockRepositoryApiClient
            .Setup(x => x.GameServers.V1.GetGameServer(serverId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<GameServerDto>(HttpStatusCode.OK, new ApiResponse<GameServerDto>(CreateGameServerDto(serverId, GameType.CallOfDuty4x))));

        mockAuthorizationService
            .Setup(x => x.AuthorizeAsync(It.IsAny<ClaimsPrincipal>(), It.IsAny<object>(), AuthPolicies.GameServers_Admin_CoD4xPluginLifecycle))
            .ReturnsAsync(AuthorizationResult.Success());

        var sut = CreateSut();

        var result = await sut.RequestCod4xPluginOperation(
            serverId,
            Cod4xPluginOperationAction.Install,
            "1.2.4 bad",
            CancellationToken.None);

        var jsonResult = Assert.IsType<JsonResult>(result);
        var payload = JObject.Parse(JsonConvert.SerializeObject(jsonResult.Value));

        Assert.False(payload.Value<bool>("success"));
        Assert.Equal("Target version contains invalid characters.", payload.Value<string>("message"));

        mockRepositoryApiClient.Verify(x => x.GameServerConfigurations.V1.UpsertConfiguration(
            It.IsAny<Guid>(),
            It.IsAny<string>(),
            It.IsAny<UpsertConfigurationDto>(),
            It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task RequestCod4xPluginOperation_WithInvalidActionEnum_ReturnsValidationFailure()
    {
        var serverId = Guid.NewGuid();

        mockRepositoryApiClient
            .Setup(x => x.GameServers.V1.GetGameServer(serverId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<GameServerDto>(HttpStatusCode.OK, new ApiResponse<GameServerDto>(CreateGameServerDto(serverId, GameType.CallOfDuty4x))));

        mockAuthorizationService
            .Setup(x => x.AuthorizeAsync(It.IsAny<ClaimsPrincipal>(), It.IsAny<object>(), AuthPolicies.GameServers_Admin_CoD4xPluginLifecycle))
            .ReturnsAsync(AuthorizationResult.Success());

        var sut = CreateSut();

        var result = await sut.RequestCod4xPluginOperation(
            serverId,
            (Cod4xPluginOperationAction)999,
            null,
            CancellationToken.None);

        var jsonResult = Assert.IsType<JsonResult>(result);
        var payload = JObject.Parse(JsonConvert.SerializeObject(jsonResult.Value));

        Assert.False(payload.Value<bool>("success"));
        Assert.Equal("A valid CoD4x plugin operation is required.", payload.Value<string>("message"));

        mockRepositoryApiClient.Verify(x => x.GameServerConfigurations.V1.UpsertConfiguration(
            It.IsAny<Guid>(),
            It.IsAny<string>(),
            It.IsAny<UpsertConfigurationDto>(),
            It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task RequestCod4xPluginOperation_ForNonCod4xServer_ReturnsFailure()
    {
        var serverId = Guid.NewGuid();

        mockRepositoryApiClient
            .Setup(x => x.GameServers.V1.GetGameServer(serverId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<GameServerDto>(HttpStatusCode.OK, new ApiResponse<GameServerDto>(CreateGameServerDto(serverId, GameType.CallOfDuty4))));

        var sut = CreateSut();

        var result = await sut.RequestCod4xPluginOperation(
            serverId,
            Cod4xPluginOperationAction.Rollback,
            null,
            CancellationToken.None);

        var jsonResult = Assert.IsType<JsonResult>(result);
        var payload = JObject.Parse(JsonConvert.SerializeObject(jsonResult.Value));

        Assert.False(payload.Value<bool>("success"));
        Assert.Equal("CoD4x plugin lifecycle operations are only supported for CoD4x servers.", payload.Value<string>("message"));
    }

    [Fact]
    public async Task GetServerFeed_WhenServerDoesNotExist_ReturnsNotFound()
    {
        var serverId = Guid.NewGuid();

        mockRepositoryApiClient
            .Setup(x => x.GameServers.V1.GetGameServer(serverId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<GameServerDto>(HttpStatusCode.NotFound));

        var sut = CreateSut();

        var result = await sut.GetServerFeed(serverId, cancellationToken: CancellationToken.None);

        Assert.IsType<NotFoundResult>(result);
    }

    [Fact]
    public async Task GetServerFeed_WhenChatAuthorizationFails_ReturnsUnauthorized()
    {
        var serverId = Guid.NewGuid();

        mockRepositoryApiClient
            .Setup(x => x.GameServers.V1.GetGameServer(serverId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<GameServerDto>(HttpStatusCode.OK, new ApiResponse<GameServerDto>(CreateGameServerDto(serverId, GameType.CallOfDuty4x))));

        mockAuthorizationService
            .Setup(x => x.AuthorizeAsync(It.IsAny<ClaimsPrincipal>(), It.IsAny<object>(), AuthPolicies.ChatLog_ReadServer))
            .ReturnsAsync(AuthorizationResult.Failed());

        var sut = CreateSut();

        var result = await sut.GetServerFeed(serverId, cancellationToken: CancellationToken.None);

        Assert.IsType<UnauthorizedResult>(result);
    }

    [Fact]
    public async Task GetServerFeed_WhenEventsAuthorizationFails_ReturnsChatOnlyAndEventsDenied()
    {
        var serverId = Guid.NewGuid();
        var timestamp = DateTime.UtcNow;

        mockRepositoryApiClient
            .Setup(x => x.GameServers.V1.GetGameServer(serverId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<GameServerDto>(HttpStatusCode.OK, new ApiResponse<GameServerDto>(CreateGameServerDto(serverId, GameType.CallOfDuty4x))));

        mockAuthorizationService
            .Setup(x => x.AuthorizeAsync(It.IsAny<ClaimsPrincipal>(), It.IsAny<object>(), AuthPolicies.ChatLog_ReadServer))
            .ReturnsAsync(AuthorizationResult.Success());

        mockAuthorizationService
            .Setup(x => x.AuthorizeAsync(It.IsAny<ClaimsPrincipal>(), It.IsAny<object>(), AuthPolicies.GameServers_Admin_Read))
            .ReturnsAsync(AuthorizationResult.Failed());

        mockRepositoryApiClient
            .Setup(x => x.ChatMessages.V1.GetChatMessagesPage(
                null,
                serverId,
                null,
                null,
                0,
                200,
                ChatMessageOrder.TimestampDesc,
                null,
                It.IsAny<DateTime?>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<HistoryPageDto<ChatMessageDto>>(
                HttpStatusCode.OK,
                new ApiResponse<HistoryPageDto<ChatMessageDto>>(new HistoryPageDto<ChatMessageDto>(
                [
                    CreateChatMessageDto(Guid.NewGuid(), serverId, timestamp)
                ], false))));

        var sut = CreateSut();

        var result = await sut.GetServerFeed(serverId, cancellationToken: CancellationToken.None);

        var jsonResult = Assert.IsType<JsonResult>(result);
        var payload = JObject.Parse(JsonConvert.SerializeObject(jsonResult.Value));

        Assert.False(payload["SourceAuthorization"]?["EventsAllowed"]?.Value<bool>());

        var items = payload["Items"] as JArray;
        Assert.NotNull(items);
        Assert.Single(items);
        Assert.Equal("chat", items[0]?["SourceType"]?.Value<string>());

        mockRepositoryApiClient.Verify(
            x => x.GameServersEvents.V1.GetGameServerEventsPage(
                It.IsAny<GameType?>(),
                It.IsAny<Guid?>(),
                It.IsAny<string?>(),
                It.IsAny<int>(),
                It.IsAny<int>(),
                It.IsAny<GameServerEventOrder?>(),
                It.IsAny<DateTime?>(),
                It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task GetServerFeed_WhenCursorIsProvided_ReturnsOnlyNewerItems()
    {
        var serverId = Guid.NewGuid();
        var olderTimestamp = DateTime.UtcNow.AddMinutes(-2);
        var newerTimestamp = DateTime.UtcNow.AddMinutes(-1);
        var olderId = Guid.NewGuid();
        var newerId = Guid.NewGuid();

        mockRepositoryApiClient
            .Setup(x => x.GameServers.V1.GetGameServer(serverId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<GameServerDto>(HttpStatusCode.OK, new ApiResponse<GameServerDto>(CreateGameServerDto(serverId, GameType.CallOfDuty4x))));

        mockAuthorizationService
            .Setup(x => x.AuthorizeAsync(It.IsAny<ClaimsPrincipal>(), It.IsAny<object>(), AuthPolicies.ChatLog_ReadServer))
            .ReturnsAsync(AuthorizationResult.Success());

        mockAuthorizationService
            .Setup(x => x.AuthorizeAsync(It.IsAny<ClaimsPrincipal>(), It.IsAny<object>(), AuthPolicies.GameServers_Admin_Read))
            .ReturnsAsync(AuthorizationResult.Success());

        mockRepositoryApiClient
            .Setup(x => x.ChatMessages.V1.GetChatMessagesPage(
                null,
                serverId,
                null,
                null,
                0,
                200,
                ChatMessageOrder.TimestampDesc,
                null,
                It.Is<DateTime?>(from => from.HasValue && from.Value <= olderTimestamp),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<HistoryPageDto<ChatMessageDto>>(
                HttpStatusCode.OK,
                new ApiResponse<HistoryPageDto<ChatMessageDto>>(new HistoryPageDto<ChatMessageDto>(
                [
                    CreateChatMessageDto(newerId, serverId, newerTimestamp),
                    CreateChatMessageDto(olderId, serverId, olderTimestamp)
                ], false))));

        var sut = CreateSut();

        var result = await sut.GetServerFeed(
            serverId,
            lastSeenTimestampUtc: olderTimestamp,
            lastSeenSourceType: "chat",
            lastSeenItemId: BuildFeedItemId("chat", olderId),
            includeEvents: false,
            cancellationToken: CancellationToken.None);

        var jsonResult = Assert.IsType<JsonResult>(result);
        var payload = JObject.Parse(JsonConvert.SerializeObject(jsonResult.Value));
        var items = payload["Items"] as JArray;

        Assert.NotNull(items);
        Assert.Single(items);
        Assert.Equal(BuildFeedItemId("chat", newerId), items[0]?["ItemId"]?.Value<string>());
    }

    [Fact]
    public async Task GetServerFeed_WhenEventPayloadIsPlainText_RedactsSensitiveFields()
    {
        var serverId = Guid.NewGuid();
        var eventId = Guid.NewGuid();
        var timestamp = DateTime.UtcNow;

        mockRepositoryApiClient
            .Setup(x => x.GameServers.V1.GetGameServer(serverId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<GameServerDto>(HttpStatusCode.OK, new ApiResponse<GameServerDto>(CreateGameServerDto(serverId, GameType.CallOfDuty4x))));

        mockAuthorizationService
            .Setup(x => x.AuthorizeAsync(It.IsAny<ClaimsPrincipal>(), It.IsAny<object>(), AuthPolicies.ChatLog_ReadServer))
            .ReturnsAsync(AuthorizationResult.Success());

        mockAuthorizationService
            .Setup(x => x.AuthorizeAsync(It.IsAny<ClaimsPrincipal>(), It.IsAny<object>(), AuthPolicies.GameServers_Admin_Read))
            .ReturnsAsync(AuthorizationResult.Success());

        mockRepositoryApiClient
            .Setup(x => x.GameServersEvents.V1.GetGameServerEventsPage(
                null,
                serverId,
                null,
                0,
                200,
                GameServerEventOrder.TimestampDesc,
                It.IsAny<DateTime?>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<HistoryPageDto<GameServerEventDto>>(
                HttpStatusCode.OK,
                new ApiResponse<HistoryPageDto<GameServerEventDto>>(new HistoryPageDto<GameServerEventDto>(
                [
                    CreateGameServerEventDto(eventId, serverId, timestamp, "token=abc123; message=ok")
                ], false))));

        var sut = CreateSut();

        var result = await sut.GetServerFeed(serverId, includeChat: false, includeEvents: true, cancellationToken: CancellationToken.None);

        var jsonResult = Assert.IsType<JsonResult>(result);
        var payload = JObject.Parse(JsonConvert.SerializeObject(jsonResult.Value));
        var rawEventData = payload["Items"]?[0]?["RawEventData"]?.Value<string>();

        Assert.NotNull(rawEventData);
        Assert.DoesNotContain("abc123", rawEventData, StringComparison.Ordinal);
        Assert.Contains("token=***", rawEventData, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("1", 1440)]
    [InlineData("30", 43200)]
    public async Task TempBanRconPlayer_CoD4xWithGuid_UsesCoD4xIdentifierEndpoint(string configuredDuration, int expectedMinutes)
    {
        var serverId = Guid.NewGuid();
        mockConfiguration.Setup(c => c["XtremeIdiots:Forums:DefaultTempBanDays"]).Returns(configuredDuration);

        mockRepositoryApiClient
            .Setup(x => x.GameServers.V1.GetGameServer(serverId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<GameServerDto>(HttpStatusCode.OK, new ApiResponse<GameServerDto>(CreateGameServerDto(serverId, GameType.CallOfDuty4x))));

        mockAuthorizationService
            .Setup(x => x.AuthorizeAsync(It.IsAny<ClaimsPrincipal>(), It.IsAny<object>(), It.IsAny<string>()))
            .ReturnsAsync(AuthorizationResult.Success());

        ConfigureModerationTarget(serverId, GameType.CallOfDuty4x, 4, "guid-abc", "PlayerOne");

        mockServersApiClient
            .Setup(x => x.CoD4xRcon.V1.TempBanPlayerByPlayerIdentifier(
                serverId,
                It.IsAny<CoD4xTempBanRequestDto>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<CoD4xBanCommandResponseDto>(
                HttpStatusCode.OK,
                new ApiResponse<CoD4xBanCommandResponseDto>(new CoD4xBanCommandResponseDto { IsSuccess = true })));

        var sut = CreateSut();

        var result = await sut.TempBanRconPlayer(serverId, 4, "guid-abc", "PlayerOne", CancellationToken.None);

        var jsonResult = Assert.IsType<JsonResult>(result);
        var payload = JObject.Parse(JsonConvert.SerializeObject(jsonResult.Value));
        Assert.True(payload.Value<bool>("success"));

        mockServersApiClient.Verify(x => x.CoD4xRcon.V1.TempBanPlayerByPlayerIdentifier(
            serverId,
            It.Is<CoD4xTempBanRequestDto>(r =>
                r.PlayerIdentifier == "guid-abc" &&
                r.DurationMinutes == expectedMinutes),
            It.IsAny<CancellationToken>()), Times.Once);

        mockServersApiClient.Verify(x => x.CoD4xRcon.V1.BanClient(
            It.IsAny<Guid>(),
            It.IsAny<CoD4xClientReasonRequestDto>(),
            It.IsAny<CancellationToken>()), Times.Never);
        mockServersApiClient.Verify(x => x.CoD4xRcon.V1.BanPlayerByPlayerIdentifier(
            It.IsAny<Guid>(),
            It.IsAny<CoD4xPermBanRequestDto>(),
            It.IsAny<CancellationToken>()), Times.Never);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("31")]
    [InlineData("invalid")]
    public async Task TempBanRconPlayer_CoD4x_InvalidConfiguredDurationDoesNotSendBan(string configuredDuration)
    {
        var serverId = Guid.NewGuid();
        mockConfiguration.Setup(c => c["XtremeIdiots:Forums:DefaultTempBanDays"]).Returns(configuredDuration);
        mockRepositoryApiClient.Setup(x => x.GameServers.V1.GetGameServer(serverId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<GameServerDto>(HttpStatusCode.OK, new ApiResponse<GameServerDto>(CreateGameServerDto(serverId, GameType.CallOfDuty4x))));
        mockAuthorizationService.Setup(x => x.AuthorizeAsync(It.IsAny<ClaimsPrincipal>(), It.IsAny<object>(), It.IsAny<string>()))
            .ReturnsAsync(AuthorizationResult.Success());
        ConfigureModerationTarget(serverId, GameType.CallOfDuty4x, 4, "guid", "Player");

        var result = Assert.IsType<JsonResult>(await CreateSut().TempBanRconPlayer(serverId, 4, "guid", "Player", CancellationToken.None));
        var payload = JObject.Parse(JsonConvert.SerializeObject(result.Value));
        Assert.False(payload.Value<bool>("success"));
        Assert.Equal("InvalidDuration", payload.Value<string>("error"));
        mockServersApiClient.Verify(x => x.CoD4xRcon.V1.TempBanPlayerByPlayerIdentifier(It.IsAny<Guid>(),
            It.IsAny<CoD4xTempBanRequestDto>(), It.IsAny<CancellationToken>()), Times.Never);
        mockRepositoryApiClient.Verify(x => x.AdminActions.V1.CreateAdminAction(It.IsAny<CreateAdminActionDto>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task BanRconPlayer_CoD4xWithGuid_UsesCoD4xIdentifierEndpoint()
    {
        var serverId = Guid.NewGuid();

        mockRepositoryApiClient
            .Setup(x => x.GameServers.V1.GetGameServer(serverId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<GameServerDto>(HttpStatusCode.OK, new ApiResponse<GameServerDto>(CreateGameServerDto(serverId, GameType.CallOfDuty4x))));

        mockAuthorizationService
            .Setup(x => x.AuthorizeAsync(It.IsAny<ClaimsPrincipal>(), It.IsAny<object>(), It.IsAny<string>()))
            .ReturnsAsync(AuthorizationResult.Success());

        ConfigureModerationTarget(serverId, GameType.CallOfDuty4x, 9, "guid-def", "PlayerTwo");

        mockServersApiClient
            .Setup(x => x.CoD4xRcon.V1.BanPlayerByPlayerIdentifier(
                serverId,
                It.IsAny<CoD4xPermBanRequestDto>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<CoD4xBanCommandResponseDto>(
                HttpStatusCode.OK,
                new ApiResponse<CoD4xBanCommandResponseDto>(new CoD4xBanCommandResponseDto { IsSuccess = true })));

        var sut = CreateSut();

        var result = await sut.BanRconPlayer(serverId, 9, "guid-def", "PlayerTwo", CancellationToken.None);

        var jsonResult = Assert.IsType<JsonResult>(result);
        var payload = JObject.Parse(JsonConvert.SerializeObject(jsonResult.Value));
        Assert.True(payload.Value<bool>("success"));

        mockServersApiClient.Verify(x => x.CoD4xRcon.V1.BanPlayerByPlayerIdentifier(
            serverId,
            It.Is<CoD4xPermBanRequestDto>(r => r.PlayerIdentifier == "guid-def"),
            It.IsAny<CancellationToken>()), Times.Once);

        mockServersApiClient.Verify(x => x.CoD4xRcon.V1.BanClient(
            It.IsAny<Guid>(),
            It.IsAny<CoD4xClientReasonRequestDto>(),
            It.IsAny<CancellationToken>()), Times.Never);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CoD4xBan_InvalidIdentifierReportsIntegrationRejection(bool temporary)
    {
        var serverId = Guid.NewGuid();
        const string identifier = "123456";
        mockRepositoryApiClient.Setup(x => x.GameServers.V1.GetGameServer(serverId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<GameServerDto>(HttpStatusCode.OK, new ApiResponse<GameServerDto>(CreateGameServerDto(serverId, GameType.CallOfDuty4x))));
        mockAuthorizationService.Setup(x => x.AuthorizeAsync(It.IsAny<ClaimsPrincipal>(), It.IsAny<object>(), It.IsAny<string>()))
            .ReturnsAsync(AuthorizationResult.Success());
        ConfigureModerationTarget(serverId, GameType.CallOfDuty4x, 4, identifier, "Player");
        var failure = new ApiResult<CoD4xBanCommandResponseDto>(HttpStatusCode.BadRequest,
            new ApiResponse<CoD4xBanCommandResponseDto>(new ApiError("INVALID_PLAYER_IDENTIFIER", "invalid identifier")));
        mockServersApiClient.Setup(x => x.CoD4xRcon.V1.TempBanPlayerByPlayerIdentifier(serverId,
            It.Is<CoD4xTempBanRequestDto>(r => r.PlayerIdentifier == identifier), It.IsAny<CancellationToken>())).ReturnsAsync(failure);
        mockServersApiClient.Setup(x => x.CoD4xRcon.V1.BanPlayerByPlayerIdentifier(serverId,
            It.Is<CoD4xPermBanRequestDto>(r => r.PlayerIdentifier == identifier), It.IsAny<CancellationToken>())).ReturnsAsync(failure);

        var controller = CreateSut();
        var result = temporary
            ? await controller.TempBanRconPlayer(serverId, 4, identifier, "Player", CancellationToken.None)
            : await controller.BanRconPlayer(serverId, 4, identifier, "Player", CancellationToken.None);
        var payload = JObject.Parse(JsonConvert.SerializeObject(Assert.IsType<JsonResult>(result).Value));
        Assert.False(payload.Value<bool>("success"));
        Assert.Equal("RconFailed", payload.Value<string>("error"));
        Assert.Contains("rejected this player's identifier", payload.Value<string>("message"));
        mockRepositoryApiClient.Verify(x => x.AdminActions.V1.CreateAdminAction(It.IsAny<CreateAdminActionDto>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task KickRconPlayer_CoD4x_IgnoresCachedOccupantAndUsesFreshStatus()
    {
        var serverId = Guid.NewGuid();
        const int playerSlot = 9;
        const string freshGuid = "fresh-guid";
        const string freshName = "Fresh Player";

        mockRepositoryApiClient
            .Setup(x => x.GameServers.V1.GetGameServer(serverId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<GameServerDto>(HttpStatusCode.OK, new ApiResponse<GameServerDto>(CreateGameServerDto(serverId, GameType.CallOfDuty4x))));
        mockAuthorizationService
            .Setup(x => x.AuthorizeAsync(It.IsAny<ClaimsPrincipal>(), It.IsAny<object>(), It.IsAny<string>()))
            .ReturnsAsync(AuthorizationResult.Success());
        ConfigureModerationTarget(serverId, GameType.CallOfDuty4x, playerSlot, freshGuid, freshName);

        var staleStatus = JsonConvert.DeserializeObject<CoD4xStatusResponseDto>(JsonConvert.SerializeObject(new
        {
            Players = new[]
            {
                new { Num = playerSlot, PlayerIdentifier = "stale-guid", Name = "Stale Player", IpAddress = string.Empty, Rate = 25000, Ping = 42 },
            },
        }));
        memoryCache.Set(
            $"rcon-cod4x-raw:{serverId}",
            new ApiResult<CoD4xStatusResponseDto>(HttpStatusCode.OK, new ApiResponse<CoD4xStatusResponseDto>(staleStatus)));

        mockServersApiClient
            .Setup(x => x.CoD4xRcon.V1.ClientKick(
                serverId,
                It.Is<CoD4xClientReasonRequestDto>(request => request.ClientId == playerSlot && !string.IsNullOrWhiteSpace(request.Reason)),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<string>(HttpStatusCode.OK, new ApiResponse<string>("ok")));

        var sut = CreateSut();
        var result = await sut.KickRconPlayer(serverId, playerSlot, "stale-guid", "Stale Player", CancellationToken.None);

        var jsonResult = Assert.IsType<JsonResult>(result);
        var payload = JObject.Parse(JsonConvert.SerializeObject(jsonResult.Value));
        Assert.True(payload.Value<bool>("success"));
        Assert.Contains(freshName, payload.Value<string>("message"), StringComparison.Ordinal);
        mockServersApiClient.Verify(x => x.CoD4xRcon.V1.Status(serverId, It.IsAny<CancellationToken>()), Times.Once);
        mockAdminActionTopics.Verify(x => x.CreateTopicForAdminAction(
            AdminActionType.Kick,
            GameType.CallOfDuty4x,
            It.IsAny<Guid>(),
            freshName,
            It.IsAny<DateTime>(),
            It.IsAny<string>(),
            It.IsAny<string?>(),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Theory]
    [InlineData(false, "RconFailed")]
    [InlineData(true, "RecordFailed")]
    public async Task KickRconPlayer_CoD4x_DistinguishesCommandAndAuditFailure(bool commandSucceeded, string expectedError)
    {
        var serverId = Guid.NewGuid();
        mockRepositoryApiClient.Setup(x => x.GameServers.V1.GetGameServer(serverId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<GameServerDto>(HttpStatusCode.OK, new ApiResponse<GameServerDto>(CreateGameServerDto(serverId, GameType.CallOfDuty4x))));
        mockAuthorizationService.Setup(x => x.AuthorizeAsync(It.IsAny<ClaimsPrincipal>(), It.IsAny<object>(), It.IsAny<string>()))
            .ReturnsAsync(AuthorizationResult.Success());
        ConfigureModerationTarget(serverId, GameType.CallOfDuty4x, 9, "guid", "Player");
        mockServersApiClient.Setup(x => x.CoD4xRcon.V1.ClientKick(serverId,
                It.Is<CoD4xClientReasonRequestDto>(r => r.ClientId == 9 && !string.IsNullOrWhiteSpace(r.Reason)), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<string>(commandSucceeded ? HttpStatusCode.OK : HttpStatusCode.BadRequest));
        mockRepositoryApiClient.Setup(x => x.AdminActions.V1.CreateAdminAction(It.IsAny<CreateAdminActionDto>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult(HttpStatusCode.ServiceUnavailable));

        var result = Assert.IsType<JsonResult>(await CreateSut().KickRconPlayer(serverId, 9, "guid", "Player", CancellationToken.None));
        var payload = JObject.Parse(JsonConvert.SerializeObject(result.Value));
        Assert.False(payload.Value<bool>("success"));
        Assert.Equal(expectedError, payload.Value<string>("error"));
        mockRepositoryApiClient.Verify(x => x.AdminActions.V1.CreateAdminAction(It.IsAny<CreateAdminActionDto>(),
            It.IsAny<CancellationToken>()), commandSucceeded ? Times.Once() : Times.Never());
    }

    [Fact]
    public async Task TempBanRconPlayer_CoD4xIdentifierFailure_ReturnsFailureWithoutGenericFallback()
    {
        var serverId = Guid.NewGuid();

        mockRepositoryApiClient
            .Setup(x => x.GameServers.V1.GetGameServer(serverId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<GameServerDto>(HttpStatusCode.OK, new ApiResponse<GameServerDto>(CreateGameServerDto(serverId, GameType.CallOfDuty4x))));

        mockAuthorizationService
            .Setup(x => x.AuthorizeAsync(It.IsAny<ClaimsPrincipal>(), It.IsAny<object>(), It.IsAny<string>()))
            .ReturnsAsync(AuthorizationResult.Success());

        ConfigureModerationTarget(serverId, GameType.CallOfDuty4x, 4, "guid-abc", "PlayerOne");

        mockServersApiClient
            .Setup(x => x.CoD4xRcon.V1.TempBanPlayerByPlayerIdentifier(
                serverId,
                It.IsAny<CoD4xTempBanRequestDto>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<CoD4xBanCommandResponseDto>(
                HttpStatusCode.OK,
                new ApiResponse<CoD4xBanCommandResponseDto>(new CoD4xBanCommandResponseDto { IsSuccess = false })));

        var sut = CreateSut();

        var result = await sut.TempBanRconPlayer(serverId, 4, "guid-abc", "PlayerOne", CancellationToken.None);

        var jsonResult = Assert.IsType<JsonResult>(result);
        var payload = JObject.Parse(JsonConvert.SerializeObject(jsonResult.Value));
        Assert.False(payload.Value<bool>("success"));
        Assert.Equal("RconFailed", payload.Value<string>("error"));
        mockRepositoryApiClient.Verify(x => x.AdminActions.V1.CreateAdminAction(
            It.IsAny<CreateAdminActionDto>(), It.IsAny<CancellationToken>()), Times.Never);

        mockServersApiClient.Verify(x => x.CoD4xRcon.V1.TempBanPlayerByPlayerIdentifier(
            serverId,
            It.IsAny<CoD4xTempBanRequestDto>(),
            It.IsAny<CancellationToken>()), Times.Once);

        mockServersApiClient.Verify(x => x.CoD4xRcon.V1.BanClient(
            It.IsAny<Guid>(),
            It.IsAny<CoD4xClientReasonRequestDto>(),
            It.IsAny<CancellationToken>()), Times.Never);
        mockServersApiClient.Verify(x => x.CoD4xRcon.V1.BanPlayerByPlayerIdentifier(
            It.IsAny<Guid>(),
            It.IsAny<CoD4xPermBanRequestDto>(),
            It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task BanRconPlayer_CoD4xIdentifierFailure_ReturnsFailureWithoutGenericFallback()
    {
        var serverId = Guid.NewGuid();

        mockRepositoryApiClient
            .Setup(x => x.GameServers.V1.GetGameServer(serverId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<GameServerDto>(HttpStatusCode.OK, new ApiResponse<GameServerDto>(CreateGameServerDto(serverId, GameType.CallOfDuty4x))));

        mockAuthorizationService
            .Setup(x => x.AuthorizeAsync(It.IsAny<ClaimsPrincipal>(), It.IsAny<object>(), It.IsAny<string>()))
            .ReturnsAsync(AuthorizationResult.Success());

        ConfigureModerationTarget(serverId, GameType.CallOfDuty4x, 9, "guid-def", "PlayerTwo");

        mockServersApiClient
            .Setup(x => x.CoD4xRcon.V1.BanPlayerByPlayerIdentifier(
                serverId,
                It.IsAny<CoD4xPermBanRequestDto>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<CoD4xBanCommandResponseDto>(
                HttpStatusCode.OK,
                new ApiResponse<CoD4xBanCommandResponseDto>(new CoD4xBanCommandResponseDto { IsSuccess = false })));

        var sut = CreateSut();

        var result = await sut.BanRconPlayer(serverId, 9, "guid-def", "PlayerTwo", CancellationToken.None);

        var jsonResult = Assert.IsType<JsonResult>(result);
        var payload = JObject.Parse(JsonConvert.SerializeObject(jsonResult.Value));
        Assert.False(payload.Value<bool>("success"));
        Assert.Equal("RconFailed", payload.Value<string>("error"));
        mockRepositoryApiClient.Verify(x => x.AdminActions.V1.CreateAdminAction(
            It.IsAny<CreateAdminActionDto>(), It.IsAny<CancellationToken>()), Times.Never);

        mockServersApiClient.Verify(x => x.CoD4xRcon.V1.BanPlayerByPlayerIdentifier(
            serverId,
            It.IsAny<CoD4xPermBanRequestDto>(),
            It.IsAny<CancellationToken>()), Times.Once);

        mockServersApiClient.Verify(x => x.CoD4xRcon.V1.BanClient(
            It.IsAny<Guid>(),
            It.IsAny<CoD4xClientReasonRequestDto>(),
            It.IsAny<CancellationToken>()), Times.Never);
        mockServersApiClient.Verify(x => x.CoD4xRcon.V1.BanClient(
            It.IsAny<Guid>(),
            It.IsAny<CoD4xClientReasonRequestDto>(),
            It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task KickRconPlayer_Cod4_UsesGameScopedKickEndpoint()
    {
        var serverId = Guid.NewGuid();

        mockRepositoryApiClient
            .Setup(x => x.GameServers.V1.GetGameServer(serverId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<GameServerDto>(HttpStatusCode.OK, new ApiResponse<GameServerDto>(CreateGameServerDto(serverId, GameType.CallOfDuty4))));

        mockAuthorizationService
            .Setup(x => x.AuthorizeAsync(It.IsAny<ClaimsPrincipal>(), It.IsAny<object>(), It.IsAny<string>()))
            .ReturnsAsync(AuthorizationResult.Success());

        ConfigureModerationTarget(serverId, GameType.CallOfDuty4, 2, "guid-player-three", "PlayerThree");

        mockServersApiClient
            .Setup(x => x.Cod4Rcon.V1.Kick(
                serverId,
                It.IsAny<ClientSlotRequest>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<string>(HttpStatusCode.OK, new ApiResponse<string>("ok")));

        var sut = CreateSut();

        var result = await sut.KickRconPlayer(serverId, 2, "", "PlayerThree", CancellationToken.None);

        var jsonResult = Assert.IsType<JsonResult>(result);
        var payload = JObject.Parse(JsonConvert.SerializeObject(jsonResult.Value));
        Assert.True(payload.Value<bool>("success"));

        mockServersApiClient.Verify(x => x.Cod4Rcon.V1.Kick(
            serverId,
            It.Is<ClientSlotRequest>(r => r.ClientId == 2),
            It.IsAny<CancellationToken>()), Times.Once);

        mockServersApiClient.Verify(x => x.CoD4xRcon.V1.ClientKick(
            It.IsAny<Guid>(),
            It.IsAny<CoD4xClientReasonRequestDto>(),
            It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task KickRconPlayer_Cod4_WhenRconFails_ReturnsFailure()
    {
        var serverId = Guid.NewGuid();

        mockRepositoryApiClient
            .Setup(x => x.GameServers.V1.GetGameServer(serverId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<GameServerDto>(HttpStatusCode.OK, new ApiResponse<GameServerDto>(CreateGameServerDto(serverId, GameType.CallOfDuty4))));

        mockAuthorizationService
            .Setup(x => x.AuthorizeAsync(It.IsAny<ClaimsPrincipal>(), It.IsAny<object>(), It.IsAny<string>()))
            .ReturnsAsync(AuthorizationResult.Success());

        ConfigureModerationTarget(serverId, GameType.CallOfDuty4, 2, "guid-player-three", "PlayerThree");

        mockServersApiClient
            .Setup(x => x.Cod4Rcon.V1.Kick(
                serverId,
                It.IsAny<ClientSlotRequest>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<string>(HttpStatusCode.InternalServerError));

        var sut = CreateSut();

        var result = await sut.KickRconPlayer(serverId, 2, string.Empty, "PlayerThree", CancellationToken.None);

        var jsonResult = Assert.IsType<JsonResult>(result);
        var payload = JObject.Parse(JsonConvert.SerializeObject(jsonResult.Value));
        Assert.False(payload.Value<bool>("success"));
        Assert.Equal("RconFailed", payload.Value<string>("error"));
    }

    [Fact]
    public async Task TempBanRconPlayer_Cod2_UsesGameScopedTempBanEndpointWithServerDefaultDuration()
    {
        var serverId = Guid.NewGuid();

        mockRepositoryApiClient
            .Setup(x => x.GameServers.V1.GetGameServer(serverId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<GameServerDto>(HttpStatusCode.OK, new ApiResponse<GameServerDto>(CreateGameServerDto(serverId, GameType.CallOfDuty2))));

        mockAuthorizationService
            .Setup(x => x.AuthorizeAsync(It.IsAny<ClaimsPrincipal>(), It.IsAny<object>(), It.IsAny<string>()))
            .ReturnsAsync(AuthorizationResult.Success());

        ConfigureModerationTarget(serverId, GameType.CallOfDuty2, 4, "guid-player-four", "PlayerFour");

        mockServersApiClient
            .Setup(x => x.Cod2Rcon.V1.TempBan(
                serverId,
                It.IsAny<ClientSlotRequest>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<string>(HttpStatusCode.OK, new ApiResponse<string>("ok")));

        var sut = CreateSut();

        var result = await sut.TempBanRconPlayer(serverId, 4, string.Empty, "PlayerFour", CancellationToken.None);

        var jsonResult = Assert.IsType<JsonResult>(result);
        var payload = JObject.Parse(JsonConvert.SerializeObject(jsonResult.Value));
        Assert.True(payload.Value<bool>("success"));
        Assert.Contains("server default", payload.Value<string>("message") ?? string.Empty, StringComparison.OrdinalIgnoreCase);

        mockServersApiClient.Verify(x => x.Cod2Rcon.V1.TempBan(
            serverId,
            It.Is<ClientSlotRequest>(r => r.ClientId == 4),
            It.IsAny<CancellationToken>()), Times.Once);

        mockServersApiClient.Verify(x => x.CoD4xRcon.V1.TempBanPlayerByPlayerIdentifier(
            It.IsAny<Guid>(),
            It.IsAny<CoD4xTempBanRequestDto>(),
            It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task TempBanRconPlayer_Cod2_WhenRconFails_ReturnsFailure()
    {
        var serverId = Guid.NewGuid();

        mockRepositoryApiClient
            .Setup(x => x.GameServers.V1.GetGameServer(serverId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<GameServerDto>(HttpStatusCode.OK, new ApiResponse<GameServerDto>(CreateGameServerDto(serverId, GameType.CallOfDuty2))));

        mockAuthorizationService
            .Setup(x => x.AuthorizeAsync(It.IsAny<ClaimsPrincipal>(), It.IsAny<object>(), It.IsAny<string>()))
            .ReturnsAsync(AuthorizationResult.Success());

        ConfigureModerationTarget(serverId, GameType.CallOfDuty2, 4, "guid-player-four", "PlayerFour");

        mockServersApiClient
            .Setup(x => x.Cod2Rcon.V1.TempBan(
                serverId,
                It.IsAny<ClientSlotRequest>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<string>(HttpStatusCode.InternalServerError));

        var sut = CreateSut();

        var result = await sut.TempBanRconPlayer(serverId, 4, string.Empty, "PlayerFour", CancellationToken.None);

        var jsonResult = Assert.IsType<JsonResult>(result);
        var payload = JObject.Parse(JsonConvert.SerializeObject(jsonResult.Value));
        Assert.False(payload.Value<bool>("success"));
        Assert.Equal("RconFailed", payload.Value<string>("error"));
    }

    [Fact]
    public async Task BanRconPlayer_Cod5_UsesGameScopedBanEndpoint()
    {
        var serverId = Guid.NewGuid();

        mockRepositoryApiClient
            .Setup(x => x.GameServers.V1.GetGameServer(serverId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<GameServerDto>(HttpStatusCode.OK, new ApiResponse<GameServerDto>(CreateGameServerDto(serverId, GameType.CallOfDuty5))));

        mockAuthorizationService
            .Setup(x => x.AuthorizeAsync(It.IsAny<ClaimsPrincipal>(), It.IsAny<object>(), It.IsAny<string>()))
            .ReturnsAsync(AuthorizationResult.Success());

        ConfigureModerationTarget(serverId, GameType.CallOfDuty5, 7, "guid-player-five", "PlayerFive");

        mockServersApiClient
            .Setup(x => x.Cod5Rcon.V1.Ban(
                serverId,
                It.IsAny<ClientSlotRequest>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<string>(HttpStatusCode.OK, new ApiResponse<string>("ok")));

        var sut = CreateSut();

        var result = await sut.BanRconPlayer(serverId, 7, string.Empty, "PlayerFive", CancellationToken.None);

        var jsonResult = Assert.IsType<JsonResult>(result);
        var payload = JObject.Parse(JsonConvert.SerializeObject(jsonResult.Value));
        Assert.True(payload.Value<bool>("success"));

        mockServersApiClient.Verify(x => x.Cod5Rcon.V1.Ban(
            serverId,
            It.Is<ClientSlotRequest>(r => r.ClientId == 7),
            It.IsAny<CancellationToken>()), Times.Once);

        mockServersApiClient.Verify(x => x.CoD4xRcon.V1.BanPlayerByPlayerIdentifier(
            It.IsAny<Guid>(),
            It.IsAny<CoD4xPermBanRequestDto>(),
            It.IsAny<CancellationToken>()), Times.Never);
        mockServersApiClient.Verify(x => x.CoD4xRcon.V1.BanClient(
            It.IsAny<Guid>(),
            It.IsAny<CoD4xClientReasonRequestDto>(),
            It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task BanRconPlayer_Cod5_WhenRconFails_ReturnsFailure()
    {
        var serverId = Guid.NewGuid();

        mockRepositoryApiClient
            .Setup(x => x.GameServers.V1.GetGameServer(serverId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<GameServerDto>(HttpStatusCode.OK, new ApiResponse<GameServerDto>(CreateGameServerDto(serverId, GameType.CallOfDuty5))));

        mockAuthorizationService
            .Setup(x => x.AuthorizeAsync(It.IsAny<ClaimsPrincipal>(), It.IsAny<object>(), It.IsAny<string>()))
            .ReturnsAsync(AuthorizationResult.Success());

        ConfigureModerationTarget(serverId, GameType.CallOfDuty5, 7, "guid-player-five", "PlayerFive");

        mockServersApiClient
            .Setup(x => x.Cod5Rcon.V1.Ban(
                serverId,
                It.IsAny<ClientSlotRequest>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<string>(HttpStatusCode.InternalServerError));

        var sut = CreateSut();

        var result = await sut.BanRconPlayer(serverId, 7, string.Empty, "PlayerFive", CancellationToken.None);

        var jsonResult = Assert.IsType<JsonResult>(result);
        var payload = JObject.Parse(JsonConvert.SerializeObject(jsonResult.Value));
        Assert.False(payload.Value<bool>("success"));
        Assert.Equal("RconFailed", payload.Value<string>("error"));
    }

    [Fact]
    public async Task GetMapRotation_Cod4x_ReturnsEmptyWhenNoEffectiveRotation()
    {
        var serverId = Guid.NewGuid();

        mockRepositoryApiClient
            .Setup(x => x.GameServers.V1.GetGameServer(serverId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<GameServerDto>(HttpStatusCode.OK, new ApiResponse<GameServerDto>(CreateGameServerDto(serverId, GameType.CallOfDuty4x))));

        mockAuthorizationService
            .Setup(x => x.AuthorizeAsync(It.IsAny<ClaimsPrincipal>(), It.IsAny<object>(), It.IsAny<string>()))
            .ReturnsAsync(AuthorizationResult.Success());

        mockRepositoryApiClient
            .Setup(x => x.MapRotations.V1.GetEffectiveServerRotation(serverId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<PublicServerRotationDto>(
                HttpStatusCode.OK,
                new ApiResponse<PublicServerRotationDto>(new PublicServerRotationDto { GameServerId = serverId })));

        var sut = CreateSut();

        var result = await sut.GetMapRotation(serverId, CancellationToken.None);

        var jsonResult = Assert.IsType<JsonResult>(result);
        var payload = JObject.Parse(JsonConvert.SerializeObject(jsonResult.Value));
        Assert.True(payload.Value<bool>("success"));
        Assert.Empty(payload["maps"]!);
        mockServersApiClient.Verify(x => x.CoD4xRcon.V1.GetMaps(serverId, It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task GetMapRotation_Cod4x_WhenRepositoryRequestFails_ReturnsFailurePayload()
    {
        var serverId = Guid.NewGuid();

        mockRepositoryApiClient
            .Setup(x => x.GameServers.V1.GetGameServer(serverId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<GameServerDto>(HttpStatusCode.OK, new ApiResponse<GameServerDto>(CreateGameServerDto(serverId, GameType.CallOfDuty4x))));

        mockAuthorizationService
            .Setup(x => x.AuthorizeAsync(It.IsAny<ClaimsPrincipal>(), It.IsAny<object>(), It.IsAny<string>()))
            .ReturnsAsync(AuthorizationResult.Success());

        mockRepositoryApiClient
            .Setup(x => x.MapRotations.V1.GetEffectiveServerRotation(serverId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<PublicServerRotationDto>(HttpStatusCode.InternalServerError));

        var sut = CreateSut();

        var result = await sut.GetMapRotation(serverId, CancellationToken.None);

        var jsonResult = Assert.IsType<JsonResult>(result);
        var payload = JObject.Parse(JsonConvert.SerializeObject(jsonResult.Value));
        Assert.False(payload.Value<bool>("success"));

        var maps = payload["maps"] as JArray;
        Assert.NotNull(maps);
        Assert.Empty(maps);
    }

    private static GameServerDto CreateGameServerDto(
        Guid gameServerId,
        GameType gameType = GameType.CallOfDuty4,
        GameServerPlatform platform = GameServerPlatform.Windows)
    {
        var json = JsonConvert.SerializeObject(new
        {
            GameServerId = gameServerId,
            Title = "Test Server",
            GameType = gameType,
            Platform = platform,
            Hostname = "127.0.0.1",
            QueryPort = 28960,
            AgentEnabled = true,
            FileTransportEnabled = true,
            FileTransportType = "Ftp",
            RconEnabled = true,
            BanFileSyncEnabled = false,
            BanFileRootPath = "/",
            ServerListEnabled = false,
            ServerListPosition = 1
        });

        return JsonConvert.DeserializeObject<GameServerDto>(json)!;
    }

    private void ConfigureModerationTarget(Guid serverId, GameType gameType, int playerSlot, string playerGuid, string playerName)
    {
        var player = JsonConvert.DeserializeObject<PlayerDto>(JsonConvert.SerializeObject(new
        {
            PlayerId = Guid.Parse("99999999-9999-9999-9999-999999999999"),
            GameType = gameType.ToString(),
            Username = playerName,
            Guid = playerGuid,
            IpAddress = "127.0.0.9",
            FirstSeen = DateTime.UtcNow.AddDays(-1),
            LastSeen = DateTime.UtcNow,
        }))!;

        if (gameType == GameType.CallOfDuty4x)
        {
            var status = JsonConvert.DeserializeObject<CoD4xStatusResponseDto>(JsonConvert.SerializeObject(new
            {
                Players = new[]
                {
                    new { Num = playerSlot, PlayerIdentifier = playerGuid, Name = playerName, IpAddress = string.Empty, Rate = 25000, Ping = 42 },
                },
            }))!;
            mockServersApiClient
                .Setup(x => x.CoD4xRcon.V1.Status(serverId, It.IsAny<CancellationToken>()))
                .ReturnsAsync(new ApiResult<CoD4xStatusResponseDto>(HttpStatusCode.OK, new ApiResponse<CoD4xStatusResponseDto>(status)));
        }
        else
        {
            var status = JsonConvert.DeserializeObject<RconStatusResponseDto>(JsonConvert.SerializeObject(new
            {
                Players = new[]
                {
                    new { Num = playerSlot, Guid = playerGuid, Name = playerName, IpAddress = string.Empty, Rate = 25000, Ping = 42 },
                },
            }))!;

            switch (gameType)
            {
                case GameType.CallOfDuty2:
                    mockServersApiClient.Setup(x => x.Cod2Rcon.V1.Status(serverId, It.IsAny<CancellationToken>()))
                        .ReturnsAsync(new ApiResult<RconStatusResponseDto>(HttpStatusCode.OK, new ApiResponse<RconStatusResponseDto>(status)));
                    break;
                case GameType.CallOfDuty4:
                    mockServersApiClient.Setup(x => x.Cod4Rcon.V1.Status(serverId, It.IsAny<CancellationToken>()))
                        .ReturnsAsync(new ApiResult<RconStatusResponseDto>(HttpStatusCode.OK, new ApiResponse<RconStatusResponseDto>(status)));
                    break;
                case GameType.CallOfDuty5:
                    mockServersApiClient.Setup(x => x.Cod5Rcon.V1.Status(serverId, It.IsAny<CancellationToken>()))
                        .ReturnsAsync(new ApiResult<RconStatusResponseDto>(HttpStatusCode.OK, new ApiResponse<RconStatusResponseDto>(status)));
                    break;
                case GameType.Unknown:
                    break;
                case GameType.Insurgency:
                    break;
                case GameType.ArkSurvivalEvolved:
                    break;
                case GameType.Battlefield1:
                    break;
                case GameType.Battlefield3:
                    break;
                case GameType.Battlefield4:
                    break;
                case GameType.Battlefield5:
                    break;
                case GameType.BattlefieldBadCompany2:
                    break;
                case GameType.CrysisWars:
                    break;
                case GameType.Left4Dead2:
                    break;
                case GameType.Minecraft:
                    break;
                case GameType.PlayerUnknownsBattleground:
                    break;
                case GameType.RisingStormVietnam:
                    break;
                case GameType.Rust:
                    break;
                case GameType.WarThunder:
                    break;
                case GameType.WorldOfWarships:
                    break;
                case GameType.WorldWar3:
                    break;
                case GameType.UnrealTournament2004:
                    break;
                case GameType.Arma:
                    break;
                case GameType.Arma2:
                    break;
                case GameType.Arma3:
                    break;
                case GameType.CallOfDuty4x:
                    break;
                default:
                    break;
            }
        }

        mockRepositoryApiClient
            .Setup(x => x.Players.V1.GetPlayerByGameType(
                gameType,
                playerGuid,
                PlayerEntityOptions.None))
            .ReturnsAsync(new ApiResult<PlayerDto>(
                HttpStatusCode.OK,
                new ApiResponse<PlayerDto>(player)));
        mockAdminActionTopics
            .Setup(x => x.CreateTopicForAdminAction(
                It.IsAny<AdminActionType>(),
                gameType,
                player.PlayerId,
                playerName,
                It.IsAny<DateTime>(),
                It.IsAny<string>(),
                It.IsAny<string?>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(123456);
        mockRepositoryApiClient
            .Setup(x => x.AdminActions.V1.CreateAdminAction(It.IsAny<CreateAdminActionDto>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult(HttpStatusCode.Created));
    }

    private static ChatMessageDto CreateChatMessageDto(Guid chatMessageId, Guid gameServerId, DateTime timestampUtc)
    {
        var json = JsonConvert.SerializeObject(new
        {
            ChatMessageId = chatMessageId,
            GameServerId = gameServerId,
            PlayerId = Guid.NewGuid(),
            Username = "TestPlayer",
            ChatType = "All",
            Message = "Test message",
            Timestamp = timestampUtc,
            Locked = false,
            Player = new { PlayerId = Guid.NewGuid(), Username = "TestPlayer", GameType = GameType.CallOfDuty4x },
            GameServer = new
            {
                GameServerId = gameServerId,
                Title = "Test Server",
                GameType = GameType.CallOfDuty4x,
                Hostname = "127.0.0.1",
                QueryPort = 28960,
                AgentEnabled = true,
                FileTransportEnabled = true,
                FileTransportType = "Ftp",
                RconEnabled = true,
                BanFileSyncEnabled = false,
                BanFileRootPath = "/",
                ServerListEnabled = false,
                ServerListPosition = 1
            }
        });

        return JsonConvert.DeserializeObject<ChatMessageDto>(json)!;
    }

    private static GameServerEventDto CreateGameServerEventDto(Guid eventId, Guid gameServerId, DateTime timestampUtc, string? eventData)
    {
        var json = JsonConvert.SerializeObject(new
        {
            GameServerEventId = eventId,
            GameServerId = gameServerId,
            Timestamp = timestampUtc,
            EventType = "TestEvent",
            EventData = eventData,
            GameServer = new
            {
                GameServerId = gameServerId,
                Title = "Test Server",
                GameType = GameType.CallOfDuty4x,
                Hostname = "127.0.0.1",
                QueryPort = 28960,
                AgentEnabled = true,
                FileTransportEnabled = true,
                FileTransportType = "Ftp",
                RconEnabled = true,
                BanFileSyncEnabled = false,
                BanFileRootPath = "/",
                ServerListEnabled = false,
                ServerListPosition = 1
            }
        });

        return JsonConvert.DeserializeObject<GameServerEventDto>(json)!;
    }

    private static string BuildFeedItemId(string sourceType, Guid id)
    {
        return $"{sourceType}:{id:N}";
    }
}
