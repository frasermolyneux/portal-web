using Microsoft.ApplicationInsights;
using Microsoft.ApplicationInsights.Extensibility;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Moq;
using MX.Api.Abstractions;
using MX.Api.Client;
using MX.Observability.ApplicationInsights.Auditing;
using Newtonsoft.Json;
using System.Net;
using System.Security.Claims;
using XtremeIdiots.Portal.Repository.Abstractions.Constants.V1;
using XtremeIdiots.Portal.Repository.Abstractions.Models.V1.Configurations;
using XtremeIdiots.Portal.Repository.Abstractions.Models.V1.GameServers;
using XtremeIdiots.Portal.Repository.Abstractions.Models.V1.RulesEngine;
using XtremeIdiots.Portal.Repository.Abstractions.Models.V1.SiegeMode;
using XtremeIdiots.Portal.Repository.Api.Client.V1;
using XtremeIdiots.Portal.Settings.Contracts.V1.Contracts.RulesEngine;
using XtremeIdiots.Portal.Web.Auth.Constants;
using XtremeIdiots.Portal.Web.Controllers;
using XtremeIdiots.Portal.Web.Services.Settings;
using XtremeIdiots.Portal.Web.ViewModels;

namespace XtremeIdiots.Portal.Web.Tests.Controllers;

public sealed class SiegeModeControllerTests
{
    private readonly Mock<IRepositoryApiClient> repository = new() { DefaultValue = DefaultValue.Mock };
    private readonly Mock<IAuthorizationService> authorization = new();
    private readonly Guid serverId = Guid.NewGuid();

    [Fact]
    public async Task Activate_RejectsVoiceEvenWhenUserHasGamePermissions()
    {
        SetupServer(true);
        var server = JsonConvert.DeserializeObject<GameServerDto>(
            JsonConvert.SerializeObject(new { GameServerId = serverId, GameType = GameType.TeamSpeak3, Title = "Synthetic voice server" }))!;
        repository.Setup(r => r.GameServers.V1.GetGameServer(serverId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<GameServerDto>(HttpStatusCode.OK, new ApiResponse<GameServerDto>(server)));
        authorization.Setup(x => x.AuthorizeAsync(It.IsAny<ClaimsPrincipal>(), GameType.TeamSpeak3, AuthPolicies.GameServers_Admin_SiegeMode))
            .ReturnsAsync(AuthorizationResult.Success());

        Assert.IsType<BadRequestObjectResult>(await CreateSut().Activate(serverId, Guid.NewGuid(), 240, "Enforce", default));
        repository.Verify(r => r.SiegeMode.V1.StartSession(It.IsAny<Guid>(), It.IsAny<StartSiegeSessionDto>(),
            It.IsAny<CancellationToken>()), Times.Never);
    }

    [Theory]
    [InlineData("DryRun", SiegeSessionMode.DryRun)]
    [InlineData("Enforce", SiegeSessionMode.Enforce)]
    public async Task Activate_UsesAuthenticatedActorAndConfirmedMode(string mode, SiegeSessionMode expected)
    {
        SetupServer(true);
        var operation = Guid.NewGuid();
        repository.Setup(r => r.SiegeMode.V1.StartSession(serverId,
                It.Is<StartSiegeSessionDto>(s => s.Actor == "forum-id" && s.ExpectedDurationMinutes == 240 &&
                    s.OperationId == operation && s.Mode == expected), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<SiegeSessionDto>(HttpStatusCode.Created,
                new ApiResponse<SiegeSessionDto>(new SiegeSessionDto { SessionId = operation })));

        var result = await CreateSut().Activate(serverId, operation, 240, mode, default);

        Assert.IsType<RedirectToActionResult>(result);
        repository.VerifyAll();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("Unknown")]
    [InlineData("enforce")]
    public async Task Activate_RejectsMissingOrInvalidMode(string? mode)
    {
        SetupServer(true);
        var result = await CreateSut().Activate(serverId, Guid.NewGuid(), 240, mode, default);
        Assert.IsType<BadRequestResult>(result);
        repository.Verify(r => r.SiegeMode.V1.StartSession(It.IsAny<Guid>(), It.IsAny<StartSiegeSessionDto>(),
            It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task ActivateForm_DisabledWhenNamespaceIsAbsent()
    {
        SetupServer(true);
        repository.Setup(r => r.GlobalConfigurations.V1.GetConfiguration("siegeMode", It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<ConfigurationDto>(HttpStatusCode.NotFound));
        repository.Setup(r => r.GameServerConfigurations.V1.GetConfigurations(serverId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<CollectionModel<ConfigurationDto>>(HttpStatusCode.OK,
                new ApiResponse<CollectionModel<ConfigurationDto>>(new CollectionModel<ConfigurationDto>([]))));

        var result = Assert.IsType<UnprocessableEntityObjectResult>(await CreateSut().Activate(serverId, default));
        Assert.Contains("disabled", Assert.IsType<string>(result.Value));
    }

    [Fact]
    public async Task ActivateForm_UsesServerDurationOverrideWhenEnabled()
    {
        SetupServer(true);
        var globalConfig = JsonConvert.DeserializeObject<ConfigurationDto>(JsonConvert.SerializeObject(new
        {
            Namespace = "siegeMode",
            Configuration = /*lang=json,strict*/ """{"schemaVersion":1,"featureId":"siege-mode","enabled":true,"durationMinutes":240,"rules":[]}"""
        }))!;
        var serverConfig = JsonConvert.DeserializeObject<ConfigurationDto>(JsonConvert.SerializeObject(new
        {
            Namespace = "siegeMode",
            Configuration = /*lang=json,strict*/ """{"schemaVersion":1,"featureId":"siege-mode","enabledOverride":"Inherit","inheritGlobalRules":true,"durationMinutesOverride":90,"rules":[],"ruleOverrides":[]}"""
        }))!;
        repository.Setup(r => r.GlobalConfigurations.V1.GetConfiguration("siegeMode", It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<ConfigurationDto>(HttpStatusCode.OK, new ApiResponse<ConfigurationDto>(globalConfig)));
        repository.Setup(r => r.GameServerConfigurations.V1.GetConfigurations(serverId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<CollectionModel<ConfigurationDto>>(HttpStatusCode.OK,
                new ApiResponse<CollectionModel<ConfigurationDto>>(new CollectionModel<ConfigurationDto>([serverConfig]))));

        var view = Assert.IsType<ViewResult>(await CreateSut().Activate(serverId, default));
        Assert.Equal(90, Assert.IsType<SiegeModeActivationViewModel>(view.Model).DurationMinutes);
    }

    [Fact]
    public async Task ActivateForm_RejectsMalformedSavedSettings()
    {
        SetupServer(true);
        var config = JsonConvert.DeserializeObject<ConfigurationDto>(/*lang=json,strict*/ "{\"Namespace\":\"siegeMode\",\"Configuration\":\"not-json\"}")!;
        repository.Setup(r => r.GlobalConfigurations.V1.GetConfiguration("siegeMode", It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<ConfigurationDto>(HttpStatusCode.OK, new ApiResponse<ConfigurationDto>(config)));

        Assert.IsType<UnprocessableEntityObjectResult>(await CreateSut().Activate(serverId, default));
    }

    [Fact]
    public async Task Activate_DoesNotCallRepositoryWhenGameIsNotAuthorized()
    {
        SetupServer(false);
        var result = await CreateSut().Activate(serverId, Guid.NewGuid(), 240, "Enforce", default);
        Assert.IsType<ForbidResult>(result);
        repository.Verify(r => r.SiegeMode.V1.StartSession(It.IsAny<Guid>(), It.IsAny<StartSiegeSessionDto>(),
            It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Activate_RequiresReconfirmationOnDurationConflict()
    {
        SetupServer(true);
        repository.Setup(r => r.SiegeMode.V1.StartSession(serverId, It.IsAny<StartSiegeSessionDto>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<SiegeSessionDto>(HttpStatusCode.Conflict));
        var result = Assert.IsType<RedirectToActionResult>(await CreateSut().Activate(serverId, Guid.NewGuid(), 240, "DryRun", default));
        Assert.Equal(nameof(SiegeModeController.Activate), result.ActionName);
    }

    [Fact]
    public async Task End_DoesNotMutateWhenGameIsNotAuthorized()
    {
        SetupServer(false);
        var result = await CreateSut().End(serverId, Guid.NewGuid(), Guid.NewGuid(), default);
        Assert.IsType<ForbidResult>(result);
        repository.Verify(r => r.SiegeMode.V1.EndSession(It.IsAny<Guid>(), It.IsAny<Guid>(),
            It.IsAny<ChangeSiegeSessionDto>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Status_ReturnsUnavailableRatherThanInactiveWhenRepositoryFails()
    {
        SetupServer(true);
        repository.Setup(r => r.SiegeMode.V1.GetCurrentSession(serverId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<SiegeSessionDto>(HttpStatusCode.ServiceUnavailable));
        var result = Assert.IsType<StatusCodeResult>(await CreateSut().Status(serverId, default));
        Assert.Equal(StatusCodes.Status503ServiceUnavailable, result.StatusCode);
    }

    [Fact]
    public async Task Status_ShowsOnlyGenericActionsForAuthorizedSession()
    {
        SetupServer(true);
        var sessionId = Guid.NewGuid();
        repository.Setup(r => r.SiegeMode.V1.GetCurrentSession(serverId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<SiegeSessionDto>(HttpStatusCode.OK, new ApiResponse<SiegeSessionDto>(
                new SiegeSessionDto { GameServerId = serverId, SessionId = sessionId })));
        var action = new RuleActionExecutionDto
        {
            GameServerId = serverId, SiegeSessionId = sessionId, FeatureId = RulesEngineCatalogueV1.SiegeModeFeature, ActionTypeId = "message.private"
        };
        repository.Setup(r => r.RuleExecutions.V1.SearchRuleActions(It.IsAny<RuleActionAuditQueryDto>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<CollectionModel<RuleActionExecutionDto>>(HttpStatusCode.OK,
                new ApiResponse<CollectionModel<RuleActionExecutionDto>>(new CollectionModel<RuleActionExecutionDto>(
                    [action, action with { SiegeSessionId = Guid.NewGuid() }]))));
        repository.Setup(r => r.SiegeMode.V1.GetChecks(serverId, sessionId, 0, 50, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<CollectionModel<SiegeCheckDto>>(HttpStatusCode.OK,
                new ApiResponse<CollectionModel<SiegeCheckDto>>(new CollectionModel<SiegeCheckDto>([]))));

        var view = Assert.IsType<PartialViewResult>(await CreateSut().Status(serverId, default));
        Assert.Same(action, Assert.Single(Assert.IsType<SiegeModeStatusViewModel>(view.Model).Actions));
        repository.Verify(r => r.RuleExecutions.V1.SearchRuleActions(It.Is<RuleActionAuditQueryDto>(q =>
            q.GameServerIds.Length == 1 && q.GameServerIds[0] == serverId && q.SiegeSessionId == sessionId &&
            q.FeatureId == RulesEngineCatalogueV1.SiegeModeFeature && q.TakeEntries == 50), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Extend_SendsCurrentActorAndRequestedMinutes()
    {
        SetupServer(true);
        var sessionId = Guid.NewGuid();
        var operationId = Guid.NewGuid();
        repository.Setup(r => r.SiegeMode.V1.ExtendSession(serverId, sessionId,
                It.Is<ChangeSiegeSessionDto>(s => s.Actor == "forum-id" && s.OperationId == operationId && s.ExtensionMinutes == 60),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<SiegeSessionDto>(HttpStatusCode.OK, new ApiResponse<SiegeSessionDto>(new SiegeSessionDto())));
        Assert.IsType<RedirectToActionResult>(await CreateSut().Extend(serverId, sessionId, operationId, 60, default));
        repository.VerifyAll();
    }

    [Fact]
    public async Task Banner_QueriesOnlyAuthorizedServersAndPreservesOrder()
    {
        var servers = new[]
        {
            Server(Guid.NewGuid(), GameType.CallOfDuty4, "First"),
            Server(Guid.NewGuid(), GameType.CallOfDuty2, "Forbidden"),
            Server(Guid.NewGuid(), GameType.CallOfDuty4, "Inactive"),
            Server(Guid.NewGuid(), GameType.CallOfDuty4, "Last")
        };
        SetupBannerServers(servers);
        authorization.Setup(a => a.AuthorizeAsync(It.IsAny<ClaimsPrincipal>(), GameType.CallOfDuty4, AuthPolicies.GameServers_Admin_SiegeMode))
            .ReturnsAsync(AuthorizationResult.Success());
        authorization.Setup(a => a.AuthorizeAsync(It.IsAny<ClaimsPrincipal>(), GameType.CallOfDuty2, AuthPolicies.GameServers_Admin_SiegeMode))
            .ReturnsAsync(AuthorizationResult.Failed());
        repository.Setup(r => r.SiegeMode.V1.GetCurrentSessions(
                It.Is<CurrentSiegeSessionsQueryDto>(q => q.GameServerIds.SequenceEqual(new[] { servers[0].GameServerId, servers[2].GameServerId, servers[3].GameServerId })),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(Sessions(new SiegeSessionDto { GameServerId = servers[3].GameServerId },
                new SiegeSessionDto { GameServerId = servers[0].GameServerId }));

        var result = Assert.IsType<PartialViewResult>(await CreateSut().Banner(default));

        Assert.Equal(new[] { "First", "Last" }, Assert.IsType<List<SiegeModeBannerItem>>(result.Model).Select(item => item.ServerName));
        repository.Verify(r => r.SiegeMode.V1.GetCurrentSessions(It.IsAny<CurrentSiegeSessionsQueryDto>(), It.IsAny<CancellationToken>()), Times.Once);
        repository.Verify(r => r.SiegeMode.V1.GetCurrentSession(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Banner_EmptyAuthorizedScopeDoesNotQuerySessions()
    {
        SetupBannerServers([Server(serverId, GameType.CallOfDuty4, "Forbidden")]);
        authorization.Setup(a => a.AuthorizeAsync(It.IsAny<ClaimsPrincipal>(), GameType.CallOfDuty4, AuthPolicies.GameServers_Admin_SiegeMode))
            .ReturnsAsync(AuthorizationResult.Failed());

        var result = Assert.IsType<PartialViewResult>(await CreateSut().Banner(default));

        Assert.Empty(Assert.IsType<List<SiegeModeBannerItem>>(result.Model));
        repository.Verify(r => r.SiegeMode.V1.GetCurrentSessions(It.IsAny<CurrentSiegeSessionsQueryDto>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Banner_ChunksAuthorizedIdsWithoutConcurrentRequests()
    {
        var servers = Enumerable.Range(0, 1001).Select(i => Server(Guid.NewGuid(), GameType.CallOfDuty4, $"Server {i}")).ToArray();
        SetupBannerServers(servers);
        authorization.Setup(a => a.AuthorizeAsync(It.IsAny<ClaimsPrincipal>(), GameType.CallOfDuty4, AuthPolicies.GameServers_Admin_SiegeMode))
            .ReturnsAsync(AuthorizationResult.Success());
        var batches = new List<Guid[]>();
        repository.Setup(r => r.SiegeMode.V1.GetCurrentSessions(It.IsAny<CurrentSiegeSessionsQueryDto>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((CurrentSiegeSessionsQueryDto query, CancellationToken _) =>
            {
                batches.Add(query.GameServerIds);
                return Sessions();
            });

        Assert.IsType<PartialViewResult>(await CreateSut().Banner(default));
        Assert.Equal(new[] { 1000, 1 }, batches.Select(batch => batch.Length));
        Assert.Equal(servers.Select(server => server.GameServerId), batches.SelectMany(batch => batch));
    }

    [Theory]
    [InlineData("failure")]
    [InlineData("missing")]
    [InlineData("foreign")]
    [InlineData("duplicate")]
    [InlineData("null")]
    [InlineData("throw")]
    [InlineData("api-throw")]
    [InlineData("timeout")]
    public async Task Banner_BatchFailuresDoNotAppearInactive(string scenario)
    {
        SetupBannerServers([Server(serverId, GameType.CallOfDuty4, "Allowed")]);
        authorization.Setup(a => a.AuthorizeAsync(It.IsAny<ClaimsPrincipal>(), GameType.CallOfDuty4, AuthPolicies.GameServers_Admin_SiegeMode))
            .ReturnsAsync(AuthorizationResult.Success());
        var setup = repository.Setup(r => r.SiegeMode.V1.GetCurrentSessions(It.IsAny<CurrentSiegeSessionsQueryDto>(), It.IsAny<CancellationToken>()));
        if (scenario == "throw")
            setup.ThrowsAsync(new HttpRequestException("Unavailable"));
        else if (scenario == "api-throw")
            setup.ThrowsAsync(new ApiHttpRequestException("Unavailable", HttpStatusCode.Forbidden,
                new ApiResponse(new ApiError("UNAVAILABLE", "Unavailable"))));
        else if (scenario == "timeout")
            setup.ThrowsAsync(new TaskCanceledException("Timeout"));
        else
            setup.ReturnsAsync(scenario switch
            {
                "failure" => new ApiResult<CollectionModel<SiegeSessionDto>>(HttpStatusCode.ServiceUnavailable),
                "missing" => new ApiResult<CollectionModel<SiegeSessionDto>>(HttpStatusCode.OK),
                "foreign" => Sessions(new SiegeSessionDto { GameServerId = Guid.NewGuid() }),
                "null" => Sessions(null!),
                _ => Sessions(new SiegeSessionDto { GameServerId = serverId }, new SiegeSessionDto { GameServerId = serverId })
            });

        Assert.Equal(StatusCodes.Status503ServiceUnavailable, Assert.IsType<StatusCodeResult>(await CreateSut().Banner(default)).StatusCode);
    }

    [Fact]
    public async Task Banner_PropagatesRequestCancellation()
    {
        SetupBannerServers([Server(serverId, GameType.CallOfDuty4, "Allowed")]);
        authorization.Setup(a => a.AuthorizeAsync(It.IsAny<ClaimsPrincipal>(), GameType.CallOfDuty4, AuthPolicies.GameServers_Admin_SiegeMode))
            .ReturnsAsync(AuthorizationResult.Success());
        using var source = new CancellationTokenSource();
        repository.Setup(r => r.SiegeMode.V1.GetCurrentSessions(It.IsAny<CurrentSiegeSessionsQueryDto>(), source.Token))
            .Returns(async () =>
            {
                await source.CancelAsync();
                throw new TaskCanceledException();
            });

        await Assert.ThrowsAsync<TaskCanceledException>(() => CreateSut().Banner(source.Token));
    }

    private void SetupBannerServers(GameServerDto[] servers)
    {
        repository.Setup(r => r.GameServers.V1.GetGameServers(null, null, null, It.IsAny<int>(), 100,
                GameServerOrder.ServerListPosition, It.IsAny<CancellationToken>()))
            .ReturnsAsync((GameType[]? _, string? _, GameServerFilter? _, int skip, int take, GameServerOrder _, CancellationToken _) =>
                new ApiResult<CollectionModel<GameServerDto>>(HttpStatusCode.OK,
                    new ApiResponse<CollectionModel<GameServerDto>>(new CollectionModel<GameServerDto>(servers.Skip(skip).Take(take)))));
    }

    private static GameServerDto Server(Guid id, GameType game, string title)
        => JsonConvert.DeserializeObject<GameServerDto>(JsonConvert.SerializeObject(new { GameServerId = id, GameType = game, Title = title }))!;

    private static ApiResult<CollectionModel<SiegeSessionDto>> Sessions(params SiegeSessionDto[] sessions)
        => new(HttpStatusCode.OK, new ApiResponse<CollectionModel<SiegeSessionDto>>(new CollectionModel<SiegeSessionDto>(sessions)));

    private void SetupServer(bool allowed)
    {
        var server = JsonConvert.DeserializeObject<GameServerDto>(JsonConvert.SerializeObject(new
        {
            GameServerId = serverId,
            GameType = GameType.CallOfDuty4,
            Title = "Production server"
        }))!;
        repository.Setup(r => r.GameServers.V1.GetGameServer(serverId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<GameServerDto>(HttpStatusCode.OK, new ApiResponse<GameServerDto>(server)));
        authorization.Setup(a => a.AuthorizeAsync(It.IsAny<ClaimsPrincipal>(), GameType.CallOfDuty4,
                AuthPolicies.GameServers_Admin_SiegeMode))
            .ReturnsAsync(allowed ? AuthorizationResult.Success() : AuthorizationResult.Failed());
    }

    private SiegeModeController CreateSut()
    {
        var user = new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim(UserProfileClaimType.XtremeIdiotsId, "forum-id")], "test"));
        var http = new DefaultHttpContext { User = user };
        var controller = new SiegeModeController(repository.Object, authorization.Object,
            new NamespaceSettingsParser(), new TelemetryClient(new TelemetryConfiguration()),
            Mock.Of<ILogger<SiegeModeController>>(), Mock.Of<IConfiguration>(), Mock.Of<IAuditLogger>())
        {
            ControllerContext = new ControllerContext { HttpContext = http },
            TempData = new TempDataDictionary(http, Mock.Of<ITempDataProvider>())
        };
        return controller;
    }
}
