using Microsoft.ApplicationInsights;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MX.Observability.ApplicationInsights.Auditing;
using XtremeIdiots.Portal.Integrations.Servers.Api.Client.V1;
using XtremeIdiots.Portal.Repository.Abstractions.Constants.V1;
using XtremeIdiots.Portal.Repository.Api.Client.V1;
using XtremeIdiots.Portal.Web.Auth.Constants;
using XtremeIdiots.Portal.Web.Extensions;
using XtremeIdiots.Portal.Web.Services;
using XtremeIdiots.Portal.Web.ViewModels;

namespace XtremeIdiots.Portal.Web.Controllers;

/// <summary>
/// Manages server map operations including uploading, deleting, and organizing maps for game servers
/// </summary>
/// <remarks>
/// Initializes a new instance of the MapManagerController
/// </remarks>
/// <param name="authorizationService">Service for checking user authorization</param>
/// <param name="repositoryApiClient">Client for accessing repository data</param>
/// <param name="serversApiClient">Client for server integration operations</param>
/// <param name="telemetryClient">Client for tracking telemetry data</param>
/// <param name="logger">Logger instance for this controller</param>
/// <param name="configuration">Application configuration</param>
[Authorize]
public class MapManagerController(
    IAuthorizationService authorizationService,
    IRepositoryApiClient repositoryApiClient,
    IServersApiClient serversApiClient,
    ISyncApiClient syncApiClient,
    AdminServerRotationService rotationService,
    TelemetryClient telemetryClient,
    ILogger<MapManagerController> logger,
    IConfiguration configuration,
    IAuditLogger auditLogger) : BaseController(telemetryClient, logger, configuration, auditLogger)
{

    /// <summary>
    /// Displays the map management interface for a specific game server
    /// </summary>
    /// <param name="id">Game server identifier</param>
    /// <param name="cancellationToken">Cancellation token for the async operation</param>
    /// <returns>View with map management options or NotFound if server doesn't exist</returns>
    [HttpGet]
    public async Task<IActionResult> Manage(Guid id, CancellationToken cancellationToken = default)
    {
        return await ExecuteWithErrorHandlingAsync(async () =>
        {
            var (actionResult, gameServerData) = await GetAuthorizedGameServerAsync(
                id, AuthPolicies.GameServers_Maps_Read, nameof(Manage), "Maps", cancellationToken).ConfigureAwait(false);
            if (actionResult != null)
                return actionResult;

            var getLoadedServerMapsFromHostResult = await serversApiClient.Maps.V1.GetLoadedServerMapsFromHost(id).ConfigureAwait(false);

            var serverMaps = getLoadedServerMapsFromHostResult.Result?.Data?.Items?.ToList() ?? [];
            var hostMapsAvailable = getLoadedServerMapsFromHostResult.IsSuccess && getLoadedServerMapsFromHostResult.Result?.Data?.Items is not null;
            if (!hostMapsAvailable)
                Logger.LogWarning("Host map inventory unavailable for server {ServerId}", id);

            var mapsCollectionApiResponse = await repositoryApiClient.Maps.V1.GetMaps(
                gameServerData!.GameType,
                [.. serverMaps.Select(m => m.Name)],
                null, null, 0, 50, MapsOrder.MapNameAsc).ConfigureAwait(false);

            var rotations = await rotationService.LoadAsync(id, cancellationToken, mapsCollectionApiResponse.Result?.Data?.Items).ConfigureAwait(false);
            var allMaps = (mapsCollectionApiResponse.Result?.Data?.Items ?? [])
                .Concat(rotations.Maps.Values).DistinctBy(map => map.MapId).ToList();

            var viewModel = new ManageMapsViewModel(gameServerData)
            {
                Maps = allMaps,
                ServerMaps = serverMaps,
                HostMapsAvailable = hostMapsAvailable,
                RotationData = rotations
            };

            var liveStatusResponse = await repositoryApiClient.LiveStatus.V1.GetGameServerLiveStatus(gameServerData.GameServerId, cancellationToken).ConfigureAwait(false);
            viewModel.LiveStatus = liveStatusResponse.IsSuccess ? liveStatusResponse.Result?.Data : null;

            return View(viewModel);
        }, nameof(Manage)).ConfigureAwait(false);
    }

    [HttpGet]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> GetRotationHealth(Guid id, CancellationToken cancellationToken = default)
    {
        return await ExecuteWithErrorHandlingAsync(async () =>
        {
            var (actionResult, gameServerData) = await GetAuthorizedGameServerAsync(
                id, AuthPolicies.GameServers_Maps_Read, nameof(GetRotationHealth), "Maps", cancellationToken).ConfigureAwait(false);
            if (actionResult != null)
                return actionResult;

            var rotations = await rotationService.LoadAsync(id, cancellationToken).ConfigureAwait(false);
            await rotationService.CheckHealthAsync(id, gameServerData!.GameType, rotations, cancellationToken).ConfigureAwait(false);
            return Json(new
            {
                snapshot = rotations.HealthSnapshot,
                assignmentsAvailable = rotations.MembershipsAvailable,
                mapFiles = rotations.VerifiedMapFiles,
                assignments = rotations.Assignments.Select(item => new
                {
                    item.Assignment.MapRotationServerAssignmentId,
                    item.ConfigurationMatches,
                    item.ConfigurationEvidence
                })
            });
        }, nameof(GetRotationHealth)).ConfigureAwait(false);
    }

    /// <summary>
    /// Pushes a map from the local repository to the remote game server
    /// </summary>
    /// <param name="viewModel">View model containing the map and server details</param>
    /// <param name="cancellationToken">Cancellation token for the async operation</param>
    /// <returns>Redirect to Manage action with success/error message</returns>
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> PushMapToRemote(PushMapToRemoteViewModel viewModel, CancellationToken cancellationToken = default)
    {
        return await ExecuteWithErrorHandlingAsync(async () =>
        {
            var modelValidationResult = CheckModelState(viewModel);
            if (modelValidationResult != null)
            {
                this.AddAlertDanger("Invalid request data. Please try again.");
                return RedirectToAction(nameof(Manage), new { id = viewModel.GameServerId });
            }

            var (actionResult, gameServerData) = await GetAuthorizedGameServerAsync(
                viewModel.GameServerId, AuthPolicies.GameServers_Maps_Deploy, nameof(PushMapToRemote), "Map", cancellationToken).ConfigureAwait(false);
            if (actionResult != null)
                return actionResult;

            var pushResult = await syncApiClient.TriggerPushMap(viewModel.GameServerId, gameServerData!.GameType, viewModel.MapName!, cancellationToken).ConfigureAwait(false);
            if (!pushResult.Success)
            {
                this.AddAlertDanger($"Map push could not be queued: {pushResult.Error}");
                return RedirectToAction(nameof(Manage), new { id = viewModel.GameServerId });
            }

            TrackSuccessTelemetry("MapPushedToRemote", nameof(PushMapToRemote), new Dictionary<string, string>
            {
                { nameof(viewModel.GameServerId), viewModel.GameServerId.ToString() },
                { nameof(viewModel.MapName), viewModel.MapName ?? "Unknown" }
            });

            this.AddAlertInfo($"Map '{viewModel.MapName}' push was queued. Check the file results before using the map.");
            return RedirectToAction(nameof(Manage), new { id = viewModel.GameServerId });
        }, nameof(PushMapToRemote)).ConfigureAwait(false);
    }

    /// <summary>
    /// Deletes a map from the remote game server host
    /// </summary>
    /// <param name="model">Model containing the map and server details</param>
    /// <param name="cancellationToken">Cancellation token for the async operation</param>
    /// <returns>Redirect to Manage action with success/error message</returns>
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> DeleteMapFromHost(DeleteMapFromHostModel model, CancellationToken cancellationToken = default)
    {
        return await ExecuteWithErrorHandlingAsync(async () =>
        {
            var modelValidationResult = CheckModelState(model);
            if (modelValidationResult != null)
            {
                this.AddAlertDanger("Invalid request data. Please try again.");
                return RedirectToAction(nameof(Manage), new { id = model.GameServerId });
            }

            var (actionResult, gameServerData) = await GetAuthorizedGameServerAsync(
                model.GameServerId, AuthPolicies.GameServers_Maps_Deploy, nameof(DeleteMapFromHost), "Map", cancellationToken).ConfigureAwait(false);
            if (actionResult != null)
                return actionResult;

            await serversApiClient.Maps.V1.DeleteServerMapFromHost(model.GameServerId, model.MapName!).ConfigureAwait(false);

            TrackSuccessTelemetry("MapDeletedFromHost", nameof(DeleteMapFromHost), new Dictionary<string, string>
            {
                { nameof(model.GameServerId), model.GameServerId.ToString() },
                { nameof(model.MapName), model.MapName ?? "Unknown" }
            });

            this.AddAlertSuccess($"Map '{model.MapName}' has been successfully deleted from the remote server.");
            return RedirectToAction(nameof(Manage), new { id = model.GameServerId });
        }, nameof(DeleteMapFromHost)).ConfigureAwait(false);
    }

    private async Task<(IActionResult? ActionResult, Repository.Abstractions.Models.V1.GameServers.GameServerDto? GameServerData)> GetAuthorizedGameServerAsync(
        Guid gameServerId,
        string policy,
        string action,
        string resourceType,
        CancellationToken cancellationToken = default)
    {
        var gameServerApiResponse = await repositoryApiClient.GameServers.V1.GetGameServer(gameServerId, cancellationToken).ConfigureAwait(false);

        if (gameServerApiResponse.IsNotFound || gameServerApiResponse.Result?.Data is null)
        {
            Logger.LogWarning("Game server {GameServerId} not found when {Action}", gameServerId, action);
            return (NotFound(), null);
        }

        var gameServerData = gameServerApiResponse.Result.Data;
        var authResult = await CheckAuthorizationAsync(
            authorizationService,
            gameServerData.GameType,
            AuthPolicies.GameServers_Maps_Read,
            action,
            resourceType,
            $"GameType:{gameServerData.GameType},GameServerId:{gameServerId}",
            gameServerData).ConfigureAwait(false);

        if (authResult == null && policy != AuthPolicies.GameServers_Maps_Read)
        {
            authResult = await CheckAuthorizationAsync(
                authorizationService,
                gameServerData.GameType,
                policy,
                action,
                resourceType,
                $"GameType:{gameServerData.GameType},GameServerId:{gameServerId}",
                gameServerData).ConfigureAwait(false);
        }

        if (authResult is not null)
            return (authResult, null);
        return gameServerData.GameType == Repository.Abstractions.Constants.V1.GameType.TeamSpeak3
            ? (BadRequest("Maps are not supported for voice servers."), null)
            : (null, gameServerData);
    }
}
