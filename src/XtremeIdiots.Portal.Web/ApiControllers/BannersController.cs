using Microsoft.ApplicationInsights;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Cors;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Caching.Memory;
using MX.Api.Abstractions;
using MX.Observability.ApplicationInsights.Auditing;
using XtremeIdiots.Portal.Repository.Abstractions.Constants.V1;
using XtremeIdiots.Portal.Repository.Abstractions.Models.V1.GameServers;
using XtremeIdiots.Portal.Repository.Abstractions.Models.V1.GameTracker;
using XtremeIdiots.Portal.Repository.Api.Client.V1;
using XtremeIdiots.Portal.Web.Auth.Constants;
using XtremeIdiots.Portal.Web.Extensions;
using XtremeIdiots.Portal.Web.Services;
using XtremeIdiots.Portal.Web.Services.Settings;

namespace XtremeIdiots.Portal.Web.ApiControllers;

/// <summary>
/// API controller for managing server banners and GameTracker integration
/// </summary>
/// <remarks>
/// Initializes a new instance of the BannersController
/// </remarks>
/// <param name="authorizationService">Service for handling authorization policies</param>
/// <param name="repositoryApiClient">Client for accessing repository data</param>
/// <param name="memoryCache">Memory cache for storing temporary data</param>
/// <param name="telemetryClient">Client for tracking telemetry events</param>
/// <param name="logger">Logger instance for this controller</param>
/// <param name="configuration">Application configuration</param>
[Authorize]
[Route("Banners")]
public class BannersController(
    IRepositoryApiClient repositoryApiClient,
    IGameServerConfigurationReadService configurationReadService,
    IMemoryCache memoryCache,
    TelemetryClient telemetryClient,
    ILogger<BannersController> logger,
    IConfiguration configuration,
    IAuditLogger auditLogger) : BaseApiController(telemetryClient, logger, configuration, auditLogger)
{
    private readonly string gameTrackerBannerBaseUrl = (configuration["GameTracker:BannerBaseUrl"] ?? "https://cache.gametracker.com/server_info/").TrimEnd('/') + "/";

    /// <summary>
    /// Gets HTML banners for game servers that are enabled for banner display
    /// </summary>
    /// <param name="cancellationToken">Cancellation token for the request</param>
    /// <returns>List of HTML banner content</returns>
    [HttpGet("GetGameServers")]
    [AllowAnonymous]
    [EnableCors("CorsPolicy")]
    public async Task<IActionResult> GetGameServers(CancellationToken cancellationToken = default)
    {
        return await GetGameServersCore(false, cancellationToken).ConfigureAwait(false);
    }

    private async Task<IActionResult> GetGameServersCore(bool integration, CancellationToken cancellationToken)
    {
        return await ExecuteWithErrorHandlingAsync(async () =>
        {
            var gameServersApiResponse = await repositoryApiClient.GameServers.V1.GetGameServers(
                [.. Enum.GetValues<GameType>().Where(game => game != GameType.TeamSpeak3)], null, GameServerFilter.ServerListEnabled, 0, 50,
                GameServerOrder.ServerListPosition, cancellationToken).ConfigureAwait(false);

            if (gameServersApiResponse?.IsSuccess != true || gameServersApiResponse.Result?.Data?.Items is null)
            {
                Logger.LogWarning("Failed to retrieve game servers data or data is null for user {UserId}", User.XtremeIdiotsId());
                return StatusCode(500, "Failed to retrieve game servers banner data");
            }

            var servers = gameServersApiResponse.Result.Data.Items.ToList();
            if (integration)
            {
                var filteredCount = gameServersApiResponse.Result.Pagination?.FilteredCount;
                if (filteredCount is null && servers.Count == 50)
                {
                    Logger.LogWarning("Server banner list pagination is unavailable");
                    return StatusCode(StatusCodes.Status503ServiceUnavailable, "Failed to retrieve complete server banner data");
                }

                while (servers.Count < filteredCount)
                {
                    var page = await repositoryApiClient.GameServers.V1.GetGameServers(
                        [.. Enum.GetValues<GameType>().Where(game => game != GameType.TeamSpeak3)], null, GameServerFilter.ServerListEnabled, servers.Count, 50,
                        GameServerOrder.ServerListPosition, cancellationToken).ConfigureAwait(false);
                    if (!page.IsSuccess || page.Result?.Data?.Items is null || !page.Result.Data.Items.Any())
                    {
                        Logger.LogWarning("Failed to retrieve a server banner list page");
                        return StatusCode(StatusCodes.Status503ServiceUnavailable, "Failed to retrieve complete server banner data");
                    }

                    servers.AddRange(page.Result.Data.Items);
                }
            }

            var htmlBanners = new List<string?>();
            var serverIds = servers.Select(gs => gs.GameServerId).ToArray();
            if (integration && serverIds.Distinct().Count() != serverIds.Length)
            {
                Logger.LogWarning("Server banner list contained duplicate server IDs");
                return StatusCode(StatusCodes.Status503ServiceUnavailable, "Failed to retrieve complete server banner data");
            }

            servers.RemoveAll(server => server.GameType == GameType.TeamSpeak3);
            serverIds = servers.Select(server => server.GameServerId).ToArray();
            var configs = await configurationReadService.GetAsync(
                serverIds, cancellationToken: cancellationToken).ConfigureAwait(false);
            if (serverIds.Any(id => !configs.ContainsKey(id)))
            {
                Logger.LogWarning("Unable to retrieve all server banner configurations");
                return StatusCode(StatusCodes.Status503ServiceUnavailable, "Failed to retrieve server banner configurations");
            }

            foreach (var gs in servers)
            {
                var banner = GameServerConfigHelper.GetConfigValue(configs, gs.GameServerId, "serverlist", "htmlBanner");
                if (!string.IsNullOrEmpty(banner))
                    htmlBanners.Add(banner);
            }

            return integration ? Ok(new { banners = htmlBanners }) : Ok(htmlBanners);
        }, "Retrieve game servers banners data").ConfigureAwait(false);
    }

    [HttpGet("/api/integration/v1/banners")]
    [AllowAnonymous]
    [EnableCors("ForumIntegration")]
    [SkipStatusCodePages]
    public async Task<IActionResult> GetIntegrationBanners(CancellationToken cancellationToken = default)
    {
        return await GetGameServersCore(true, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Redirects to a GameTracker banner image with caching support
    /// </summary>
    /// <param name="ipAddress">Server IP address</param>
    /// <param name="queryPort">Server query port</param>
    /// <param name="imageName">Banner image name/type</param>
    /// <param name="cancellationToken">Cancellation token for the request</param>
    /// <returns>Redirect to GameTracker banner URL</returns>
    [HttpGet("gametracker/{ipAddress}:{queryPort}/{imageName}")]
    public async Task<IActionResult> GetGameTrackerBanner(string ipAddress, string queryPort, string imageName, CancellationToken cancellationToken = default)
    {
        return await ExecuteWithErrorHandlingAsync(async () =>
        {
            if (string.IsNullOrWhiteSpace(ipAddress) || string.IsNullOrWhiteSpace(queryPort) || string.IsNullOrWhiteSpace(imageName))
            {
                Logger.LogWarning("User {UserId} provided invalid parameters for a GameTracker banner request", User.XtremeIdiotsId());

                return BadRequest("Invalid parameters provided");
            }

            var cacheKey = $"{ipAddress}_{queryPort}_{imageName}";

            if (memoryCache.TryGetValue(cacheKey, out ApiResult<GameTrackerBannerDto>? repositoryApiResponse) && repositoryApiResponse != null)
            {
                Logger.LogDebug("Retrieved GameTracker banner data from cache");
            }
            else
            {
                Logger.LogDebug("Fetching GameTracker banner data from API");

                repositoryApiResponse = await repositoryApiClient.GameTrackerBanner.V1.GetGameTrackerBanner(
                    ipAddress, queryPort, imageName, cancellationToken).ConfigureAwait(false);

                if (repositoryApiResponse != null)
                {
                    memoryCache.Set(cacheKey, repositoryApiResponse, DateTime.UtcNow.AddMinutes(5));
                    Logger.LogDebug("Cached GameTracker banner data");
                }
            }

            if (repositoryApiResponse?.IsSuccess == true && repositoryApiResponse.Result?.Data != null)
            {
                var bannerData = repositoryApiResponse.Result.Data;

                Logger.LogInformation("Successfully retrieved GameTracker banner");

                return Redirect(bannerData.BannerUrl ?? $"{gameTrackerBannerBaseUrl}{ipAddress}:{queryPort}/{imageName}");
            }

            Logger.LogWarning("Failed to retrieve GameTracker banner data, falling back to default GameTracker URL");

            return Redirect($"{gameTrackerBannerBaseUrl}{ipAddress}:{queryPort}/{imageName}");
        }, nameof(GetGameTrackerBanner)).ConfigureAwait(false);
    }
}
