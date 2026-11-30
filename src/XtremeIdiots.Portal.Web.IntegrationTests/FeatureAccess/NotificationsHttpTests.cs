using Microsoft.Extensions.DependencyInjection;
using Moq;
using MX.Api.Abstractions;
using System.Net;
using System.Net.Http.Json;
using XtremeIdiots.Portal.Repository.Api.Client.V1;
using XtremeIdiots.Portal.Web.IntegrationTests.Authentication;
using XtremeIdiots.Portal.Web.IntegrationTests.Hosting;

namespace XtremeIdiots.Portal.Web.IntegrationTests.FeatureAccess;

[Trait("Category", "HttpIntegration")]
public sealed class NotificationsHttpTests
{
    [Fact]
    public async Task UnreadCount_DefaultScenarioReturnsAnExplicitZero()
    {
        await using var host = await PortalWebTestHost.CreateAsync();
        host.Client.DefaultRequestHeaders.Add(TestAuthenticationDefaults.HeaderName, TestPrincipalProfiles.SeniorAdmin);

        using var response = await host.Client.GetAsync("/api/notifications/unread-count");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(0, (await response.Content.ReadFromJsonAsync<Dictionary<string, int>>())!["count"]);
    }

    [Fact]
    public async Task UnreadCount_ScenarioDependencyFailureIsNotOverriddenByLayoutDefaults()
    {
        var repository = new Mock<IRepositoryApiClient> { DefaultValue = DefaultValue.Mock };
        repository.Setup(api => api.Notifications.V1.GetUnreadNotificationCount(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<int>(HttpStatusCode.ServiceUnavailable));
        await using var host = await PortalWebTestHost.CreateAsync(services => services.AddSingleton(repository.Object));
        host.Client.DefaultRequestHeaders.Add(TestAuthenticationDefaults.HeaderName, TestPrincipalProfiles.SeniorAdmin);

        using var response = await host.Client.GetAsync("/api/notifications/unread-count");

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
    }
}
