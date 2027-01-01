using Microsoft.ApplicationInsights;
using Microsoft.ApplicationInsights.Extensibility;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Moq;
using MX.Api.Abstractions;
using MX.Observability.ApplicationInsights.Auditing;
using Newtonsoft.Json;
using System.Net;
using XtremeIdiots.Portal.Repository.Abstractions.Constants.V1;
using XtremeIdiots.Portal.Repository.Abstractions.Models.V1.GameServers;
using XtremeIdiots.Portal.Repository.Api.Client.V1;
using XtremeIdiots.Portal.Web.Controllers;
using XtremeIdiots.Portal.Web.ViewModels.Analytics;

namespace XtremeIdiots.Portal.Web.Tests.Controllers;

public class AnalyticsControllerTests
{
    [Fact]
    public async Task GameAndServerSelectors_ExcludeVoice()
    {
        var repository = new Mock<IRepositoryApiClient> { DefaultValue = DefaultValue.Mock };
        var gameId = Guid.NewGuid();
        var voiceId = Guid.NewGuid();
        var servers = new[]
        {
            JsonConvert.DeserializeObject<GameServerDto>(JsonConvert.SerializeObject(new { GameServerId = gameId, Title = "Game", GameType = GameType.CallOfDuty4 }))!,
            JsonConvert.DeserializeObject<GameServerDto>(JsonConvert.SerializeObject(new { GameServerId = voiceId, Title = "Voice", GameType = GameType.TeamSpeak3 }))!
        };
        repository.Setup(r => r.GameServers.V1.GetGameServers(It.IsAny<GameType[]?>(), null, null, 0, 200,
                GameServerOrder.ServerListPosition, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<CollectionModel<GameServerDto>>(HttpStatusCode.OK,
                new ApiResponse<CollectionModel<GameServerDto>>(new CollectionModel<GameServerDto>(servers))));
        repository.Setup(r => r.GameServers.V1.GetGameServer(voiceId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<GameServerDto>(HttpStatusCode.OK, new ApiResponse<GameServerDto>(servers[1])));
        var sut = new AnalyticsController(repository.Object, new TelemetryClient(new TelemetryConfiguration()),
            Mock.Of<ILogger<AnalyticsController>>(), Mock.Of<IConfiguration>(), Mock.Of<IAuditLogger>())
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
        };

        Assert.IsType<NotFoundResult>(sut.Game(GameType.TeamSpeak3));
        var game = Assert.IsType<AnalyticsGameViewModel>(Assert.IsType<ViewResult>(sut.Game(null)).Model);
        Assert.DoesNotContain(GameType.TeamSpeak3, game.Games);
        Assert.NotEqual(GameType.TeamSpeak3, game.SelectedGame);
        Assert.IsType<NotFoundResult>(await sut.Server(voiceId));
        var server = Assert.IsType<AnalyticsServerViewModel>(Assert.IsType<ViewResult>(await sut.Server(null)).Model);
        Assert.Equal(gameId, Assert.Single(server.Servers).GameServerId);
        Assert.Equal(gameId, server.SelectedServerId);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ServerLookupFailure_ReturnsUnavailable(bool timeout)
    {
        var repository = new Mock<IRepositoryApiClient> { DefaultValue = DefaultValue.Mock };
        repository.Setup(r => r.GameServers.V1.GetGameServers(It.IsAny<GameType[]?>(), null, null, 0, 200,
                GameServerOrder.ServerListPosition, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<CollectionModel<GameServerDto>>(HttpStatusCode.OK,
                new ApiResponse<CollectionModel<GameServerDto>>(new CollectionModel<GameServerDto>([]))));
        repository.Setup(r => r.GameServers.V1.GetGameServer(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(timeout ? new TaskCanceledException("Dependency timeout") : new HttpRequestException("Dependency failure"));
        var sut = new AnalyticsController(repository.Object, new TelemetryClient(new TelemetryConfiguration()),
            Mock.Of<ILogger<AnalyticsController>>(), Mock.Of<IConfiguration>(), Mock.Of<IAuditLogger>())
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
        };

        Assert.Equal(StatusCodes.Status503ServiceUnavailable, Assert.IsType<StatusCodeResult>(await sut.Server(Guid.NewGuid())).StatusCode);
    }
}
