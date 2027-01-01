using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Moq;
using MX.Api.Abstractions;
using Newtonsoft.Json;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using XtremeIdiots.Portal.Repository.Abstractions.Constants.V1;
using XtremeIdiots.Portal.Repository.Abstractions.Models.V1.Configurations;
using XtremeIdiots.Portal.Repository.Abstractions.Models.V1.GameServers;
using XtremeIdiots.Portal.Web.Controllers;
using XtremeIdiots.Portal.Web.IntegrationTests.Authentication;
using XtremeIdiots.Portal.Web.IntegrationTests.Hosting;
using XtremeIdiots.Portal.Web.IntegrationTests.Workflows.ServerAdmin;

namespace XtremeIdiots.Portal.Web.IntegrationTests.Workflows.GameServers;

[Trait("Category", "HttpIntegration")]
public sealed partial class TeamSpeakQuerySettingsHttpTests
{
    private const string Fingerprint = "SHA256:AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";
    private const string SavedPassword = "synthetic-saved-query-password";

    [Theory]
    [InlineData(TestPrincipalProfiles.SeniorAdmin, true)]
    [InlineData(TestPrincipalProfiles.HeadAdminTeamSpeak, false)]
    public async Task Edit_ShowsQuerySectionOnlyToSeniorAndNeverReturnsSavedPassword(string profile, bool allowed)
    {
        var scenario = Scenario();
        await using var host = await PortalWebTestHost.CreateAsync(scenario.ConfigureServices);
        Authenticate(host, profile);

        using var response = await host.Client.GetAsync($"/GameServers/Edit/{scenario.GameServerId}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var html = await response.Content.ReadAsStringAsync();
        Assert.Equal(allowed, html.Contains("teamspeak-query-form", StringComparison.Ordinal));
        Assert.DoesNotContain(SavedPassword, html, StringComparison.Ordinal);
        Assert.DoesNotContain("vpn-protection-tab", html, StringComparison.Ordinal);
        if (allowed)
            Assert.Contains("Leave blank to keep it.", html, StringComparison.Ordinal);
        else
            scenario.RepositoryClient.Verify(client => client.GameServerConfigurations.V1.GetConfiguration(
                It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
        scenario.RepositoryClient.Verify(client => client.GameServerConfigurations.V1.GetConfigurations(
            It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Theory]
    [InlineData("", SavedPassword, true)]
    [InlineData("synthetic-replacement-password", "synthetic-replacement-password", true)]
    [InlineData("synthetic-initial-password", "synthetic-initial-password", false)]
    public async Task Save_UsesExactNamespaceAndPreservesOrReplacesPassword(string password, string expected, bool configured)
    {
        var scenario = Scenario();
        if (!configured)
            SetQueryConfiguration(scenario, null);
        UpsertConfigurationDto? written = null;
        scenario.RepositoryClient.Setup(client => client.GameServerConfigurations.V1.UpsertConfiguration(
                scenario.GameServerId, "teamspeak-query", It.IsAny<UpsertConfigurationDto>(), It.IsAny<CancellationToken>()))
            .Callback<Guid, string, UpsertConfigurationDto, CancellationToken>((_, _, dto, _) => written = dto)
            .ReturnsAsync(new ApiResult(HttpStatusCode.OK));
        await using var host = await PortalWebTestHost.CreateAsync(scenario.ConfigureServices);
        Authenticate(host);

        using var response = await Post(host, $"/GameServers/SaveTeamSpeakQuery/{scenario.GameServerId}", Fields(password));

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal($"/GameServers/Edit/{scenario.GameServerId}", response.Headers.Location?.ToString());
        Assert.NotNull(written);
        using var json = JsonDocument.Parse(written.Configuration);
        Assert.Equal(expected, json.RootElement.GetProperty("password").GetString());
        Assert.Equal(1, json.RootElement.GetProperty("schemaVersion").GetInt32());
        Assert.Equal(10022, json.RootElement.GetProperty("port").GetInt32());
        Assert.Equal(9987, json.RootElement.GetProperty("voicePort").GetInt32());
        scenario.RepositoryClient.Verify(client => client.GameServers.V1.UpdateGameServer(
            It.IsAny<EditGameServerDto>(), It.IsAny<CancellationToken>()), Times.Never);
        scenario.RepositoryClient.Verify(client => client.GameServerConfigurations.V1.GetConfigurations(
            It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Theory]
    [InlineData(TestPrincipalProfiles.HeadAdminTeamSpeak)]
    [InlineData(TestPrincipalProfiles.HeadAdmin)]
    [InlineData(TestPrincipalProfiles.GameServerWriterWithoutRcon)]
    public async Task Save_RejectsNonSeniorBeforeReadingOrWritingCredentials(string profile)
    {
        var scenario = Scenario();
        await using var host = await PortalWebTestHost.CreateAsync(scenario.ConfigureServices);
        Authenticate(host, profile);

        using var response = await Post(host, $"/GameServers/SaveTeamSpeakQuery/{scenario.GameServerId}", Fields("synthetic-password"));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        scenario.RepositoryClient.Verify(client => client.GameServers.V1.GetGameServer(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
        VerifyNoUpsert(scenario);
    }

    [Fact]
    public async Task Save_RequiresAntiforgeryAndRejectsGameServers()
    {
        var scenario = Scenario(GameType.CallOfDuty4);
        await using var host = await PortalWebTestHost.CreateAsync(scenario.ConfigureServices);
        Authenticate(host);

        using var missingToken = await host.Client.PostAsync(
            $"/GameServers/SaveTeamSpeakQuery/{scenario.GameServerId}", new FormUrlEncodedContent(Fields("synthetic-password")));
        Assert.Equal(HttpStatusCode.Redirect, missingToken.StatusCode);
        Assert.Equal("/Errors/Display/400", missingToken.Headers.Location?.ToString());
        scenario.RepositoryClient.Verify(client => client.GameServers.V1.GetGameServer(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
        using var wrongType = await Post(host, $"/GameServers/SaveTeamSpeakQuery/{scenario.GameServerId}", Fields("synthetic-password"));
        Assert.Equal(HttpStatusCode.BadRequest, wrongType.StatusCode);
        Assert.Contains("require a TeamSpeak3 server", await wrongType.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        VerifyNoUpsert(scenario);
    }

    [Fact]
    public async Task InvalidSubmission_DoesNotEchoSubmittedOrStoredPasswords()
    {
        var scenario = Scenario();
        await using var host = await PortalWebTestHost.CreateAsync(scenario.ConfigureServices);
        Authenticate(host);
        var fields = Fields("synthetic-new-secret-on-error");
        fields["TeamSpeakQuery.HostKeyFingerprint"] = "SHA256:not-verified";

        using var response = await Post(host, $"/GameServers/SaveTeamSpeakQuery/{scenario.GameServerId}", fields);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var html = await response.Content.ReadAsStringAsync();
        Assert.Contains("pinned SHA256 SSH host key fingerprint", html, StringComparison.Ordinal);
        Assert.DoesNotContain(SavedPassword, html, StringComparison.Ordinal);
        Assert.DoesNotContain("synthetic-new-secret-on-error", html, StringComparison.Ordinal);
        VerifyNoUpsert(scenario);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FailedCredentialRequest_DoesNotLogTheExceptionBodyOrClaimSuccess(bool failRead)
    {
        var scenario = Scenario();
        const string password = "synthetic-secret-in-api-error";
        if (failRead)
            scenario.RepositoryClient.Setup(client => client.GameServerConfigurations.V1.GetConfiguration(
                    scenario.GameServerId, "teamspeak-query", It.IsAny<CancellationToken>()))
                .ThrowsAsync(new HttpRequestException(password));
        else
            scenario.RepositoryClient.Setup(client => client.GameServerConfigurations.V1.UpsertConfiguration(
                    scenario.GameServerId, "teamspeak-query", It.IsAny<UpsertConfigurationDto>(), It.IsAny<CancellationToken>()))
                .ThrowsAsync(new HttpRequestException(password));
        var logger = new Mock<ILogger<GameServersController>>();
        await using var host = await PortalWebTestHost.CreateAsync(services =>
        {
            scenario.ConfigureServices(services);
            services.AddSingleton(logger.Object);
        });
        Authenticate(host);

        using var response = await Post(host, $"/GameServers/SaveTeamSpeakQuery/{scenario.GameServerId}", Fields(password));

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/Errors/Display/503", response.Headers.Location?.ToString());
        Assert.DoesNotContain(password, await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        if (failRead)
        {
            using var page = await host.Client.GetAsync($"/GameServers/Edit/{scenario.GameServerId}");
            Assert.Equal(HttpStatusCode.Redirect, page.StatusCode);
            Assert.Equal("/Errors/Display/503", page.Headers.Location?.ToString());
            Assert.DoesNotContain(password, await page.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        }

        Assert.Contains(logger.Invocations, invocation => invocation.Method.Name == "Log");
        foreach (var invocation in logger.Invocations)
            Assert.DoesNotContain(password, string.Join(" ", invocation.Arguments), StringComparison.Ordinal);
    }

    [Fact]
    public async Task InitialConfiguration_RequiresPasswordAndUnavailableReadsNeverBecomeEmptySettings()
    {
        var scenario = Scenario();
        SetQueryConfiguration(scenario, null);
        await using var host = await PortalWebTestHost.CreateAsync(scenario.ConfigureServices);
        Authenticate(host);
        using var initial = await Post(host, $"/GameServers/SaveTeamSpeakQuery/{scenario.GameServerId}", Fields(""));
        Assert.Equal(HttpStatusCode.OK, initial.StatusCode);
        Assert.Contains("password", await initial.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        scenario.RepositoryClient.Setup(client => client.GameServerConfigurations.V1.GetConfiguration(
                scenario.GameServerId, "teamspeak-query", It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<ConfigurationDto>(HttpStatusCode.ServiceUnavailable));

        using var unavailable = await Post(host, $"/GameServers/SaveTeamSpeakQuery/{scenario.GameServerId}", Fields("synthetic-password"));
        Assert.Equal(HttpStatusCode.Redirect, unavailable.StatusCode);
        Assert.Equal("/Errors/Display/503", unavailable.Headers.Location?.ToString());
        VerifyNoUpsert(scenario);
    }

    [Fact]
    public async Task UnsupportedSavedDocument_IsReadOnlyAndCannotBeOverwritten()
    {
        var scenario = Scenario();
        var saved = JsonConvert.DeserializeObject<ConfigurationDto>(JsonConvert.SerializeObject(new
        {
            Namespace = "teamspeak-query",
            Configuration = /*lang=json,strict*/ """{"schemaVersion":2,"password":"synthetic-saved-query-password"}"""
        }))!;
        SetQueryConfiguration(scenario, saved);
        await using var host = await PortalWebTestHost.CreateAsync(scenario.ConfigureServices);
        Authenticate(host);
        using var page = await host.Client.GetAsync($"/GameServers/Edit/{scenario.GameServerId}");
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        Assert.Contains("They will not be overwritten", await page.Content.ReadAsStringAsync(), StringComparison.Ordinal);

        using var response = await Post(host, $"/GameServers/SaveTeamSpeakQuery/{scenario.GameServerId}", Fields("synthetic-new-password"));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var html = await response.Content.ReadAsStringAsync();
        Assert.Contains("schemaVersion 1 document is required", html, StringComparison.Ordinal);
        Assert.DoesNotContain(SavedPassword, html, StringComparison.Ordinal);
        Assert.DoesNotContain("synthetic-new-password", html, StringComparison.Ordinal);
        VerifyNoUpsert(scenario);
    }

    [Fact]
    public async Task CreateAndEditTeamSpeakMetadata_DoNotRequireGameSettingsOrMutateQueryCredentials()
    {
        var scenario = Scenario();
        CreateGameServerDto? created = null;
        EditGameServerDto? updated = null;
        scenario.RepositoryClient.Setup(client => client.GameServers.V1.CreateGameServer(It.IsAny<CreateGameServerDto>(), It.IsAny<CancellationToken>()))
            .Callback<CreateGameServerDto, CancellationToken>((dto, _) => created = dto)
            .ReturnsAsync(new ApiResult(HttpStatusCode.Created));
        scenario.RepositoryClient.Setup(client => client.GameServers.V1.UpdateGameServer(It.IsAny<EditGameServerDto>(), It.IsAny<CancellationToken>()))
            .Callback<EditGameServerDto, CancellationToken>((dto, _) => updated = dto)
            .ReturnsAsync(new ApiResult(HttpStatusCode.OK));
        await using var host = await PortalWebTestHost.CreateAsync(scenario.ConfigureServices);
        Authenticate(host);
        var fields = new Dictionary<string, string>
        {
            ["Title"] = "Synthetic voice metadata",
            ["GameType"] = nameof(GameType.TeamSpeak3),
            ["Platform"] = nameof(GameServerPlatform.Linux),
            ["Hostname"] = "voice.example.invalid",
            ["QueryPort"] = "10022"
        };

        using var create = await Post(host, "/GameServers/Create", fields);
        Assert.Equal(HttpStatusCode.Redirect, create.StatusCode);
        Assert.NotNull(created);
        Assert.Equal(GameType.TeamSpeak3, created.GameType);
        var editFields = fields.ToDictionary(pair => $"GameServer.{pair.Key}", pair => pair.Value);
        editFields["GameServer.GameServerId"] = scenario.GameServerId.ToString();
        editFields["GameServer.Title"] = "Updated synthetic voice metadata";
        using var edit = await Post(host, "/GameServers/Edit", editFields);
        Assert.Equal(HttpStatusCode.Redirect, edit.StatusCode);
        Assert.NotNull(updated);
        Assert.Equal("Updated synthetic voice metadata", updated.Title);
        Assert.Null(updated.AgentEnabled);
        Assert.Null(updated.RconEnabled);
        Assert.Null(updated.BanFileSyncEnabled);
        Assert.Null(updated.BanFileRootPath);
        Assert.Null(updated.ServerListEnabled);
        Assert.Null(updated.FileTransportEnabled);
        Assert.Null(updated.FileTransportType);
        VerifyNoUpsert(scenario);
        scenario.RepositoryClient.Verify(client => client.GameServerConfigurations.V1.GetConfigurations(
            It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
        scenario.RepositoryClient.Verify(client => client.GameServerConfigurations.V1.GetConfiguration(
            It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    internal static MapControlScenario Scenario(GameType type = GameType.TeamSpeak3)
    {
        var scenario = new MapControlScenario();
        var properties = Newtonsoft.Json.Linq.JObject.FromObject(scenario.GameServer);
        properties[nameof(GameServerDto.GameType)] = type.ToString();
        properties[nameof(GameServerDto.Title)] = "Synthetic voice configuration";
        properties[nameof(GameServerDto.Hostname)] = "voice.example.invalid";
        properties[nameof(GameServerDto.QueryPort)] = 10022;
        var server = properties.ToObject<GameServerDto>()!;
        scenario.RepositoryClient.Setup(client => client.GameServers.V1.GetGameServer(scenario.GameServerId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<GameServerDto>(HttpStatusCode.OK, new ApiResponse<GameServerDto>(server)));
        scenario.RepositoryClient.Setup(client => client.GameServers.V1.GetGameServers(
                It.IsAny<GameType[]?>(), It.IsAny<Guid[]?>(), It.IsAny<GameServerFilter?>(),
                0, It.IsAny<int>(), GameServerOrder.ServerListPosition, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<CollectionModel<GameServerDto>>(HttpStatusCode.OK,
                new ApiResponse<CollectionModel<GameServerDto>>(new CollectionModel<GameServerDto>([server]))));
        var saved = JsonConvert.DeserializeObject<ConfigurationDto>(JsonConvert.SerializeObject(new
        {
            Namespace = "teamspeak-query",
            Configuration = JsonConvert.SerializeObject(new
            {
                schemaVersion = 1,
                hostname = "voice.example.invalid",
                port = 10022,
                virtualServerId = 1,
                username = "readonly-query",
                password = SavedPassword,
                hostKeyFingerprint = Fingerprint,
                publicHostname = "voice.example.invalid",
                voicePort = 9987
            })
        }))!;
        SetQueryConfiguration(scenario, saved);
        scenario.RepositoryClient.Setup(client => client.GameServerConfigurations.V1.GetConfigurations(
                It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new HttpRequestException("Synthetic unrelated FTP/SFTP credential is unreadable."));
        return scenario;
    }

    internal static void SetQueryConfiguration(MapControlScenario scenario, ConfigurationDto? configuration)
        => scenario.RepositoryClient.Setup(client => client.GameServerConfigurations.V1.GetConfiguration(
                scenario.GameServerId, "teamspeak-query", It.IsAny<CancellationToken>()))
            .ReturnsAsync(configuration is null
                ? new ApiResult<ConfigurationDto>(HttpStatusCode.NotFound)
                : new ApiResult<ConfigurationDto>(HttpStatusCode.OK, new ApiResponse<ConfigurationDto>(configuration)));

    private static void Authenticate(PortalWebTestHost host, string profile = TestPrincipalProfiles.SeniorAdmin)
        => host.Client.DefaultRequestHeaders.Add(TestAuthenticationDefaults.HeaderName, profile);

    private static Dictionary<string, string> Fields(string password) => new()
    {
        ["TeamSpeakQuery.Hostname"] = "voice.example.invalid",
        ["TeamSpeakQuery.Port"] = "10022",
        ["TeamSpeakQuery.VirtualServerId"] = "1",
        ["TeamSpeakQuery.Username"] = "readonly-query",
        ["TeamSpeakQuery.Password"] = password,
        ["TeamSpeakQuery.HostKeyFingerprint"] = Fingerprint,
        ["TeamSpeakQuery.PublicHostname"] = "voice.example.invalid",
        ["TeamSpeakQuery.VoicePort"] = "9987"
    };

    private async static Task<HttpResponseMessage> Post(PortalWebTestHost host, string path, Dictionary<string, string> fields)
    {
        using var page = await host.Client.GetAsync("/GameServers/Create");
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        fields["__RequestVerificationToken"] = AntiforgeryToken().Match(await page.Content.ReadAsStringAsync()).Groups[1].Value;
        Assert.NotEmpty(fields["__RequestVerificationToken"]);
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = new FormUrlEncodedContent(fields) };
        request.Headers.Add("Cookie", string.Join("; ", page.Headers.GetValues("Set-Cookie").Select(value => value.Split(';', 2)[0])));
        return await host.Client.SendAsync(request);
    }

    private static void VerifyNoUpsert(MapControlScenario scenario)
        => scenario.RepositoryClient.Verify(client => client.GameServerConfigurations.V1.UpsertConfiguration(
            It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<UpsertConfigurationDto>(), It.IsAny<CancellationToken>()), Times.Never);

    [GeneratedRegex("name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"", RegexOptions.CultureInvariant)]
    private static partial Regex AntiforgeryToken();
}
