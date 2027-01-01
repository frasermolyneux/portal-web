using Microsoft.ApplicationInsights;
using Microsoft.ApplicationInsights.Extensibility;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Moq;
using MX.Api.Abstractions;
using MX.Observability.ApplicationInsights.Auditing;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System.Net;
using System.Reflection;
using XtremeIdiots.Portal.Repository.Abstractions.Constants.V1;
using XtremeIdiots.Portal.Repository.Abstractions.Models.V1.GameServers;
using XtremeIdiots.Portal.Repository.Api.Client.V1;
using XtremeIdiots.Portal.Web.ApiControllers;
using XtremeIdiots.Portal.Web.Services.Settings;

namespace XtremeIdiots.Portal.Web.Tests.ApiControllers;

public class BannersControllerTests
{
    [Fact]
    public async Task BannerList_FiltersVoiceBeforeTheFixedPageLimit()
    {
        var repository = new Mock<IRepositoryApiClient> { DefaultValue = DefaultValue.Mock };
        var configurations = new Mock<IGameServerConfigurationReadService>();
        var inventory = new[]
        {
            JsonConvert.DeserializeObject<GameServerDto>(JsonConvert.SerializeObject(new { GameServerId = Guid.NewGuid(), GameType = GameType.TeamSpeak3 }))!
        }.Concat(Enumerable.Range(0, 50).Select(_ =>
            JsonConvert.DeserializeObject<GameServerDto>(JsonConvert.SerializeObject(new { GameServerId = Guid.NewGuid(), GameType = GameType.CallOfDuty4 }))!)).ToArray();
        repository.Setup(r => r.GameServers.V1.GetGameServers(It.IsAny<GameType[]?>(), null, GameServerFilter.ServerListEnabled,
                0, 50, GameServerOrder.ServerListPosition, It.IsAny<CancellationToken>()))
            .ReturnsAsync((GameType[]? types, Guid[]? _, GameServerFilter? _, int skip, int take, GameServerOrder? _, CancellationToken _) =>
            {
                Assert.NotNull(types);
                Assert.Equal(Enum.GetValues<GameType>().Where(game => game != GameType.TeamSpeak3), types);
                var matching = inventory.Where(server => types.Contains(server.GameType)).Skip(skip).Take(take);
                return new ApiResult<CollectionModel<GameServerDto>>(HttpStatusCode.OK,
                    new ApiResponse<CollectionModel<GameServerDto>>(new CollectionModel<GameServerDto>(matching)));
            });
        configurations.Setup(c => c.GetAsync(It.IsAny<IEnumerable<Guid>>(), false, It.IsAny<CancellationToken>()))
            .ReturnsAsync((IEnumerable<Guid> ids, bool _, CancellationToken _) => ids.ToDictionary(id => id,
                _ => new GameServerReadSettings(null, "<div>Game</div>", new(null, 21, null, null), new(null, 22, null, null))));
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var sut = new BannersController(repository.Object, configurations.Object, cache,
            new TelemetryClient(new TelemetryConfiguration()), Mock.Of<ILogger<BannersController>>(),
            Mock.Of<IConfiguration>(), Mock.Of<IAuditLogger>())
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
        };

        var banners = Assert.IsType<OkObjectResult>(await sut.GetGameServers()).Value;
        Assert.Equal(50, JToken.FromObject(banners!).Count());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BannerList_ExcludesVoiceBeforeReadingConfiguration(bool integration)
    {
        var repository = new Mock<IRepositoryApiClient> { DefaultValue = DefaultValue.Mock };
        var configurations = new Mock<IGameServerConfigurationReadService>();
        var gameId = Guid.NewGuid();
        var voiceId = Guid.NewGuid();
        var servers = new[]
        {
            JsonConvert.DeserializeObject<GameServerDto>(JsonConvert.SerializeObject(new { GameServerId = gameId, GameType = GameType.CallOfDuty4 }))!,
            JsonConvert.DeserializeObject<GameServerDto>(JsonConvert.SerializeObject(new { GameServerId = voiceId, GameType = GameType.TeamSpeak3 }))!
        };
        repository.Setup(r => r.GameServers.V1.GetGameServers(It.IsAny<GameType[]?>(), null, GameServerFilter.ServerListEnabled,
                0, 50, GameServerOrder.ServerListPosition, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<CollectionModel<GameServerDto>>(HttpStatusCode.OK,
                new ApiResponse<CollectionModel<GameServerDto>>(new CollectionModel<GameServerDto>(servers))));
        configurations.Setup(c => c.GetAsync(It.IsAny<IEnumerable<Guid>>(), false, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Dictionary<Guid, GameServerReadSettings>
            {
                [gameId] = new(null, "<div>Game</div>", new(null, 21, null, null), new(null, 22, null, null)),
                [voiceId] = new(null, "<div>Voice</div>", new(null, 21, null, null), new(null, 22, null, null))
            });
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var sut = new BannersController(repository.Object, configurations.Object, cache,
            new TelemetryClient(new TelemetryConfiguration()), Mock.Of<ILogger<BannersController>>(),
            Mock.Of<IConfiguration>(), Mock.Of<IAuditLogger>())
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
        };

        var result = integration ? await sut.GetIntegrationBanners() : await sut.GetGameServers();
        var value = Assert.IsType<OkObjectResult>(result).Value!;
        var banners = integration ? JObject.FromObject(value)["banners"]! : JToken.FromObject(value);
        Assert.Equal("<div>Game</div>", Assert.Single(banners).Value<string>());
        configurations.Verify(c => c.GetAsync(It.Is<IEnumerable<Guid>>(ids => ids.SequenceEqual(new[] { gameId })),
            false, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task BannerList_RequiresConfigurationButAllowsAnUnconfiguredHtmlBanner(bool integration, bool configurationAvailable)
    {
        var repository = new Mock<IRepositoryApiClient> { DefaultValue = DefaultValue.Mock };
        var configurations = new Mock<IGameServerConfigurationReadService>();
        var servers = new[]
        {
            JsonConvert.DeserializeObject<GameServerDto>(JsonConvert.SerializeObject(new { GameServerId = Guid.NewGuid() }))!,
            JsonConvert.DeserializeObject<GameServerDto>(JsonConvert.SerializeObject(new { GameServerId = Guid.NewGuid() }))!
        };
        repository.Setup(r => r.GameServers.V1.GetGameServers(It.IsAny<GameType[]?>(), null, GameServerFilter.ServerListEnabled,
                0, 50, GameServerOrder.ServerListPosition, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<CollectionModel<GameServerDto>>(HttpStatusCode.OK,
                new ApiResponse<CollectionModel<GameServerDto>>(new CollectionModel<GameServerDto>(servers))));
        var settings = new Dictionary<Guid, GameServerReadSettings>
        {
            [servers[0].GameServerId] = new(null, "<div>One server</div>", new(null, 21, null, null), new(null, 22, null, null))
        };
        if (configurationAvailable)
            settings[servers[1].GameServerId] = new(null, null, new(null, 21, null, null), new(null, 22, null, null));
        configurations.Setup(c => c.GetAsync(It.IsAny<IEnumerable<Guid>>(), false, It.IsAny<CancellationToken>()))
            .ReturnsAsync(settings);
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var sut = new BannersController(repository.Object, configurations.Object, cache,
            new TelemetryClient(new TelemetryConfiguration()), Mock.Of<ILogger<BannersController>>(),
            Mock.Of<IConfiguration>(), Mock.Of<IAuditLogger>())
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
        };

        var result = integration
            ? await sut.GetIntegrationBanners()
            : await sut.GetGameServers();

        if (configurationAvailable)
        {
            var value = Assert.IsType<OkObjectResult>(result).Value!;
            var banners = integration ? JObject.FromObject(value)["banners"]! : JToken.FromObject(value);
            Assert.Equal("<div>One server</div>", Assert.Single(banners).Value<string>());
        }
        else
        {
            Assert.Equal(StatusCodes.Status503ServiceUnavailable, Assert.IsType<ObjectResult>(result).StatusCode);
        }
    }

    [Fact]
    public void BannersController_HasClassLevelAuthorizeAttribute()
    {
        var authorizeAttribute = typeof(BannersController).GetCustomAttributes(typeof(AuthorizeAttribute), true).SingleOrDefault();

        Assert.NotNull(authorizeAttribute);
    }

    [Fact]
    public void BannerListActions_AreTheOnlyAnonymousActionsInController()
    {
        var methods = typeof(BannersController).GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly);
        var allowAnonymousMethods = methods
            .Where(method => method.GetCustomAttributes(typeof(AllowAnonymousAttribute), true).Length > 0)
            .ToList();

        Assert.Equal(
            [nameof(BannersController.GetGameServers), nameof(BannersController.GetIntegrationBanners)],
            allowAnonymousMethods.Select(method => method.Name).Order().ToArray());
    }
}
