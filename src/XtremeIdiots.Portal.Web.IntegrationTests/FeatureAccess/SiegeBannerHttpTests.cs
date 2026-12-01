using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using MX.Api.Abstractions;
using MX.Api.Client;
using MX.Api.Client.Auth;
using Newtonsoft.Json;
using RestSharp;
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
        using var transport = new SessionTransport(id);
        Mock.Get(repository.Object.SiegeMode).Setup(api => api.V1).Returns(new SiegeModeApi(
            NullLogger<BaseApi<RepositoryApiClientOptions>>.Instance, new TestTokenProvider(), transport,
            new RepositoryApiClientOptions { BaseUrl = "https://example.test", MaxRetryCount = 1 }));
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
        Assert.Equal(2, transport.Requests.Count);
        Assert.All(transport.Requests, request =>
        {
            Assert.Equal(Method.Post, request.Method);
            Assert.Equal("v1/siege-sessions/current", request.Resource);
            var body = Assert.IsType<CurrentSiegeSessionsQueryDto>(
                Assert.Single(request.Parameters, parameter => parameter.Type == ParameterType.RequestBody).Value);
            Assert.Equal(new[] { id }, body.GameServerIds);
        });
    }

    private sealed class TestTokenProvider : IApiTokenProvider
    {
        public Task<string> GetAccessTokenAsync(string audience, CancellationToken cancellationToken = default) => Task.FromResult("test-token");
    }

    private sealed class SessionTransport(Guid serverId) : IRestClientService
    {
        public List<RestRequest> Requests { get; } = [];

        public Task<RestResponse> ExecuteAsync(string baseUrl, RestRequest request, CancellationToken cancellationToken = default)
        {
            Requests.Add(request);
            var items = Requests.Count == 1
                ? new[] { new SiegeSessionDto { GameServerId = serverId, ExpiresAtUtc = DateTime.UtcNow.AddMinutes(5), Mode = SiegeSessionMode.DryRun } }
                : [];
            return Task.FromResult(new RestResponse
            {
                StatusCode = HttpStatusCode.OK,
                Content = JsonConvert.SerializeObject(new { data = new { items } })
            });
        }

        public Task<RestResponse> ExecuteWithNamedOptionsAsync(string optionsName, RestRequest request, CancellationToken cancellationToken = default)
            => throw new NotSupportedException();

        public void Dispose() { }
    }
}
