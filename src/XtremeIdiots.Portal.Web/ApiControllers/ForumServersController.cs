using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Cors;
using Microsoft.AspNetCore.Mvc;
using XtremeIdiots.Portal.Repository.Abstractions.Constants.V1;
using XtremeIdiots.Portal.Repository.Abstractions.Models.V1.GameServers;
using XtremeIdiots.Portal.Repository.Api.Client.V1;
using XtremeIdiots.Portal.Web.Helpers;
using XtremeIdiots.Portal.Web.Services;

namespace XtremeIdiots.Portal.Web.ApiControllers;

[ApiController]
[Route("api/integration/v1/servers")]
[EnableCors("ForumIntegration")]
[AllowAnonymous]
[SkipStatusCodePages]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class ForumServersController(
    IRepositoryApiClient repository, ILogger<ForumServersController> logger) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> Get(CancellationToken cancellationToken)
    {
        const int pageSize = 200;
        const int maxServers = 1000;
        var servers = new List<GameServerDto>();
        var statusTask = repository.LiveStatus.V1.GetAllGameServerLiveStatuses(cancellationToken);
        int? total = null;
        do
        {
            var response = await repository.GameServers.V1.GetGameServers(null, null, GameServerFilter.ServerListEnabled,
                servers.Count, pageSize, GameServerOrder.ServerListPosition, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccess || response.Result?.Data?.Items is not { } items ||
                response.Result.Pagination?.FilteredCount is not { } count || count < 0 || count > maxServers ||
                (total.HasValue && total != count))
            {
                await statusTask.ConfigureAwait(false);
                return Unavailable("public server list");
            }

            total = count;
            var page = items.ToArray();
            if ((page.Length == 0 && servers.Count < count) || servers.Count + page.Length > count)
            {
                await statusTask.ConfigureAwait(false);
                return Unavailable("public server pagination");
            }

            servers.AddRange(page);
        } while (servers.Count < total);

        var statuses = await statusTask.ConfigureAwait(false);
        if (!statuses.IsSuccess || statuses.Result?.Data?.Items is not { } live)
            return Unavailable("live server status");
        if (servers.Select(server => server.GameServerId).Distinct().Count() != servers.Count ||
            live.GroupBy(status => status.ServerId).Any(group => group.Count() > 1))
            return Unavailable("duplicate server data");

        var byServer = live.ToDictionary(status => status.ServerId);
        return Ok(new
        {
            servers = servers.Where(server => server.ServerListEnabled).Select(server =>
            {
                byServer.TryGetValue(server.GameServerId, out var status);
                return new
                {
                    server.GameServerId,
                    title = CodColorHelper.PlainText(string.IsNullOrWhiteSpace(status?.Title) ? server.Title : status.Title),
                    gameType = server.GameType.ToString(),
                    server.Hostname,
                    server.QueryPort,
                    isOnline = (bool?)status?.IsOnline,
                    currentPlayers = (int?)status?.CurrentPlayers,
                    maxPlayers = (int?)status?.MaxPlayers,
                    currentMap = status?.Map,
                    mod = status?.Mod,
                    lastUpdated = status?.LastUpdated
                };
            }).ToArray()
        });
    }

    [HttpGet("{id:guid}/player-count-history")]
    public async Task<IActionResult> PlayerCountHistory(Guid id, [FromServices] ServerStatisticsService statistics,
        CancellationToken cancellationToken)
    {
        var server = await repository.GameServers.V1.GetGameServer(id, cancellationToken).ConfigureAwait(false);
        if (server.IsNotFound || server.Result?.Data is { ServerListEnabled: false })
            return NotFound();
        if (!server.IsSuccess || server.Result?.Data is not { ServerListEnabled: true } data || data.GameServerId != id)
            return Unavailable("public server lookup");

        var result = await statistics.GetAsync(id, cancellationToken).ConfigureAwait(false);
        if (result.Data is null)
            return Unavailable("player count history");
        return Ok(new
        {
            state = result.State.ToString().ToLowerInvariant(),
            observedAtUtc = result.ObservedAt,
            points = result.Data.PlayerCounts
        });
    }

    private IActionResult Unavailable(string dependency)
    {
        logger.LogWarning("Forum server data is unavailable: {Dependency}", dependency);
        return StatusCode(StatusCodes.Status503ServiceUnavailable);
    }
}
