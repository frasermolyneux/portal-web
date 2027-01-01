using Microsoft.Extensions.DependencyInjection;
using Moq;
using MX.Api.Abstractions;
using Newtonsoft.Json;
using System.Net;
using XtremeIdiots.Portal.Repository.Abstractions.Constants.V1;
using XtremeIdiots.Portal.Repository.Abstractions.Models.V1.GameServers;
using XtremeIdiots.Portal.Repository.Api.Client.V1;
using XtremeIdiots.Portal.Web.IntegrationTests.Authentication;
using XtremeIdiots.Portal.Web.IntegrationTests.Hosting;

namespace XtremeIdiots.Portal.Web.IntegrationTests.FeatureAccess;

[Trait("Category", "HttpIntegration")]
public sealed class AnalyticsMixedInventoryHttpTests
{
    [Theory]
    [InlineData("unsuccessful")]
    [InlineData("missing-payload")]
    [InlineData("http404")]
    [InlineData("timeout")]
    public async Task InventoryFailure_Returns503InsteadOfEmptySelector(string failure)
    {
        await using var host = await PortalWebTestHost.CreateAsync();
        var repository = Mock.Get(host.Services.GetRequiredService<IRepositoryApiClient>());
        var inventory = repository.Setup(r => r.GameServers.V1.GetGameServers(It.IsAny<GameType[]?>(), null, null,
            0, 200, GameServerOrder.ServerListPosition, It.IsAny<CancellationToken>()));
        if (failure == "http404")
            inventory.ThrowsAsync(new HttpRequestException("Inventory endpoint missing", null, HttpStatusCode.NotFound));
        else if (failure == "timeout")
            inventory.ThrowsAsync(new TaskCanceledException("Inventory timeout"));
        else
            inventory.ReturnsAsync(new ApiResult<CollectionModel<GameServerDto>>(
                failure == "unsuccessful" ? HttpStatusCode.ServiceUnavailable : HttpStatusCode.OK));
        host.Client.DefaultRequestHeaders.Add(TestAuthenticationDefaults.HeaderName, TestPrincipalProfiles.SeniorAdmin);

        using var response = await host.Client.GetAsync("/Analytics/Server");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Null(response.Headers.Location);
        repository.Verify(r => r.GameServers.V1.GetGameServer(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task SuccessfulEmptyInventory_ReturnsEmptySelector()
    {
        await using var host = await PortalWebTestHost.CreateAsync();
        var repository = Mock.Get(host.Services.GetRequiredService<IRepositoryApiClient>());
        repository.Setup(r => r.GameServers.V1.GetGameServers(It.IsAny<GameType[]?>(), null, null,
                0, 200, GameServerOrder.ServerListPosition, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<CollectionModel<GameServerDto>>(HttpStatusCode.OK,
                new ApiResponse<CollectionModel<GameServerDto>>(new CollectionModel<GameServerDto>([]))));
        host.Client.DefaultRequestHeaders.Add(TestAuthenticationDefaults.HeaderName, TestPrincipalProfiles.SeniorAdmin);

        using var response = await host.Client.GetAsync("/Analytics/Server");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Null(response.Headers.Location);
        repository.Verify(r => r.GameServers.V1.GetGameServer(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task VoiceSelectors_Return404WithoutErrorPageRedirect()
    {
        await using var host = await PortalWebTestHost.CreateAsync();
        var repository = Mock.Get(host.Services.GetRequiredService<IRepositoryApiClient>());
        var voiceId = Guid.NewGuid();
        repository.Setup(r => r.GameServers.V1.GetGameServers(It.IsAny<GameType[]?>(), null, null,
                0, 200, GameServerOrder.ServerListPosition, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<CollectionModel<GameServerDto>>(HttpStatusCode.OK,
                new ApiResponse<CollectionModel<GameServerDto>>(new CollectionModel<GameServerDto>([]))));
        repository.Setup(r => r.GameServers.V1.GetGameServer(voiceId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<GameServerDto>(HttpStatusCode.OK, new ApiResponse<GameServerDto>(
                JsonConvert.DeserializeObject<GameServerDto>(JsonConvert.SerializeObject(new { GameServerId = voiceId, GameType = GameType.TeamSpeak3 }))!)));
        host.Client.DefaultRequestHeaders.Add(TestAuthenticationDefaults.HeaderName, TestPrincipalProfiles.SeniorAdmin);

        foreach (var path in new[] { "/Analytics/Game?Id=TeamSpeak3", $"/Analytics/Server/{voiceId}" })
        {
            using var response = await host.Client.GetAsync(path);
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            Assert.Null(response.Headers.Location);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ServerLookupThrows_Return503WithoutErrorPageRedirect(bool timeout)
    {
        await using var host = await PortalWebTestHost.CreateAsync();
        var repository = Mock.Get(host.Services.GetRequiredService<IRepositoryApiClient>());
        repository.Setup(r => r.GameServers.V1.GetGameServers(It.IsAny<GameType[]?>(), null, null,
                0, 200, GameServerOrder.ServerListPosition, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<CollectionModel<GameServerDto>>(HttpStatusCode.OK,
                new ApiResponse<CollectionModel<GameServerDto>>(new CollectionModel<GameServerDto>([]))));
        repository.Setup(r => r.GameServers.V1.GetGameServer(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(timeout ? new TaskCanceledException("Dependency timeout") : new HttpRequestException("Lookup failure"));
        host.Client.DefaultRequestHeaders.Add(TestAuthenticationDefaults.HeaderName, TestPrincipalProfiles.SeniorAdmin);

        using var response = await host.Client.GetAsync($"/Analytics/Server/{Guid.NewGuid()}");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Null(response.Headers.Location);
    }

    [Fact]
    public async Task ServerLookupThrows404_Return404WithoutErrorPageRedirect()
    {
        await using var host = await PortalWebTestHost.CreateAsync();
        var repository = Mock.Get(host.Services.GetRequiredService<IRepositoryApiClient>());
        repository.Setup(r => r.GameServers.V1.GetGameServers(It.IsAny<GameType[]?>(), null, null,
                0, 200, GameServerOrder.ServerListPosition, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<CollectionModel<GameServerDto>>(HttpStatusCode.OK,
                new ApiResponse<CollectionModel<GameServerDto>>(new CollectionModel<GameServerDto>([]))));
        repository.Setup(r => r.GameServers.V1.GetGameServer(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new HttpRequestException("Not found", null, HttpStatusCode.NotFound));
        host.Client.DefaultRequestHeaders.Add(TestAuthenticationDefaults.HeaderName, TestPrincipalProfiles.SeniorAdmin);

        using var response = await host.Client.GetAsync($"/Analytics/Server/{Guid.NewGuid()}");
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Null(response.Headers.Location);
    }
}
