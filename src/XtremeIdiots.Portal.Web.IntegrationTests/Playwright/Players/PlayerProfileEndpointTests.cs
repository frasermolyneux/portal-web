using Moq;
using MX.Api.Abstractions;
using Newtonsoft.Json;
using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using XtremeIdiots.Portal.Repository.Abstractions.Constants.V1;
using XtremeIdiots.Portal.Repository.Abstractions.Models.V1;
using XtremeIdiots.Portal.Repository.Abstractions.Models.V1.ChatMessages;
using XtremeIdiots.Portal.Repository.Abstractions.Models.V1.GameServers;
using XtremeIdiots.Portal.Repository.Abstractions.Models.V1.Players;
using XtremeIdiots.Portal.Repository.Abstractions.Models.V1.Tags;
using XtremeIdiots.Portal.Web.IntegrationTests.Authentication;
using XtremeIdiots.Portal.Web.IntegrationTests.Hosting;

namespace XtremeIdiots.Portal.Web.IntegrationTests.Playwright.Players;

[Trait("Category", "HttpIntegration")]
public sealed partial class PlayerProfileEndpointTests
{
    [Theory]
    [InlineData("Details", GameType.CallOfDuty4, HttpStatusCode.OK, null)]
    [InlineData("GetIpHistory", GameType.CallOfDuty4, HttpStatusCode.OK, null)]
    [InlineData("Details", GameType.CallOfDuty2, HttpStatusCode.Redirect, "/Errors/Display/401")]
    [InlineData("GetIpHistory", GameType.CallOfDuty2, HttpStatusCode.Redirect, "/Errors/Display/401")]
    public async Task ProfileAndHistoryRespectPlayerGameScope(string action, GameType game, HttpStatusCode status, string? location)
    {
        var player = new PlayerDtoBuilder { GameType = game }.Build();
        var scenario = new PlayersDetailsScenario(player);
        await using var host = await PortalWebTestHost.CreateAsync(scenario.ConfigureServices);
        host.Client.DefaultRequestHeaders.Add(TestAuthenticationDefaults.HeaderName, TestPrincipalProfiles.Moderator);

        using var response = await host.Client.GetAsync($"/Players/{action}/{player.PlayerId}");

        Assert.Equal(status, response.StatusCode);
        if (location is not null)
            Assert.Contains(location, response.Headers.Location?.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Details", HttpStatusCode.NotFound, "/Errors/Display/404")]
    [InlineData("GetIpHistory", HttpStatusCode.NotFound, "/Errors/Display/404")]
    [InlineData("Details", HttpStatusCode.InternalServerError, "/Errors/Display/500")]
    [InlineData("GetIpHistory", HttpStatusCode.InternalServerError, "/Errors/Display/500")]
    public async Task ProfileAndHistoryHandleMissingOrFailedRepositoryResponse(string action, HttpStatusCode repositoryStatus, string location)
    {
        var player = new PlayerDtoBuilder().Build();
        var scenario = new PlayersDetailsScenario(player);
        scenario.RepositoryClient.Setup(x => x.Players.V1.GetPlayer(player.PlayerId, It.IsAny<PlayerEntityOptions>()))
            .ReturnsAsync(new ApiResult<PlayerDto>(repositoryStatus));
        await using var host = await PortalWebTestHost.CreateAsync(scenario.ConfigureServices);
        host.Client.DefaultRequestHeaders.Add(TestAuthenticationDefaults.HeaderName, TestPrincipalProfiles.SeniorAdmin);

        using var response = await host.Client.GetAsync($"/Players/{action}/{player.PlayerId}");

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Contains(location, response.Headers.Location?.ToString(), StringComparison.Ordinal);
        scenario.GeoLocationClient.Verify(x => x.GeoLookup.V1_1.GetIpIntelligence(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task PlayerChatRequiresAntiforgeryBeforeReadingPlayer()
    {
        var player = new PlayerDtoBuilder().Build();
        var scenario = new PlayersDetailsScenario(player);
        await using var host = await PortalWebTestHost.CreateAsync(scenario.ConfigureServices);
        host.Client.DefaultRequestHeaders.Add(TestAuthenticationDefaults.HeaderName, TestPrincipalProfiles.Moderator);

        using var response = await host.Client.PostAsync($"/ServerAdmin/GetPlayerChatLog/{player.PlayerId}", Json("{}"));

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Contains("/Errors/Display/400", response.Headers.Location?.ToString(), StringComparison.Ordinal);
        scenario.RepositoryClient.Verify(x => x.Players.V1.GetPlayer(It.IsAny<Guid>(), It.IsAny<PlayerEntityOptions>()), Times.Never);
    }

    [Theory]
    [InlineData(TestPrincipalProfiles.PlayerReaderWithoutChat, GameType.CallOfDuty4)]
    [InlineData(TestPrincipalProfiles.Moderator, GameType.CallOfDuty2)]
    public async Task PlayerChatRequiresIndependentGameScopedChatPermission(string profile, GameType chatGame)
    {
        var profilePlayer = new PlayerDtoBuilder { GameType = GameType.CallOfDuty4 }.Build();
        var chatPlayer = new PlayerDtoBuilder { GameType = chatGame }.Build();
        var scenario = new PlayersDetailsScenario(profilePlayer);
        scenario.RepositoryClient.Setup(x => x.Players.V1.GetPlayer(chatPlayer.PlayerId, PlayerEntityOptions.None))
            .ReturnsAsync(new ApiResult<PlayerDto>(HttpStatusCode.OK, new ApiResponse<PlayerDto>(chatPlayer)));
        await using var host = await PortalWebTestHost.CreateAsync(scenario.ConfigureServices);
        host.Client.DefaultRequestHeaders.Add(TestAuthenticationDefaults.HeaderName, profile);
        using var page = await host.Client.GetAsync($"/Players/Details/{profilePlayer.PlayerId}");
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        var token = Token().Match(await page.Content.ReadAsStringAsync());
        Assert.True(token.Success);
        var cookies = string.Join("; ", page.Headers.GetValues("Set-Cookie").Select(value => value.Split(';', 2)[0]));
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/ServerAdmin/GetPlayerChatLog/{chatPlayer.PlayerId}");
        request.Headers.Add("Cookie", cookies);
        request.Headers.Add("RequestVerificationToken", token.Groups[1].Value);
        request.Content = Json("""{"draw":1,"start":0,"length":10,"columns":[],"order":[],"search":{"value":""}}""");

        using var response = await host.Client.SendAsync(request);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Contains("/Errors/Display/401", response.Headers.Location?.ToString(), StringComparison.Ordinal);
        scenario.RepositoryClient.Verify(x => x.ChatMessages.V1.GetChatMessagesPage(
            It.IsAny<GameType?>(), It.IsAny<Guid?>(), It.IsAny<Guid?>(), It.IsAny<string?>(), It.IsAny<int>(),
            It.IsAny<int>(), It.IsAny<ChatMessageOrder?>(), It.IsAny<bool?>(), It.IsAny<DateTime?>(),
            It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task PlayerChatForwardsPlayerGameFilterAndPaginationToRepository()
    {
        var player = new PlayerDtoBuilder().Build();
        var scenario = new PlayersDetailsScenario(player);
        scenario.RepositoryClient.Setup(x => x.ChatMessages.V1.GetChatMessagesPage(
                player.GameType, null, player.PlayerId, "hello", 10, 10, ChatMessageOrder.TimestampDesc,
                true, null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<HistoryPageDto<ChatMessageDto>>(HttpStatusCode.OK,
                new ApiResponse<HistoryPageDto<ChatMessageDto>>(new HistoryPageDto<ChatMessageDto>([], true))));
        await using var host = await PortalWebTestHost.CreateAsync(scenario.ConfigureServices);
        host.Client.DefaultRequestHeaders.Add(TestAuthenticationDefaults.HeaderName, TestPrincipalProfiles.Moderator);
        using var page = await host.Client.GetAsync($"/Players/Details/{player.PlayerId}");
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        var token = Token().Match(await page.Content.ReadAsStringAsync());
        Assert.True(token.Success);
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/ServerAdmin/GetPlayerChatLog/{player.PlayerId}?lockedOnly=true");
        request.Headers.Add("Cookie", string.Join("; ", page.Headers.GetValues("Set-Cookie").Select(value => value.Split(';', 2)[0])));
        request.Headers.Add("RequestVerificationToken", token.Groups[1].Value);
        request.Content = Json("""{"draw":3,"start":10,"length":10,"columns":[],"order":[],"search":{"value":"hello"}}""");

        using var response = await host.Client.SendAsync(request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        Assert.Contains("\"hasMore\":true", body, StringComparison.Ordinal);
        scenario.RepositoryClient.Verify(x => x.ChatMessages.V1.GetChatMessagesPage(
            player.GameType, null, player.PlayerId, "hello", 10, 10, ChatMessageOrder.TimestampDesc,
            true, null, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.InternalServerError)]
    public async Task PlayerChatRejectsMissingOrFailedPlayerLookup(HttpStatusCode repositoryStatus)
    {
        var player = new PlayerDtoBuilder().Build();
        var missingId = Guid.NewGuid();
        var scenario = new PlayersDetailsScenario(player);
        scenario.RepositoryClient.Setup(x => x.Players.V1.GetPlayer(missingId, PlayerEntityOptions.None))
            .ReturnsAsync(new ApiResult<PlayerDto>(repositoryStatus));
        await using var host = await PortalWebTestHost.CreateAsync(scenario.ConfigureServices);
        host.Client.DefaultRequestHeaders.Add(TestAuthenticationDefaults.HeaderName, TestPrincipalProfiles.Moderator);
        using var page = await host.Client.GetAsync($"/Players/Details/{player.PlayerId}");
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        var token = Token().Match(await page.Content.ReadAsStringAsync());
        Assert.True(token.Success);
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/ServerAdmin/GetPlayerChatLog/{missingId}");
        request.Headers.Add("Cookie", string.Join("; ", page.Headers.GetValues("Set-Cookie").Select(value => value.Split(';', 2)[0])));
        request.Headers.Add("RequestVerificationToken", token.Groups[1].Value);
        request.Content = Json("{}");

        using var response = await host.Client.SendAsync(request);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Contains("/Errors/Display/404", response.Headers.Location?.ToString(), StringComparison.Ordinal);
        scenario.RepositoryClient.Verify(x => x.ChatMessages.V1.GetChatMessagesPage(
            It.IsAny<GameType?>(), It.IsAny<Guid?>(), It.IsAny<Guid?>(), It.IsAny<string?>(), It.IsAny<int>(),
            It.IsAny<int>(), It.IsAny<ChatMessageOrder?>(), It.IsAny<bool?>(), It.IsAny<DateTime?>(),
            It.IsAny<CancellationToken>()), Times.Never);
    }

    [Theory]
    [InlineData(GameType.CallOfDuty4, HttpStatusCode.OK, null)]
    [InlineData(GameType.CallOfDuty2, HttpStatusCode.Redirect, "/Errors/Display/401")]
    public async Task ServerChatAndPermalinkEnforceResolvedGameScope(GameType game, HttpStatusCode expected, string? location)
    {
        var id = Guid.NewGuid();
        var messageId = Guid.NewGuid();
        var server = JsonConvert.DeserializeObject<GameServerDto>(JsonConvert.SerializeObject(new
        {
            gameServerId = id,
            gameType = game,
            title = "Test server",
            hostname = "127.0.0.1"
        }))!;
        var message = JsonConvert.DeserializeObject<ChatMessageDto>(JsonConvert.SerializeObject(new
        {
            chatMessageId = messageId,
            username = "Test player",
            message = "Test message",
            gameServer = server
        }))!;
        var scenario = new PlayersDetailsScenario(new PlayerDtoBuilder().Build());
        scenario.RepositoryClient.Setup(x => x.GameServers.V1.GetGameServer(id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<GameServerDto>(HttpStatusCode.OK, new ApiResponse<GameServerDto>(server)));
        scenario.RepositoryClient.Setup(x => x.ChatMessages.V1.GetChatMessage(messageId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<ChatMessageDto>(HttpStatusCode.OK, new ApiResponse<ChatMessageDto>(message)));
        await using var host = await PortalWebTestHost.CreateAsync(scenario.ConfigureServices);
        host.Client.DefaultRequestHeaders.Add(TestAuthenticationDefaults.HeaderName, TestPrincipalProfiles.Moderator);

        foreach (var url in new[] { $"/ServerAdmin/ServerChatLog/{id}", $"/ServerAdmin/ChatLogPermaLink/{messageId}" })
        {
            using var response = await host.Client.GetAsync(url);
            Assert.Equal(expected, response.StatusCode);
            if (location is not null)
                Assert.Contains(location, response.Headers.Location?.ToString(), StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task ChatPermalinkRejectsMessageWithoutResolvedServer()
    {
        var messageId = Guid.NewGuid();
        var message = JsonConvert.DeserializeObject<ChatMessageDto>(JsonConvert.SerializeObject(new { chatMessageId = messageId }))!;
        var scenario = new PlayersDetailsScenario(new PlayerDtoBuilder().Build());
        scenario.RepositoryClient.Setup(x => x.ChatMessages.V1.GetChatMessage(messageId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<ChatMessageDto>(HttpStatusCode.OK, new ApiResponse<ChatMessageDto>(message)));
        await using var host = await PortalWebTestHost.CreateAsync(scenario.ConfigureServices);
        host.Client.DefaultRequestHeaders.Add(TestAuthenticationDefaults.HeaderName, TestPrincipalProfiles.SeniorAdmin);

        using var response = await host.Client.GetAsync($"/ServerAdmin/ChatLogPermaLink/{messageId}");

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Contains("/Errors/Display/404", response.Headers.Location?.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(GameType.CallOfDuty4, HttpStatusCode.OK, null)]
    [InlineData(GameType.CallOfDuty2, HttpStatusCode.Redirect, "/Errors/Display/401")]
    public async Task GameChatReadRespectsGameAdminScope(GameType game, HttpStatusCode expected, string? location)
    {
        var scenario = new PlayersDetailsScenario(new PlayerDtoBuilder().Build());
        await using var host = await PortalWebTestHost.CreateAsync(scenario.ConfigureServices);
        host.Client.DefaultRequestHeaders.Add(TestAuthenticationDefaults.HeaderName, TestPrincipalProfiles.GameAdmin);

        using var response = await host.Client.GetAsync($"/ServerAdmin/GameChatLog/{game}");

        Assert.Equal(expected, response.StatusCode);
        if (location is not null)
            Assert.Contains(location, response.Headers.Location?.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ScopedChatPostRejectsOtherGameBeforeQuerying(bool serverChat)
    {
        var player = new PlayerDtoBuilder().Build();
        var serverId = Guid.NewGuid();
        var server = JsonConvert.DeserializeObject<GameServerDto>(JsonConvert.SerializeObject(new
        {
            gameServerId = serverId,
            gameType = GameType.CallOfDuty2
        }))!;
        var scenario = new PlayersDetailsScenario(player);
        scenario.RepositoryClient.Setup(x => x.GameServers.V1.GetGameServer(serverId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<GameServerDto>(HttpStatusCode.OK, new ApiResponse<GameServerDto>(server)));
        await using var host = await PortalWebTestHost.CreateAsync(scenario.ConfigureServices);
        host.Client.DefaultRequestHeaders.Add(TestAuthenticationDefaults.HeaderName, TestPrincipalProfiles.GameAdmin);
        using var page = await host.Client.GetAsync($"/Players/Details/{player.PlayerId}");
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        var token = Token().Match(await page.Content.ReadAsStringAsync());
        Assert.True(token.Success);
        var route = serverChat
            ? $"/ServerAdmin/GetServerChatLogAjax/{serverId}"
            : "/ServerAdmin/GetGameChatLogAjax/CallOfDuty2";
        using var request = new HttpRequestMessage(HttpMethod.Post, route);
        request.Headers.Add("Cookie", string.Join("; ", page.Headers.GetValues("Set-Cookie").Select(value => value.Split(';', 2)[0])));
        request.Headers.Add("RequestVerificationToken", token.Groups[1].Value);
        request.Content = Json("""{"draw":1,"start":0,"length":10,"columns":[],"order":[],"search":{"value":""}}""");

        using var response = await host.Client.SendAsync(request);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Contains("/Errors/Display/401", response.Headers.Location?.ToString(), StringComparison.Ordinal);
        scenario.RepositoryClient.Verify(x => x.ChatMessages.V1.GetChatMessagesPage(
            It.IsAny<GameType?>(), It.IsAny<Guid?>(), It.IsAny<Guid?>(), It.IsAny<string?>(), It.IsAny<int>(),
            It.IsAny<int>(), It.IsAny<ChatMessageOrder?>(), It.IsAny<bool?>(), It.IsAny<DateTime?>(),
            It.IsAny<CancellationToken>()), Times.Never);
    }

    [Theory]
    [InlineData(GameType.CallOfDuty4, true)]
    [InlineData(GameType.CallOfDuty2, false)]
    public async Task ChatLockRespectsMessageGame(GameType game, bool allowed)
    {
        var player = new PlayerDtoBuilder().Build();
        var messageId = Guid.NewGuid();
        var message = JsonConvert.DeserializeObject<ChatMessageDto>(JsonConvert.SerializeObject(new
        {
            chatMessageId = messageId,
            gameServer = new { gameServerId = Guid.NewGuid(), gameType = game }
        }))!;
        var scenario = new PlayersDetailsScenario(player);
        scenario.RepositoryClient.Setup(x => x.ChatMessages.V1.GetChatMessage(messageId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<ChatMessageDto>(HttpStatusCode.OK, new ApiResponse<ChatMessageDto>(message)));
        scenario.RepositoryClient.Setup(x => x.ChatMessages.V1.SetLock(messageId, true, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult(HttpStatusCode.OK));
        await using var host = await PortalWebTestHost.CreateAsync(scenario.ConfigureServices);
        host.Client.DefaultRequestHeaders.Add(TestAuthenticationDefaults.HeaderName, TestPrincipalProfiles.GameAdmin);
        using var page = await host.Client.GetAsync($"/Players/Details/{player.PlayerId}");
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        var token = Token().Match(await page.Content.ReadAsStringAsync());
        Assert.True(token.Success);
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/ServerAdmin/ToggleChatMessageLock/{messageId}");
        request.Headers.Add("Cookie", string.Join("; ", page.Headers.GetValues("Set-Cookie").Select(value => value.Split(';', 2)[0])));
        request.Headers.Add("RequestVerificationToken", token.Groups[1].Value);
        request.Content = Json("{}");

        using var response = await host.Client.SendAsync(request);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Contains(allowed ? "/ServerAdmin/ChatLogPermaLink" : "/Errors/Display/401",
            response.Headers.Location?.ToString(), StringComparison.Ordinal);
        scenario.RepositoryClient.Verify(x => x.ChatMessages.V1.SetLock(messageId, true, It.IsAny<CancellationToken>()),
            allowed ? Times.Once() : Times.Never());
    }

    [Theory]
    [InlineData("ProtectedNames/Add")]
    [InlineData("ProtectedNames/Delete")]
    [InlineData("PlayerTags/Add")]
    [InlineData("PlayerTags/Remove")]
    public async Task PlayerReaderCannotAccessWriteOperationsDirectly(string route)
    {
        var player = new PlayerDtoBuilder().Build();
        var scenario = new PlayersDetailsScenario(player);
        await using var host = await PortalWebTestHost.CreateAsync(scenario.ConfigureServices);
        host.Client.DefaultRequestHeaders.Add(TestAuthenticationDefaults.HeaderName, TestPrincipalProfiles.PlayerReaderWithoutChat);

        using var response = await host.Client.GetAsync($"/{route}/{player.PlayerId}?playerTagId={Guid.NewGuid()}");

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Contains("/Errors/Display/401", response.Headers.Location?.ToString(), StringComparison.Ordinal);
        scenario.RepositoryClient.Verify(x => x.Players.V1.GetPlayer(It.IsAny<Guid>(), It.IsAny<PlayerEntityOptions>()), Times.Never);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PlayerReaderCannotSubmitProtectedNameOrTag(bool protectedName)
    {
        var player = new PlayerDtoBuilder().Build();
        var scenario = new PlayersDetailsScenario(player);
        await using var host = await PortalWebTestHost.CreateAsync(scenario.ConfigureServices);
        host.Client.DefaultRequestHeaders.Add(TestAuthenticationDefaults.HeaderName, TestPrincipalProfiles.PlayerReaderWithoutChat);
        using var page = await host.Client.GetAsync($"/Players/Details/{player.PlayerId}");
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        var token = Token().Match(await page.Content.ReadAsStringAsync());
        Assert.True(token.Success);
        using var request = new HttpRequestMessage(HttpMethod.Post, protectedName ? "/ProtectedNames/Add" : "/PlayerTags/Add");
        request.Headers.Add("Cookie", string.Join("; ", page.Headers.GetValues("Set-Cookie").Select(value => value.Split(';', 2)[0])));
        request.Content = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["PlayerId"] = player.PlayerId.ToString(),
            ["Name"] = "ReservedName",
            ["TagId"] = Guid.NewGuid().ToString(),
            ["__RequestVerificationToken"] = token.Groups[1].Value
        });

        using var response = await host.Client.SendAsync(request);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Contains("/Errors/Display/401", response.Headers.Location?.ToString(), StringComparison.Ordinal);
        scenario.RepositoryClient.Verify(x => x.Players.V1.CreateProtectedName(It.IsAny<CreateProtectedNameDto>()), Times.Never);
        scenario.RepositoryClient.Verify(x => x.Players.V1.AddPlayerTag(player.PlayerId, It.IsAny<PlayerTagDto>()), Times.Never);
    }

    private static StringContent Json([StringSyntax(StringSyntaxAttribute.Json)] string body) => new(body, Encoding.UTF8, "application/json");

    [GeneratedRegex("name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"", RegexOptions.CultureInvariant)]
    private static partial Regex Token();
}
