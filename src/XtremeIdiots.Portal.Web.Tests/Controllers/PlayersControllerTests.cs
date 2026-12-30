using Microsoft.ApplicationInsights;
using Microsoft.ApplicationInsights.Extensibility;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Moq;
using MX.Api.Abstractions;
using MX.GeoLocation.Api.Client.V1;
using MX.Observability.ApplicationInsights.Auditing;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System.Net;
using System.Security.Claims;
using XtremeIdiots.Portal.Repository.Abstractions.Constants.V1;
using XtremeIdiots.Portal.Repository.Abstractions.Models.V1.ConnectedPlayers;
using XtremeIdiots.Portal.Repository.Abstractions.Models.V1.Players;
using XtremeIdiots.Portal.Repository.Abstractions.Models.V1.Tags;
using XtremeIdiots.Portal.Repository.Abstractions.Models.V1.UserProfiles;
using XtremeIdiots.Portal.Repository.Api.Client.V1;
using XtremeIdiots.Portal.Web.Auth.Constants;
using XtremeIdiots.Portal.Web.Controllers;
using XtremeIdiots.Portal.Web.Extensions;
using XtremeIdiots.Portal.Web.Services;
using XtremeIdiots.Portal.Web.ViewModels;

namespace XtremeIdiots.Portal.Web.Tests.Controllers;

public class PlayersControllerTests
{
    private readonly Mock<IAuthorizationService> mockAuthorizationService = new();
    private readonly Mock<IIpIntelligenceService> mockIpIntelligenceService = new();
    private readonly Mock<IRepositoryApiClient> mockRepositoryApiClient = new();
    private readonly TelemetryClient telemetryClient = new(new TelemetryConfiguration());
    private readonly Mock<ILogger<PlayersController>> mockLogger = new();
    private readonly Mock<IConfiguration> mockConfiguration = new();
    private readonly IAuditLogger auditLogger = new Mock<IAuditLogger>().Object;

    public PlayersControllerTests()
    {
        mockAuthorizationService
            .Setup(x => x.AuthorizeAsync(
                It.IsAny<ClaimsPrincipal>(),
                It.IsAny<object>(),
                It.IsAny<string>()))
            .ReturnsAsync(AuthorizationResult.Success());
        mockAuthorizationService.Setup(x => x.AuthorizeAsync(
            It.IsAny<ClaimsPrincipal>(), null, AuthPolicies.Users_Read)).ReturnsAsync(AuthorizationResult.Failed());
    }

    private PlayersController CreateSut(ClaimsPrincipal? user = null)
    {
        var controller = new PlayersController(
            mockAuthorizationService.Object,
            mockIpIntelligenceService.Object,
            mockRepositoryApiClient.Object,
            telemetryClient,
            mockLogger.Object,
            mockConfiguration.Object,
            auditLogger);

        var httpContext = new DefaultHttpContext
        {
            User = user ?? new ClaimsPrincipal(new ClaimsIdentity("TestAuth"))
        };
        controller.ControllerContext = new ControllerContext { HttpContext = httpContext };

        return controller;
    }

    [Fact]
    public void Constructor_WithValidDependencies_DoesNotThrow()
    {
        // Act
        var sut = CreateSut();

        // Assert
        Assert.NotNull(sut);
    }

    [Fact]
    public async Task DetailsRendersCorePlayerWithoutCallingOptionalIntelligence()
    {
        var player = SetupPlayer();

        var result = Assert.IsType<ViewResult>(await CreateSut().Details(player.PlayerId));
        var model = Assert.IsType<PlayerDetailsViewModel>(result.Model);

        Assert.Same(player, model.Player);
        Assert.Null(model.Intelligence);
        Assert.Empty(model.EnrichedIpAddresses);
        Assert.Empty(model.EnrichedRelatedPlayers);
        mockRepositoryApiClient.Verify(x => x.Players.V1.GetPlayer(player.PlayerId,
            PlayerEntityOptions.Aliases | PlayerEntityOptions.IpAddresses | PlayerEntityOptions.AdminActions |
            PlayerEntityOptions.RelatedPlayers | PlayerEntityOptions.ProtectedNames | PlayerEntityOptions.Tags | PlayerEntityOptions.Counts), Times.Once);
        mockIpIntelligenceService.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task DetailsMapsRelatedPlayersAndTheirSharedIpContext()
    {
        var id = Guid.NewGuid();
        var relatedId = Guid.NewGuid();
        var player = JsonConvert.DeserializeObject<PlayerDto>(JsonConvert.SerializeObject(new
        {
            playerId = id,
            gameType = "CallOfDuty4",
            relatedPlayers = new object?[]
            {
                null,
                new { playerId = relatedId, username = "Neighbour", gameType = "CallOfDuty2",
                    ipAddress = "198.51.100.1", linkingIpAddress = "203.0.113.1", isCurrentIp = true,
                    sharedIpCount = 3, hasActiveBan = true, adminActionCount = 2,
                    linkingIpLastUsedByPlayer = "2026-01-01T00:00:00Z", linkingIpLastUsedByRelated = "2026-01-02T00:00:00Z" }
            }
        }))!;
        mockRepositoryApiClient.Setup(x => x.Players.V1.GetPlayer(id, It.IsAny<PlayerEntityOptions>()))
            .ReturnsAsync(new ApiResult<PlayerDto>(HttpStatusCode.OK, new ApiResponse<PlayerDto>(player)));

        var result = Assert.IsType<ViewResult>(await CreateSut().Details(id));
        var related = Assert.Single(Assert.IsType<PlayerDetailsViewModel>(result.Model).EnrichedRelatedPlayers);
        Assert.Equal(relatedId, related.PlayerId);
        Assert.Equal("Neighbour", related.Username);
        Assert.Equal(GameType.CallOfDuty2, related.GameType);
        Assert.Equal("198.51.100.1", related.IpAddress);
        Assert.Equal("203.0.113.1", related.LinkingIpAddress);
        Assert.True(related.IsCurrentIp);
        Assert.Equal(3, related.SharedIpCount);
        Assert.True(related.HasActiveBan);
        Assert.Equal(2, related.AdminActionCount);
        Assert.Equal(new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc), related.LinkingIpLastUsedByPlayer);
        Assert.Equal(new DateTime(2026, 1, 2, 0, 0, 0, DateTimeKind.Utc), related.LinkingIpLastUsedByRelated);
    }

    [Fact]
    public async Task DetailsDoesNotLoadConnectedProfilesWithoutUserReadAccess()
    {
        var player = SetupPlayer();
        var result = Assert.IsType<ViewResult>(await CreateSut().Details(player.PlayerId));
        Assert.Null(Assert.IsType<PlayerDetailsViewModel>(result.Model).ConnectedForumProfiles);
        mockRepositoryApiClient.Verify(x => x.ConnectedPlayers.V1.GetConnectedPlayers(
            It.IsAny<Guid?>(), It.IsAny<Guid?>(), It.IsAny<GameType?>(), It.IsAny<bool?>(),
            It.IsAny<int>(), It.IsAny<int>(), It.IsAny<string?>(), It.IsAny<ConnectedPlayersOrder?>(),
            It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task DetailsDoesNotLoadConnectedProfilesWhenPlayerAccessIsDenied()
    {
        var player = SetupPlayer();
        AllowForumProfiles();
        mockAuthorizationService.Setup(x => x.AuthorizeAsync(
            It.IsAny<ClaimsPrincipal>(), player.GameType, AuthPolicies.Players_Read)).ReturnsAsync(AuthorizationResult.Failed());

        Assert.IsType<UnauthorizedResult>(await CreateSut().Details(player.PlayerId));
        mockRepositoryApiClient.Verify(x => x.ConnectedPlayers.V1.GetConnectedPlayers(
            It.IsAny<Guid?>(), It.IsAny<Guid?>(), It.IsAny<GameType?>(), It.IsAny<bool?>(),
            It.IsAny<int>(), It.IsAny<int>(), It.IsAny<string?>(), It.IsAny<ConnectedPlayersOrder?>(),
            It.IsAny<CancellationToken>()), Times.Never);
    }

    [Theory]
    [InlineData("12345", "https://www.xtremeidiots.com/profile/12345-user/")]
    [InlineData("123/../../evil", null)]
    public async Task DetailsLoadsActiveForumProfileWithSafeLink(string forumId, string? expectedUrl)
    {
        var player = SetupPlayer();
        var profileId = Guid.NewGuid();
        AllowForumProfiles();
        SetupConnectedProfiles(player.PlayerId, [CreateLink(player.PlayerId, profileId)]);
        var profile = JsonConvert.DeserializeObject<UserProfileDto>(JsonConvert.SerializeObject(new
        {
            UserProfileId = profileId,
            DisplayName = "Forum member",
            XtremeIdiotsForumId = forumId
        }))!;
        mockRepositoryApiClient.Setup(x => x.UserProfiles.V1.GetUserProfile(profileId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<UserProfileDto>(HttpStatusCode.OK, new ApiResponse<UserProfileDto>(profile)));

        var result = Assert.IsType<ViewResult>(await CreateSut().Details(player.PlayerId));
        var model = Assert.IsType<PlayerDetailsViewModel>(result.Model);
        var connected = Assert.Single(model.ConnectedForumProfiles!);
        Assert.Equal("Forum member", connected.DisplayName);
        Assert.Equal(expectedUrl, connected.ProfileUrl);
        Assert.False(model.ConnectedForumProfilesUnavailable);
    }

    [Fact]
    public async Task DetailsDistinguishesEmptyAndUnavailableConnectedProfiles()
    {
        var player = SetupPlayer();
        AllowForumProfiles();
        SetupConnectedProfiles(player.PlayerId, []);
        var empty = Assert.IsType<PlayerDetailsViewModel>(Assert.IsType<ViewResult>(await CreateSut().Details(player.PlayerId)).Model);
        Assert.Empty(empty.ConnectedForumProfiles!);
        Assert.False(empty.ConnectedForumProfilesUnavailable);

        mockRepositoryApiClient.Setup(x => x.ConnectedPlayers.V1.GetConnectedPlayers(
            player.PlayerId, null, null, true, 0, 100, null, null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<CollectionModel<ConnectedPlayerDto>>(HttpStatusCode.ServiceUnavailable));
        var failed = Assert.IsType<PlayerDetailsViewModel>(Assert.IsType<ViewResult>(await CreateSut().Details(player.PlayerId)).Model);
        Assert.Null(failed.ConnectedForumProfiles);
        Assert.True(failed.ConnectedForumProfilesUnavailable);
    }

    [Fact]
    public async Task DetailsReportsUnavailableWhenLinkedUserLookupFails()
    {
        var player = SetupPlayer();
        var profileId = Guid.NewGuid();
        AllowForumProfiles();
        SetupConnectedProfiles(player.PlayerId, [CreateLink(player.PlayerId, profileId)]);
        mockRepositoryApiClient.Setup(x => x.UserProfiles.V1.GetUserProfile(profileId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<UserProfileDto>(HttpStatusCode.ServiceUnavailable));

        var model = Assert.IsType<PlayerDetailsViewModel>(Assert.IsType<ViewResult>(await CreateSut().Details(player.PlayerId)).Model);
        Assert.True(model.ConnectedForumProfilesUnavailable);
        Assert.Null(model.ConnectedForumProfiles);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DetailsShowsUnavailableWhenOptionalLookupThrows(bool failUserLookup)
    {
        var player = SetupPlayer();
        var profileId = Guid.NewGuid();
        AllowForumProfiles();
        if (failUserLookup)
        {
            SetupConnectedProfiles(player.PlayerId, [CreateLink(player.PlayerId, profileId)]);
            mockRepositoryApiClient.Setup(x => x.UserProfiles.V1.GetUserProfile(profileId, It.IsAny<CancellationToken>()))
                .ThrowsAsync(new HttpRequestException("Unavailable"));
        }
        else
        {
            mockRepositoryApiClient.Setup(x => x.ConnectedPlayers.V1.GetConnectedPlayers(
                player.PlayerId, null, null, true, 0, 100, null, null, It.IsAny<CancellationToken>()))
                .ThrowsAsync(new TimeoutException("Timed out"));
        }

        var model = Assert.IsType<PlayerDetailsViewModel>(Assert.IsType<ViewResult>(await CreateSut().Details(player.PlayerId)).Model);
        Assert.True(model.ConnectedForumProfilesUnavailable);
        Assert.Null(model.ConnectedForumProfiles);
    }

    [Fact]
    public async Task DetailsPropagatesRequestCancellationDuringOptionalLookup()
    {
        var player = SetupPlayer();
        AllowForumProfiles();
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();
        mockRepositoryApiClient.Setup(x => x.ConnectedPlayers.V1.GetConnectedPlayers(
            player.PlayerId, null, null, true, 0, 100, null, null, cancellation.Token))
            .ThrowsAsync(new OperationCanceledException(cancellation.Token));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => CreateSut().Details(player.PlayerId, cancellation.Token));
    }

    [Fact]
    public async Task DetailsReportsUnavailableForIncompleteLinkPagination()
    {
        var player = SetupPlayer();
        AllowForumProfiles();
        var response = new ApiResponse<CollectionModel<ConnectedPlayerDto>>(new CollectionModel<ConnectedPlayerDto>([]))
        {
            Pagination = new ApiPagination(1, 1, 0, 100)
        };
        mockRepositoryApiClient.Setup(x => x.ConnectedPlayers.V1.GetConnectedPlayers(
            player.PlayerId, null, null, true, 0, 100, null, null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<CollectionModel<ConnectedPlayerDto>>(HttpStatusCode.OK, response));

        var model = Assert.IsType<PlayerDetailsViewModel>(Assert.IsType<ViewResult>(await CreateSut().Details(player.PlayerId)).Model);
        Assert.True(model.ConnectedForumProfilesUnavailable);
        Assert.Null(model.ConnectedForumProfiles);
    }

    private void AllowForumProfiles() => mockAuthorizationService.Setup(x => x.AuthorizeAsync(
        It.IsAny<ClaimsPrincipal>(), null, AuthPolicies.Users_Read)).ReturnsAsync(AuthorizationResult.Success());

    private void SetupConnectedProfiles(Guid playerId, ConnectedPlayerDto[] links)
    {
        var response = new ApiResponse<CollectionModel<ConnectedPlayerDto>>(new CollectionModel<ConnectedPlayerDto>(links))
        {
            Pagination = new ApiPagination(links.Length, links.Length, 0, 100)
        };
        mockRepositoryApiClient.Setup(x => x.ConnectedPlayers.V1.GetConnectedPlayers(
            playerId, null, null, true, 0, 100, null, null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<CollectionModel<ConnectedPlayerDto>>(HttpStatusCode.OK, response));
    }

    private static ConnectedPlayerDto CreateLink(Guid playerId, Guid profileId)
    {
        return JsonConvert.DeserializeObject<ConnectedPlayerDto>(JsonConvert.SerializeObject(new
        {
            PlayerId = playerId,
            UserProfileId = profileId,
            IsActive = true,
            LinkedAtUtc = DateTime.UtcNow
        }))!;
    }

    [Fact]
    public async Task IpHistoryUsesMostRecentTenAddressesAndRequestsOnlyHistory()
    {
        var id = Guid.NewGuid();
        var player = JsonConvert.DeserializeObject<PlayerDto>(JsonConvert.SerializeObject(new
        {
            playerId = id,
            gameType = "CallOfDuty4",
            playerIpAddresses = Enumerable.Range(0, 12).Select(i => new
            {
                address = $"198.51.100.{i}",
                lastUsed = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddDays(i)
            })
        }))!;
        mockRepositoryApiClient.Setup(x => x.Players.V1.GetPlayer(id, PlayerEntityOptions.IpAddresses))
            .ReturnsAsync(new ApiResult<PlayerDto>(HttpStatusCode.OK, new ApiResponse<PlayerDto>(player)));
        mockIpIntelligenceService.Setup(x => x.GetAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new IpIntelligenceResult(null, "unavailable", DateTime.UtcNow));

        var result = Assert.IsType<JsonResult>(await CreateSut().GetIpHistory(id));
        var data = JObject.FromObject(result.Value!)["data"]!.ToObject<JArray>()!;
        Assert.Equal(Enumerable.Range(2, 10).Reverse().Select(i => $"198.51.100.{i}"),
            data.Select(item => item["Address"]!.Value<string>()));
        mockRepositoryApiClient.Verify(x => x.Players.V1.GetPlayer(id, PlayerEntityOptions.IpAddresses), Times.Once);
        mockIpIntelligenceService.Verify(x => x.GetAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Exactly(10));
        mockIpIntelligenceService.Verify(x => x.GetAsync("198.51.100.0", It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task IpHistoryHandlesMissingAddressesWithoutLookup()
    {
        var player = SetupPlayer();

        var result = Assert.IsType<JsonResult>(await CreateSut().GetIpHistory(player.PlayerId));
        Assert.Empty(JObject.FromObject(result.Value!)["data"]!);
        mockIpIntelligenceService.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task IntelligenceRejectsChangedIpBeforeOptionalLookup()
    {
        var player = SetupPlayer();

        Assert.IsType<NotFoundResult>(await CreateSut().GetIntelligence(player.PlayerId, "203.0.113.11"));
        mockIpIntelligenceService.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task IntelligenceRequiresCurrentPlayerGameAuthorization()
    {
        var player = SetupPlayer();
        mockAuthorizationService.Setup(x => x.AuthorizeAsync(
            It.IsAny<ClaimsPrincipal>(), player.GameType, AuthPolicies.Players_Read)).ReturnsAsync(AuthorizationResult.Failed());

        Assert.IsType<UnauthorizedResult>(await CreateSut().GetIntelligence(player.PlayerId, player.IpAddress));
        mockIpIntelligenceService.VerifyNoOtherCalls();
    }

    private PlayerDto SetupPlayer()
    {
        var player = JsonConvert.DeserializeObject<PlayerDto>(
                                 /*lang=json,strict*/
                                 """{"playerId":"99999999-9999-9999-9999-999999999999","gameType":"CallOfDuty4","username":"Core player","guid":"guid","ipAddress":"203.0.113.10"}""")!;
        mockRepositoryApiClient.Setup(x => x.Players.V1.GetPlayer(player.PlayerId, It.IsAny<PlayerEntityOptions>()))
            .ReturnsAsync(new ApiResult<PlayerDto>(HttpStatusCode.OK, new ApiResponse<PlayerDto>(player)));
        return player;
    }

    [Fact]
    public async Task Index_ReturnsViewResult_WithTagOptionsModel()
    {
        // Arrange
        SetupTagsResponse();
        var sut = CreateSut();

        // Act
        var result = await sut.Index();

        // Assert
        var viewResult = Assert.IsType<ViewResult>(result);
        var model = Assert.IsType<PlayersIndexViewModel>(viewResult.Model);

        Assert.Null(model.SelectedGameType);
        Assert.True(model.CanViewAllGames);
        Assert.Equal(GameTypeAuthorizationExtensions.DefinedGameTypes, model.AllowedGameTypes);
        Assert.Single(model.Tags);
        Assert.Equal("Trusted", model.Tags[0].Name);

        mockRepositoryApiClient.Verify(x => x.Tags.V1.GetTags(0, 100, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task GameIndex_WithNullGameType_RedirectsToIndex()
    {
        var sut = CreateSut();

        var result = await sut.GameIndex(null);

        var redirect = Assert.IsType<RedirectToActionResult>(result);
        Assert.Equal(nameof(PlayersController.Index), redirect.ActionName);
    }

    [Fact]
    public async Task GameIndex_WithGameType_SetsViewDataAndReturnsViewResult()
    {
        // Arrange
        SetupTagsResponse();
        var sut = CreateSut();

        // Act
        var result = await sut.GameIndex(GameType.CallOfDuty2);

        // Assert
        var viewResult = Assert.IsType<ViewResult>(result);
        var model = Assert.IsType<PlayersIndexViewModel>(viewResult.Model);

        Assert.Equal("Index", viewResult.ViewName);
        Assert.Equal(GameType.CallOfDuty2, model.SelectedGameType);
        Assert.Contains(GameType.CallOfDuty2, model.AllowedGameTypes);
        Assert.Single(model.Tags);
    }

    [Fact]
    public async Task GameIndex_OutsideGameScope_ReturnsUnauthorized()
    {
        mockAuthorizationService
            .Setup(x => x.AuthorizeAsync(
                It.IsAny<ClaimsPrincipal>(),
                GameType.CallOfDuty2,
                AuthPolicies.Players_Read))
            .ReturnsAsync(AuthorizationResult.Failed());
        var sut = CreateSut();

        var result = await sut.GameIndex(GameType.CallOfDuty2);

        Assert.IsType<UnauthorizedResult>(result);
        mockRepositoryApiClient.Verify(
            x => x.Tags.V1.GetTags(It.IsAny<int>(), It.IsAny<int>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    private void SetupTagsResponse()
    {
        var tags = new CollectionModel<TagDto>([new TagDto { TagId = Guid.NewGuid(), Name = "Trusted", TagHtml = "<span class=\"badge bg-success\">Trusted</span>" }]);
        var response = new ApiResponse<CollectionModel<TagDto>>(tags)
        {
            Pagination = new ApiPagination(totalCount: 1, filteredCount: 1, skip: 0, top: 100)
        };

        mockRepositoryApiClient
            .Setup(x => x.Tags.V1.GetTags(It.IsAny<int>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<CollectionModel<TagDto>>(HttpStatusCode.OK, response));
    }
}
