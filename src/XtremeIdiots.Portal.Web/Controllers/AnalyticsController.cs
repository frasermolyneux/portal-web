using Microsoft.ApplicationInsights;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

using MX.Observability.ApplicationInsights.Auditing;

using XtremeIdiots.Portal.Repository.Abstractions.Constants.V1;
using XtremeIdiots.Portal.Repository.Api.Client.V1;

using XtremeIdiots.Portal.Web.Auth.Constants;
using XtremeIdiots.Portal.Web.Extensions;
using XtremeIdiots.Portal.Web.ViewModels.Analytics;

namespace XtremeIdiots.Portal.Web.Controllers;

/// <summary>
/// Top-level Analytics command centre. Renders the Global, Game, Server, Player and Maps
/// analytics pages. The charts are populated client-side via <c>AnalyticsApiController</c>.
/// </summary>
[Authorize(Policy = AuthPolicies.Dashboard_Read)]
public class AnalyticsController(
    IRepositoryApiClient repositoryApiClient,
    TelemetryClient telemetryClient,
    ILogger<AnalyticsController> logger,
    IConfiguration configuration,
    IAuditLogger auditLogger) : BaseController(telemetryClient, logger, configuration, auditLogger)
{
    private static IReadOnlyList<GameType> SelectableGames { get; } =
        [.. Enum.GetValues<GameType>().Where(g => g is not (GameType.Unknown or GameType.TeamSpeak3))];

    /// <summary>
    /// Landing page linking to each analytics command centre.
    /// </summary>
    [HttpGet]
    public IActionResult Index()
    {
        return View();
    }

    /// <summary>
    /// Global analytics command centre.
    /// </summary>
    [HttpGet]
    public IActionResult Global()
    {
        return View(new AnalyticsGlobalViewModel());
    }

    /// <summary>
    /// Per-game analytics command centre.
    /// </summary>
    [HttpGet]
    [SkipStatusCodePages]
    public IActionResult Game(GameType? id)
    {
        if (id == GameType.TeamSpeak3)
            return NotFound();
        var selected = id is GameType gameType && SelectableGames.Contains(gameType) ? gameType : SelectableGames[0];
        return View(new AnalyticsGameViewModel
        {
            Games = SelectableGames,
            SelectedGame = selected
        });
    }

    /// <summary>
    /// Per-server analytics command centre.
    /// </summary>
    [HttpGet]
    [SkipStatusCodePages]
    public async Task<IActionResult> Server(Guid? id, CancellationToken cancellationToken = default)
    {
        try
        {
            var servers = await GetServerOptionsAsync(cancellationToken).ConfigureAwait(false);
            if (servers is null)
                return StatusCode(StatusCodes.Status503ServiceUnavailable);

            var selected = id;
            if (selected.HasValue && !servers.Any(server => server.GameServerId == selected.Value))
            {
                var server = await repositoryApiClient.GameServers.V1.GetGameServer(selected.Value, cancellationToken).ConfigureAwait(false);
                if (server.IsNotFound || server.Result?.Data?.GameType == GameType.TeamSpeak3)
                    return NotFound();
                if (!server.IsSuccess || server.Result?.Data is null)
                {
                    Logger.LogWarning("Analytics server lookup unavailable for {ServerId}", selected.Value);
                    return StatusCode(StatusCodes.Status503ServiceUnavailable);
                }
            }

            if (selected is null && servers.Count > 0)
            {
                selected = servers[0].GameServerId;
            }

            return View(new AnalyticsServerViewModel
            {
                Servers = servers,
                SelectedServerId = selected
            });
        }
        catch (HttpRequestException exception)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (exception.StatusCode == System.Net.HttpStatusCode.NotFound)
                return NotFound();
            Logger.LogWarning(exception, "Analytics server lookup failed for {ServerId}", id);
            return StatusCode(StatusCodes.Status503ServiceUnavailable);
        }
        catch (OperationCanceledException exception) when (!cancellationToken.IsCancellationRequested)
        {
            Logger.LogWarning(exception, "Analytics server lookup timed out for {ServerId}", id);
            return StatusCode(StatusCodes.Status503ServiceUnavailable);
        }
    }

    /// <summary>
    /// Aggregate player analytics command centre.
    /// </summary>
    [HttpGet]
    public IActionResult Player()
    {
        return View(new AnalyticsPlayerViewModel());
    }

    /// <summary>
    /// Maps analytics command centre.
    /// </summary>
    [HttpGet]
    [AllowAnonymous]
    public IActionResult Maps()
    {
        return RedirectToAction(nameof(MapsController.Analytics), "Maps");
    }

    private async Task<IReadOnlyList<AnalyticsServerOption>?> GetServerOptionsAsync(CancellationToken cancellationToken)
    {
        try
        {
            var response = await repositoryApiClient.GameServers.V1.GetGameServers(
                [.. Enum.GetValues<GameType>().Where(game => game != GameType.TeamSpeak3)], null, null, 0, 200, GameServerOrder.ServerListPosition, cancellationToken).ConfigureAwait(false);

            if (!response.IsSuccess || response.Result?.Data?.Items is null)
            {
                Logger.LogWarning("Failed to retrieve game servers for analytics selectors");
                return null;
            }

            return [.. response.Result.Data.Items
                .Where(gs => gs.GameType != GameType.TeamSpeak3)
                .Select(gs => new AnalyticsServerOption(gs.GameServerId, gs.Title ?? gs.GameServerId.ToString(), gs.GameType))
                .OrderBy(o => o.GameType)
                .ThenBy(o => o.Title)];
        }
        catch (HttpRequestException exception)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Logger.LogWarning(exception, "Analytics server inventory lookup failed");
            return null;
        }
        catch (OperationCanceledException exception) when (!cancellationToken.IsCancellationRequested)
        {
            Logger.LogWarning(exception, "Analytics server inventory lookup timed out");
            return null;
        }
    }
}
