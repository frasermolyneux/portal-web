using Moq;
using MX.Api.Abstractions;
using System.Net;
using System.Text.Json;
using XtremeIdiots.Portal.Repository.Abstractions.Constants.V1;
using XtremeIdiots.Portal.Repository.Abstractions.Models.V1.Voice;
using XtremeIdiots.Portal.Web.IntegrationTests.Authentication;
using XtremeIdiots.Portal.Web.IntegrationTests.Hosting;

namespace XtremeIdiots.Portal.Web.IntegrationTests.Workflows.Voice;

[Trait("Category", "HttpIntegration")]
public sealed class VoiceEndpointTests
{
    [Fact]
    public async Task PublicProjectionHasOnlyAllowlistedFields()
    {
        var scenario = new VoiceScenario();
        await using var host = await PortalWebTestHost.CreateAsync(scenario.Configure);
        using var response = await host.Client.GetAsync("/api/integration/v1/voice");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var root = json.RootElement;
        Assert.Equal(["channels", "members", "observedUtc", "revision", "schemaVersion", "serverId", "state"],
            root.EnumerateObject().Select(p => p.Name).Order().ToArray());
        Assert.Equal(["channelId", "isSpacer", "name", "order", "parentChannelId", "passwordProtected"],
            root.GetProperty("channels")[0].EnumerateObject().Select(p => p.Name).Order().ToArray());
        Assert.Equal(["channelId", "countryCode", "countryName", "nickname", "order"],
            root.GetProperty("members")[0].EnumerateObject().Select(p => p.Name).Order().ToArray());
        scenario.Repository.Verify(r => r.Voice.V1.GetSnapshot(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task ChannelIconsAreLinkedFromFeedAndTreeAndServedCacheable()
    {
        var scenario = new VoiceScenario();
        await using var host = await PortalWebTestHost.CreateAsync(scenario.Configure);
        var path = $"/api/integration/v1/voice/icons/{VoiceScenario.IconId}";

        using var feed = JsonDocument.Parse(await host.Client.GetStringAsync("/api/integration/v1/voice"));
        var channel = feed.RootElement.GetProperty("channels").EnumerateArray().Single(c => c.TryGetProperty("iconUrl", out _));
        Assert.Equal($"https://portal.xtremeidiots.com{path}", channel.GetProperty("iconUrl").GetString());
        Assert.Contains($"src=\"{path}\" alt=\"\"", await host.Client.GetStringAsync("/Voice"));

        for (var request = 0; request < 2; request++)
        {
            using var icon = await host.Client.GetAsync(path);
            Assert.Equal(HttpStatusCode.OK, icon.StatusCode);
            Assert.Equal("image/png", icon.Content.Headers.ContentType?.MediaType);
            Assert.Equal("public, max-age=31536000, immutable", icon.Headers.GetValues("Cache-Control").Single());
            Assert.Equal("nosniff", icon.Headers.GetValues("X-Content-Type-Options").Single());
            Assert.Equal("default-src 'none'", icon.Headers.GetValues("Content-Security-Policy").Single());
            Assert.Equal(VoiceScenario.IconContent, await icon.Content.ReadAsByteArrayAsync());
        }

        scenario.Repository.Verify(r => r.Voice.V1.GetIcon(VoiceScenario.ServerId, VoiceScenario.IconId, It.IsAny<CancellationToken>()), Times.Once);
        scenario.Repository.Setup(r => r.Voice.V1.GetIcon(VoiceScenario.ServerId, 1, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<VoiceIconDto>(HttpStatusCode.NotFound));
        using var missing = await host.Client.GetAsync("/api/integration/v1/voice/icons/1");
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        Assert.True(missing.Headers.CacheControl?.NoStore);
    }

    [Theory]
    [InlineData(VoiceSnapshotState.Online)]
    [InlineData(VoiceSnapshotState.Stale)]
    [InlineData(VoiceSnapshotState.Offline)]
    public async Task PublicTreeEscapesNamesAndLabelsHistoricalData(VoiceSnapshotState state)
    {
        var scenario = new VoiceScenario(state);
        await using var host = await PortalWebTestHost.CreateAsync(scenario.Configure);
        using var response = await host.Client.GetAsync("/Voice");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var html = await response.Content.ReadAsStringAsync();
        Assert.Contains("data-testid=\"nav-voice\"", html);
        if (state == VoiceSnapshotState.Online)
        {
            Assert.Contains("Admin lounge", html);
            Assert.Contains("Away", html);
            Assert.Contains("&lt;script&gt;sample&lt;/script&gt;", html);
            Assert.Contains("/images/flags/unknown.png", html);
        }
        else
        {
            Assert.Contains("Public channels and membership are unavailable", html);
            Assert.DoesNotContain("No channels were returned in this observation", html);
            Assert.DoesNotContain("Sample Fraser", html);
        }

        Assert.DoesNotContain("Elevated-only topic", html);
        Assert.DoesNotContain(VoiceScenario.IdentityId.ToString(), html);
        Assert.Equal(state != VoiceSnapshotState.Online, html.Contains("No one is confirmed connected now", StringComparison.Ordinal));
    }

    [Fact]
    public async Task NoConfigurationIsUnknownAndIntegrationUnavailable()
    {
        await using var host = await PortalWebTestHost.CreateAsync();
        using var response = await host.Client.GetAsync("/Voice");
        var html = await response.Content.ReadAsStringAsync();
        Assert.Contains("membership are unknown", html);
        Assert.DoesNotContain("data-testid=\"nav-voice\"", html);
        using var integration = await host.Client.GetAsync("/api/integration/v1/voice");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, integration.StatusCode);
    }

    [Fact]
    public async Task DependencyFailureIsNotAnEmptyOnlineRoster()
    {
        var scenario = new VoiceScenario();
        scenario.Repository.Setup(r => r.Voice.V1.GetPublicSnapshot(VoiceScenario.ServerId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<VoicePublicSnapshotDto>(HttpStatusCode.ServiceUnavailable));
        await using var host = await PortalWebTestHost.CreateAsync(scenario.Configure);
        using var response = await host.Client.GetAsync("/api/integration/v1/voice");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
    }

    [Theory]
    [InlineData("/api/integration/v1/voice")]
    [InlineData("/Voice")]
    public async Task ThrownDependencyFailurePreserves503(string route)
    {
        var scenario = new VoiceScenario();
        scenario.Repository.Setup(r => r.Voice.V1.GetPublicSnapshot(VoiceScenario.ServerId, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new MX.Api.Client.ApiHttpRequestException("Synthetic repository unavailable", HttpStatusCode.ServiceUnavailable, null));
        await using var host = await PortalWebTestHost.CreateAsync(scenario.Configure);
        using var response = await host.Client.GetAsync(route);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Null(response.Headers.Location);
        if (route == "/Voice")
            Assert.Contains("Voice data could not be retrieved", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task ThrownMissingProfilePreserves404()
    {
        var scenario = new VoiceScenario();
        scenario.Repository.Setup(r => r.Voice.V1.GetProfile(VoiceScenario.IdentityId, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new MX.Api.Client.ApiHttpRequestException("Synthetic missing profile", HttpStatusCode.NotFound, null));
        await using var host = await PortalWebTestHost.CreateAsync(scenario.Configure);
        host.Client.DefaultRequestHeaders.Add(TestAuthenticationDefaults.HeaderName, TestPrincipalProfiles.HeadAdmin);
        using var response = await host.Client.GetAsync($"/Voice/Profile/{VoiceScenario.IdentityId}");
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Null(response.Headers.Location);
    }

    [Theory]
    [InlineData(VoiceSnapshotState.Unknown, true)]
    [InlineData(VoiceSnapshotState.Unknown, false)]
    [InlineData(VoiceSnapshotState.Offline, false)]
    public async Task ObservationStateAndElevatedDiagnosticsAreNotHidden(VoiceSnapshotState state, bool hasObservation)
    {
        var scenario = new VoiceScenario(state, hasObservation);
        await using var host = await PortalWebTestHost.CreateAsync(scenario.Configure);
        host.Client.DefaultRequestHeaders.Add(TestAuthenticationDefaults.HeaderName, TestPrincipalProfiles.HeadAdmin);
        using var response = await host.Client.GetAsync("/Voice/Admin");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var html = await response.Content.ReadAsStringAsync();
        if (state != VoiceSnapshotState.Unknown || hasObservation)
            Assert.Contains($"<strong>{state}</strong>", html);
        Assert.Contains("Last query attempt", html);
        if (state == VoiceSnapshotState.Unknown && !hasObservation)
            Assert.Contains("No TeamSpeak observation is available yet", html);
        else
            Assert.DoesNotContain("No TeamSpeak observation is available yet", html);
        if (hasObservation)
            Assert.Contains("Sample Fraser", html);
        else
        {
            if (state == VoiceSnapshotState.Offline)
                Assert.Contains("No complete observation recorded", html);
            Assert.DoesNotContain("Last observed channels and members are shown below", html);
        }
    }

    [Theory]
    [InlineData("abc")]
    [InlineData("2147483648")]
    [InlineData("-1")]
    [InlineData("2147483647")]
    public async Task InvalidSessionOffsetsAreRejectedWithoutRepositoryReads(string skip)
    {
        var scenario = new VoiceScenario();
        await using var host = await PortalWebTestHost.CreateAsync(scenario.Configure);
        host.Client.DefaultRequestHeaders.Add(TestAuthenticationDefaults.HeaderName, TestPrincipalProfiles.HeadAdmin);
        using var response = await host.Client.GetAsync($"/Voice/Profile/{VoiceScenario.IdentityId}?skip={skip}");
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        scenario.Repository.Verify(r => r.Voice.V1.GetProfile(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Theory]
    [InlineData(TestPrincipalProfiles.HeadAdmin, true)]
    [InlineData(TestPrincipalProfiles.HeadAdminCod5, true)]
    [InlineData(TestPrincipalProfiles.SeniorAdmin, true)]
    [InlineData(TestPrincipalProfiles.GameAdmin, false)]
    [InlineData(null, false)]
    public async Task ProfileAndElevatedTreeRequireElevatedAudience(string? role, bool allowed)
    {
        var scenario = new VoiceScenario();
        await using var host = await PortalWebTestHost.CreateAsync(scenario.Configure);
        if (role is not null)
            host.Client.DefaultRequestHeaders.Add(TestAuthenticationDefaults.HeaderName, role);
        using var tree = await host.Client.GetAsync("/Voice/Admin");
        using var profile = await host.Client.GetAsync($"/Voice/Profile/{VoiceScenario.IdentityId}?skip=20");
        using var listing = await host.Client.GetAsync("/Voice/Clients");
        if (allowed)
        {
            Assert.Equal(HttpStatusCode.OK, tree.StatusCode);
            Assert.Equal(HttpStatusCode.OK, profile.StatusCode);
            Assert.Equal(HttpStatusCode.OK, listing.StatusCode);
            Assert.Contains("Elevated-only topic", await tree.Content.ReadAsStringAsync());
            Assert.Contains("Not observed closed", await profile.Content.ReadAsStringAsync());
            scenario.Repository.Verify(r => r.Voice.V1.GetSessions(VoiceScenario.IdentityId, null, null, 20, 20, It.IsAny<CancellationToken>()), Times.Once);
        }
        else
        {
            Assert.NotEqual(HttpStatusCode.OK, tree.StatusCode);
            Assert.NotEqual(HttpStatusCode.OK, profile.StatusCode);
            Assert.NotEqual(HttpStatusCode.OK, listing.StatusCode);
            using var data = await host.Client.PostAsync("/Voice/GetProfilesAjax", new StringContent("{}"));
            Assert.NotEqual(HttpStatusCode.OK, data.StatusCode);
            scenario.Repository.Verify(r => r.Voice.V1.GetProfiles(It.IsAny<string?>(), It.IsAny<int>(), It.IsAny<int>(),
                It.IsAny<VoiceProfilesOrder>(), It.IsAny<CancellationToken>()), Times.Never);
            scenario.Repository.Verify(r => r.Voice.V1.GetSnapshot(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
            scenario.Repository.Verify(r => r.Voice.V1.GetProfile(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
        }
    }

    [Theory]
    [InlineData(/*lang=json,strict*/ "{\"start\":\"abc\"}")]
    [InlineData("not json")]
    [InlineData(null)]
    public async Task ClientListingRejectsInvalidInput(string? body)
    {
        var scenario = new VoiceScenario();
        await using var host = await PortalWebTestHost.CreateAsync(scenario.Configure);
        host.Client.DefaultRequestHeaders.Add(TestAuthenticationDefaults.HeaderName, TestPrincipalProfiles.SeniorAdmin);
        using var page = await host.Client.GetAsync("/Voice/Clients");
        var token = System.Text.RegularExpressions.Regex.Match(await page.Content.ReadAsStringAsync(),
            "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value;
        using var request = new HttpRequestMessage(HttpMethod.Post, "/Voice/GetProfilesAjax")
        {
            // A null body stands for a search longer than the repository accepts.
            Content = new StringContent(body ?? $"{{\"length\":10,\"search\":{{\"value\":\"{new string('a', 129)}\"}}}}")
        };
        request.Headers.Add("RequestVerificationToken", token);
        request.Headers.Add("Cookie", string.Join("; ", page.Headers.GetValues("Set-Cookie").Select(value => value.Split(';', 2)[0])));

        using var response = await host.Client.SendAsync(request);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("Invalid request data", await response.Content.ReadAsStringAsync());
    }
}
