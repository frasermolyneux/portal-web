using Microsoft.ApplicationInsights;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MX.Api.Abstractions;
using MX.Observability.ApplicationInsights.Auditing;
using XtremeIdiots.Portal.Repository.Abstractions.Constants.V1;
using XtremeIdiots.Portal.Repository.Abstractions.Models.V1.LiveStatus;
using XtremeIdiots.Portal.Repository.Api.Client.V1;
using XtremeIdiots.Portal.Web.Auth.Constants;
using XtremeIdiots.Portal.Web.Services;
using XtremeIdiots.Portal.Web.ViewModels;

namespace XtremeIdiots.Portal.Web.Controllers;

[Authorize(Policy = AuthPolicies.Dashboard_Read)]
public class DashboardController(
    IRepositoryApiClient repositoryApiClient,
    TelemetryClient telemetryClient,
    ILogger<DashboardController> logger,
    IConfiguration configuration,
    IAuditLogger auditLogger) : BaseController(telemetryClient, logger, configuration, auditLogger)
{
    [HttpGet]
    public IActionResult Index(CancellationToken cancellationToken = default)
    {
        return View(new DashboardViewModel());
    }

    [HttpGet]
    public async Task<IActionResult> GetOverviewSummary(CancellationToken cancellationToken = default)
    {
        var response = await repositoryApiClient.Dashboard.V1.GetDashboardSummary(cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccess || response.Result?.Data is null)
            return StatusCode(StatusCodes.Status503ServiceUnavailable);

        var counts = await GetGameServerCounts(cancellationToken).ConfigureAwait(false);
        return PartialView("_OverviewSummary", new DashboardViewModel
        {
            Summary = response.Result.Data,
            GameServerTotal = counts?.Total,
            GameServerOnline = counts?.Online,
            GamePlayersOnline = counts?.Players
        });
    }

    private async Task<(int Total, int Online, int Players)?> GetGameServerCounts(CancellationToken cancellationToken)
    {
        try
        {
            var inventoryTask = GetGameServerInventory(cancellationToken);
            var liveTask = GetLiveStatuses();
            await Task.WhenAll(inventoryTask, liveTask).ConfigureAwait(false);
            var inventory = await inventoryTask.ConfigureAwait(false);
            var live = await liveTask.ConfigureAwait(false);
            if (inventory is null || !live.IsSuccess || live.Result?.Data?.Items is not { } statuses)
            {
                Logger.LogWarning("Dashboard game counts unavailable: inventory or live status payload is missing");
                return null;
            }

            var online = statuses.Where(status => status.IsOnline && inventory.Value.Ids.Contains(status.ServerId)).ToArray();
            if (online.Select(status => status.ServerId).Distinct().Count() != online.Length)
            {
                Logger.LogWarning("Dashboard game counts unavailable: duplicate live server statuses");
                return null;
            }

            return (inventory.Value.EnabledIds.Count,
                online.Count(status => inventory.Value.EnabledIds.Contains(status.ServerId)),
                online.Sum(status => status.CurrentPlayers));

            async Task<ApiResult<CollectionModel<GameServerLiveStatusDto>>> GetLiveStatuses() => await repositoryApiClient.LiveStatus.V1.GetAllGameServerLiveStatuses(cancellationToken).ConfigureAwait(false);
        }
        catch (HttpRequestException exception)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Logger.LogWarning(exception, "Dashboard game count dependency failed");
            return null;
        }
        catch (OperationCanceledException exception) when (!cancellationToken.IsCancellationRequested)
        {
            Logger.LogWarning(exception, "Dashboard game count dependency timed out");
            return null;
        }
    }

    private async Task<(HashSet<Guid> Ids, HashSet<Guid> EnabledIds)?> GetGameServerInventory(CancellationToken cancellationToken)
    {
        const int pageSize = 200;
        var gameTypes = Enum.GetValues<GameType>().Where(game => game != GameType.TeamSpeak3).ToArray();
        var ids = new HashSet<Guid>();
        var enabledIds = new HashSet<Guid>();
        var seenIds = new HashSet<Guid>();
        var skip = 0;
        int? expectedCount = null;
        do
        {
            var response = await repositoryApiClient.GameServers.V1.GetGameServers(
                gameTypes, null, null, skip, pageSize, GameServerOrder.ServerListPosition, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccess || response.Result?.Data?.Items is not { } items ||
                response.Result.Pagination?.FilteredCount is not { } count || count < 0 ||
                (expectedCount.HasValue && expectedCount != count))
            {
                Logger.LogWarning("Dashboard game inventory unavailable: invalid payload or inconsistent filtered count at {Offset}", skip);
                return null;
            }

            expectedCount = count;
            var page = items.ToArray();
            if ((page.Length == 0 && skip < count) || page.Length > count - skip)
            {
                Logger.LogWarning("Dashboard game inventory unavailable: incomplete pagination at {Offset}", skip);
                return null;
            }

            foreach (var server in page)
            {
                if (!seenIds.Add(server.GameServerId))
                {
                    Logger.LogWarning("Dashboard game inventory unavailable: duplicate server {ServerId}", server.GameServerId);
                    return null;
                }

                if (server.GameType == GameType.TeamSpeak3)
                    continue;
                ids.Add(server.GameServerId);
                if (server.AgentEnabled)
                    enabledIds.Add(server.GameServerId);
            }

            skip += page.Length;
        } while (skip < expectedCount);

        return (ids, enabledIds);
    }

    [HttpGet]
    public async Task<IActionResult> GetOverviewLeaderboard(CancellationToken cancellationToken = default)
    {
        var response = await repositoryApiClient.Dashboard.V1.GetAdminLeaderboard(30, cancellationToken).ConfigureAwait(false);
        return !response.IsSuccess || response.Result?.Data?.Items is null
            ? StatusCode(StatusCodes.Status503ServiceUnavailable)
            : PartialView("_OverviewLeaderboard", new DashboardViewModel { AdminLeaderboard = [.. response.Result.Data.Items] });
    }

    [HttpGet]
    public async Task<IActionResult> GetOverviewTrend(CancellationToken cancellationToken = default)
    {
        var response = await repositoryApiClient.Dashboard.V1.GetModerationTrend(30, cancellationToken).ConfigureAwait(false);
        return !response.IsSuccess || response.Result?.Data?.Items is null
            ? StatusCode(StatusCodes.Status503ServiceUnavailable)
            : PartialView("_OverviewTrend", new DashboardViewModel { ModerationTrend = [.. response.Result.Data.Items] });
    }

    [HttpGet]
    public async Task<IActionResult> GetOverviewUtilization(CancellationToken cancellationToken = default)
    {
        var response = await repositoryApiClient.Dashboard.V1.GetServerUtilization(cancellationToken).ConfigureAwait(false);
        return !response.IsSuccess || response.Result?.Data is null
            ? StatusCode(StatusCodes.Status503ServiceUnavailable)
            : PartialView("_OverviewUtilization", new DashboardViewModel { ServerUtilization = response.Result.Data });
    }

    [HttpGet]
    public async Task<IActionResult> GetOverviewTelemetry(
        [FromServices] CachedAgentTelemetryService telemetry, CancellationToken cancellationToken = default)
    {
        var serversTask = repositoryApiClient.GameServers.V1.GetGameServers(
            [.. Enum.GetValues<GameType>().Where(game => game != GameType.TeamSpeak3)], null, GameServerFilter.AgentEnabled, 0, 100, GameServerOrder.ServerListPosition, cancellationToken);
        var liveTask = repositoryApiClient.LiveStatus.V1.GetAllGameServerLiveStatuses(cancellationToken);
        await Task.WhenAll(serversTask, liveTask).ConfigureAwait(false);
        var serversResponse = await serversTask.ConfigureAwait(false);
        if (!serversResponse.IsSuccess || serversResponse.Result?.Data?.Items is null)
            return StatusCode(StatusCodes.Status503ServiceUnavailable);
        var liveResponse = await liveTask.ConfigureAwait(false);
        var liveLookup = liveResponse.IsSuccess && liveResponse.Result?.Data?.Items is not null
            ? liveResponse.Result.Data.Items.GroupBy(s => s.ServerId).ToDictionary(g => g.Key, g => g.First())
            : [];
        var result = await telemetry.GetAllAsync(cancellationToken).ConfigureAwait(false);
        var lookup = result.Data?.GroupBy(s => s.ServerId).ToDictionary(g => g.Key, g => g.First());
        var models = serversResponse.Result.Data.Items.Where(gs => gs.GameType != GameType.TeamSpeak3).Select(gs =>
        {
            var summary = lookup?.GetValueOrDefault(gs.GameServerId);
            liveLookup.TryGetValue(gs.GameServerId, out var live);
            return (summary ?? new AgentServerSummary
            {
                ServerId = gs.GameServerId,
                ActivityStatus = AgentActivityStatus.Unknown
            }) with
            {
                ServerTitle = string.IsNullOrWhiteSpace(live?.Title) ? gs.Title : live.Title,
                GameType = gs.GameType.ToString(),
                CurrentMap = string.IsNullOrWhiteSpace(summary?.CurrentMap) ? live?.Map : summary.CurrentMap,
                TelemetryState = result.State
            };
        }).ToList();
        return PartialView("_OverviewTelemetry", new DashboardViewModel
        {
            AgentStatuses = models,
            AgentTelemetryUnavailable = result.State == OptionalDataState.Unavailable,
            AgentTelemetryStale = result.State == OptionalDataState.Stale
        });
    }
}
