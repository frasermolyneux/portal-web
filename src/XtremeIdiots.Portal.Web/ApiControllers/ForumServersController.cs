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
    public async Task<IActionResult> Get(int offset = 0, int take = ForumPagination.MaxTake, CancellationToken cancellationToken = default)
    {
        if (!ForumPagination.IsValid(offset, take))
            return BadRequest();

        const int pageSize = 200;
        var servers = new List<GameServerDto>();
        var statusTask = repository.LiveStatus.V1.GetAllGameServerLiveStatuses(cancellationToken);
        int? total = null;
        do
        {
            var response = await repository.GameServers.V1.GetGameServers(
                [.. Enum.GetValues<GameType>().Where(game => game != GameType.TeamSpeak3)], null, GameServerFilter.ServerListEnabled,
                servers.Count, pageSize, GameServerOrder.ServerListPosition, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccess || response.Result?.Data?.Items is not { } items ||
                response.Result.Pagination?.FilteredCount is not { } count || count < 0 ||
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
        var publicServers = servers.Where(server => server.ServerListEnabled && server.GameType != GameType.TeamSpeak3)
            .OrderBy(server => server.ServerListPosition).ThenBy(server => server.GameServerId).ToArray();
        return Ok(new
        {
            servers = publicServers.Skip(offset).Take(take).Select(server =>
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
            }).ToArray(),
            nextOffset = ForumPagination.NextOffset(offset, take, publicServers.Length)
        });
    }

    [HttpGet("{id:guid}/player-count-history")]
    public async Task<IActionResult> PlayerCountHistory(Guid id, [FromServices] ServerStatisticsService statistics,
        int offset = 0, int take = ForumPagination.MaxTake, string? order = "asc", CancellationToken cancellationToken = default)
    {
        var newestFirst = string.Equals(order, "desc", StringComparison.OrdinalIgnoreCase);
        if (!ForumPagination.IsValid(offset, take) || !(newestFirst || string.Equals(order, "asc", StringComparison.OrdinalIgnoreCase)))
            return BadRequest();

        var server = await repository.GameServers.V1.GetGameServer(id, cancellationToken).ConfigureAwait(false);
        if (server.IsNotFound || server.Result?.Data is { ServerListEnabled: false } or { GameType: GameType.TeamSpeak3 })
            return NotFound();
        if (!server.IsSuccess || server.Result?.Data is not { ServerListEnabled: true } data || data.GameServerId != id)
            return Unavailable("public server lookup");

        var result = await statistics.GetAsync(id, cancellationToken).ConfigureAwait(false);
        if (result.Data is null)
            return Unavailable("player count history");
        var orderedPoints = newestFirst
            ? result.Data.PlayerCounts.OrderByDescending(point => point.Timestamp).ThenBy(point => point.PlayerCount)
            : result.Data.PlayerCounts.OrderBy(point => point.Timestamp).ThenBy(point => point.PlayerCount);
        var points = orderedPoints.ToArray();
        return Ok(new
        {
            state = result.State.ToString().ToLowerInvariant(),
            observedAtUtc = result.ObservedAt,
            points = points.Skip(offset).Take(take).ToArray(),
            nextOffset = ForumPagination.NextOffset(offset, take, points.Length)
        });
    }

    private IActionResult Unavailable(string dependency)
    {
        logger.LogWarning("Forum server data is unavailable: {Dependency}", dependency);
        return StatusCode(StatusCodes.Status503ServiceUnavailable);
    }
}
