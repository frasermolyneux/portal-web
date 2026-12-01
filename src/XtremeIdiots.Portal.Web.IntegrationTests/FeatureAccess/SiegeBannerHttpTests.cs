using Microsoft.Extensions.DependencyInjection;
using Moq;
using MX.Api.Abstractions;
using Newtonsoft.Json;
using System.Net;
using XtremeIdiots.Portal.Repository.Abstractions.Constants.V1;
using XtremeIdiots.Portal.Repository.Abstractions.Models.V1.GameServers;
using XtremeIdiots.Portal.Repository.Abstractions.Models.V1.SiegeMode;
using XtremeIdiots.Portal.Repository.Api.Client.V1;
using XtremeIdiots.Portal.Web.IntegrationTests.Authentication;
using XtremeIdiots.Portal.Web.IntegrationTests.Hosting;

namespace XtremeIdiots.Portal.Web.IntegrationTests.FeatureAccess;

[Trait("Category", "HttpIntegration")]
public sealed class SiegeBannerHttpTests
{
    [Fact]
    public async Task Banner_ReflectsFreshSessionAndExpiryOnSuccessiveRequests()
    {
        var id = Guid.NewGuid();
        var server = JsonConvert.DeserializeObject<GameServerDto>(JsonConvert.SerializeObject(new
        {
            GameServerId = id,
            GameType = GameType.CallOfDuty4,
            Title = "Synthetic Siege Server"
        }))!;
        var repository = new Mock<IRepositoryApiClient> { DefaultValue = DefaultValue.Mock };
        repository.Setup(r => r.GameServers.V1.GetGameServers(null, null, null, 0, 100,
                GameServerOrder.ServerListPosition, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<CollectionModel<GameServerDto>>(HttpStatusCode.OK,
                new ApiResponse<CollectionModel<GameServerDto>>(new CollectionModel<GameServerDto>([server]))));
        repository.SetupSequence(r => r.SiegeMode.V1.GetCurrentSessions(
                It.Is<CurrentSiegeSessionsQueryDto>(q => q.GameServerIds.SequenceEqual(new[] { id })), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result(new SiegeSessionDto { GameServerId = id, ExpiresAtUtc = DateTime.UtcNow.AddMinutes(5), Mode = SiegeSessionMode.DryRun }))
            .ReturnsAsync(Result());
        await using var host = await PortalWebTestHost.CreateAsync(services => services.AddSingleton(repository.Object));
        host.Client.DefaultRequestHeaders.Add(TestAuthenticationDefaults.HeaderName, TestPrincipalProfiles.SeniorAdmin);

        using var active = await host.Client.GetAsync("/SiegeMode/Banner");
        var activeHtml = await active.Content.ReadAsStringAsync();
        using var inactive = await host.Client.GetAsync("/SiegeMode/Banner");
        var inactiveHtml = await inactive.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, active.StatusCode);
        Assert.Contains("Synthetic Siege Server", activeHtml);
        Assert.Contains("Dry Run", activeHtml);
        Assert.Equal(HttpStatusCode.OK, inactive.StatusCode);
        Assert.DoesNotContain("Synthetic Siege Server", inactiveHtml);
        repository.Verify(r => r.SiegeMode.V1.GetCurrentSessions(It.IsAny<CurrentSiegeSessionsQueryDto>(), It.IsAny<CancellationToken>()), Times.Exactly(2));
    }

    private static ApiResult<CollectionModel<SiegeSessionDto>> Result(params SiegeSessionDto[] sessions)
        => new(HttpStatusCode.OK, new ApiResponse<CollectionModel<SiegeSessionDto>>(new CollectionModel<SiegeSessionDto>(sessions)));
}
