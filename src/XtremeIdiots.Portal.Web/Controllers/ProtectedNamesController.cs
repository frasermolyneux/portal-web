using Microsoft.ApplicationInsights;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MX.Observability.ApplicationInsights.Auditing;
using XtremeIdiots.Portal.Repository.Abstractions.Constants.V1;
using XtremeIdiots.Portal.Repository.Abstractions.Models.V1.Players;
using XtremeIdiots.Portal.Repository.Api.Client.V1;
using XtremeIdiots.Portal.Web.Auth.Constants;
using XtremeIdiots.Portal.Web.Extensions;
using XtremeIdiots.Portal.Web.ViewModels;

namespace XtremeIdiots.Portal.Web.Controllers;

/// <summary>
/// Manages protected names for players in the XtremeIdiots Portal
/// </summary>
/// <remarks>
/// Initializes a new instance of the ProtectedNamesController
/// </remarks>
/// <param name="authorizationService">Service for handling authorization checks</param>
/// <param name="repositoryApiClient">Client for repository API operations</param>
/// <param name="telemetryClient">Application Insights telemetry client</param>
/// <param name="logger">Logger instance for this controller</param>
/// <param name="configuration">Application configuration</param>
[Authorize(Policy = AuthPolicies.Players_Read)]
public class ProtectedNamesController(
    IAuthorizationService authorizationService,
    IRepositoryApiClient repositoryApiClient,
    TelemetryClient telemetryClient,
    ILogger<ProtectedNamesController> logger,
    IConfiguration configuration,
    IAuditLogger auditLogger) : BaseController(telemetryClient, logger, configuration, auditLogger)
{

    /// <summary>
    /// Displays the list of all protected names
    /// </summary>
    /// <param name="cancellationToken">Token to cancel the operation</param>
    /// <returns>View with protected names list</returns>
    [HttpGet]
    public async Task<IActionResult> Index(CancellationToken cancellationToken = default)
    {
        return await ExecuteWithErrorHandlingAsync(async () =>
        {
            var authResult = await CheckAuthorizationAsync(
                authorizationService,
                new object(),
                AuthPolicies.Players_Read,
                nameof(Index),
                "ProtectedName",
                "ViewAll").ConfigureAwait(false);

            if (authResult is not null)
                return authResult;

            const int protectedNamesPageSize = 500;
            var protectedNames = new List<ProtectedNameDto>();
            var skipEntries = 0;

            while (true)
            {
                var protectedNamesResponse = await repositoryApiClient.Players.V1
                    .GetProtectedNames(skipEntries, protectedNamesPageSize)
                    .ConfigureAwait(false);

                if (!protectedNamesResponse.IsSuccess || protectedNamesResponse.Result?.Data?.Items is null)
                {
                    Logger.LogWarning("Failed to retrieve protected names for user {UserId}", User.XtremeIdiotsId());
                    return RedirectToAction(nameof(ErrorsController.Display), nameof(ErrorsController)[..^10], new { id = 500 });
                }

                var page = protectedNamesResponse.Result.Data.Items.ToList();
                if (page.Count == 0)
                    break;

                protectedNames.AddRange(page);

                if (page.Count < protectedNamesPageSize)
                    break;

                skipEntries += protectedNamesPageSize;
            }

            var model = new ProtectedNamesViewModel
            {
                ProtectedNames = protectedNames
            };

            return View(model);
        }, nameof(Index)).ConfigureAwait(false);
    }

    /// <summary>
    /// Displays the form to add a protected name for a specific player
    /// </summary>
    /// <param name="id">The player ID to add protected name for</param>
    /// <param name="cancellationToken">Token to cancel the operation</param>
    /// <returns>View with form to add protected name</returns>
    [HttpGet]
    public async Task<IActionResult> Add(Guid id, CancellationToken cancellationToken = default)
    {
        return await ExecuteWithErrorHandlingAsync(async () =>
        {
            var authResult = await CheckAuthorizationAsync(
                authorizationService,
                new object(),
                AuthPolicies.Players_ProtectedNames_Write,
                nameof(Add),
                "ProtectedName",
                $"PlayerId:{id}").ConfigureAwait(false);

            if (authResult is not null)
                return authResult;

            var playerResponse = await repositoryApiClient.Players.V1.GetPlayer(id, PlayerEntityOptions.None).ConfigureAwait(false);

            if (playerResponse.IsNotFound)
            {
                Logger.LogWarning("Player {PlayerId} not found when adding protected name", id);
                return NotFound();
            }

            if (!playerResponse.IsSuccess || playerResponse.Result?.Data is null)
            {
                Logger.LogWarning("Failed to retrieve player {PlayerId} for protected name", id);
                return RedirectToAction(nameof(ErrorsController.Display), nameof(ErrorsController)[..^10], new { id = 500 });
            }

            var model = new CreateProtectedNameViewModel(id)
            {
                Player = playerResponse.Result.Data
            };

            return View(model);
        }, nameof(Add), $"id: {id}").ConfigureAwait(false);
    }

    /// <summary>
    /// Processes the form submission to create a new protected name
    /// </summary>
    /// <param name="model">The create protected name view model</param>
    /// <param name="cancellationToken">Token to cancel the operation</param>
    /// <returns>Redirects to player details on success, returns view with errors on failure</returns>
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Add(CreateProtectedNameViewModel model, CancellationToken cancellationToken = default)
    {
        return await ExecuteWithErrorHandlingAsync(async () =>
        {
            var playerResponse = await repositoryApiClient.Players.V1.GetPlayer(model.PlayerId, PlayerEntityOptions.None).ConfigureAwait(false);
            if (playerResponse.IsNotFound)
            {
                Logger.LogWarning("Player {PlayerId} not found when creating protected name", model.PlayerId);
                return NotFound();
            }

            if (!playerResponse.IsSuccess || playerResponse.Result?.Data is null)
            {
                Logger.LogWarning("Player data is null for {PlayerId} when creating protected name", model.PlayerId);
                return BadRequest();
            }

            var playerData = playerResponse.Result.Data;

            var authResult = await CheckAuthorizationAsync(
                authorizationService,
                new object(),
                AuthPolicies.Players_ProtectedNames_Write,
                nameof(Add),
                "ProtectedName",
                $"PlayerId:{model.PlayerId}",
                playerData).ConfigureAwait(false);

            if (authResult is not null)
                return authResult;

            var modelValidationResult = CheckModelState(model, m => m.Player = playerData);
            if (modelValidationResult is not null)
                return modelValidationResult;

            var createProtectedNameDto = new CreateProtectedNameDto(
                model.PlayerId,
                model.Name,
                User.XtremeIdiotsId() ?? throw new InvalidOperationException("User XtremeIdiotsId is required"));

            var response = await repositoryApiClient.Players.V1.CreateProtectedName(createProtectedNameDto).ConfigureAwait(false);

            if (!response.IsSuccess)
            {
                if (response.IsConflict)
                {
                    Logger.LogWarning("Protected name '{ProtectedName}' already exists for another player when user {UserId} attempted to protect it for player {PlayerId}",
                        model.Name, User.XtremeIdiotsId(), model.PlayerId);

                    ModelState.AddModelError(nameof(model.Name), "This name is already protected by another player");
                    model.Player = playerData;
                    return View(model);
                }

                Logger.LogWarning("Failed to create protected name for player {PlayerId} by user {UserId}",
                    model.PlayerId, User.XtremeIdiotsId());
                return RedirectToAction(nameof(ErrorsController.Display), nameof(ErrorsController)[..^10], new { id = 500 });
            }

            TrackSuccessTelemetry("ProtectedNameCreated", nameof(Add), new Dictionary<string, string>
            {
                { "PlayerId", model.PlayerId.ToString() },
                { "ProtectedName", model.Name }
            });

            this.AddAlertSuccess($"Protected name '{model.Name}' has been successfully added");

            return RedirectToAction(nameof(PlayersController.Details), nameof(PlayersController)[..^10], new { id = model.PlayerId });
        }, nameof(Add), $"PlayerId: {model.PlayerId}").ConfigureAwait(false);
    }

    /// <summary>
    /// Deletes a protected name by ID
    /// </summary>
    /// <param name="id">The protected name ID to delete</param>
    /// <param name="playerId">Optional owner player ID used for redirect after deletion</param>
    /// <param name="cancellationToken">Token to cancel the operation</param>
    /// <returns>Redirects to player details on success</returns>
    [HttpGet]
    public async Task<IActionResult> Delete(Guid id, Guid? playerId = null, CancellationToken cancellationToken = default)
    {
        return await ExecuteWithErrorHandlingAsync(async () =>
        {
            var authResult = await CheckAuthorizationAsync(
                authorizationService,
                new object(),
                AuthPolicies.Players_ProtectedNames_Write,
                nameof(Delete),
                "ProtectedName",
                $"ProtectedNameId:{id}").ConfigureAwait(false);

            if (authResult is not null)
                return authResult;

            var redirectPlayerId = playerId;

            var protectedNameResponse = await repositoryApiClient.Players.V1.GetProtectedName(id).ConfigureAwait(false);

            if (protectedNameResponse.IsSuccess && protectedNameResponse.Result?.Data is not null)
            {
                redirectPlayerId = protectedNameResponse.Result.Data.PlayerId;
            }
            else if (!protectedNameResponse.IsNotFound)
            {
                Logger.LogWarning("Failed to retrieve protected name {ProtectedNameId} for deletion", id);
                return RedirectToAction(nameof(ErrorsController.Display), nameof(ErrorsController)[..^10], new { id = 500 });
            }

            var deleteProtectedNameDto = new DeleteProtectedNameDto(id);
            var response = await repositoryApiClient.Players.V1.DeleteProtectedName(deleteProtectedNameDto).ConfigureAwait(false);

            if (!response.IsSuccess && !response.IsNotFound)
            {
                Logger.LogWarning("Failed to delete protected name {ProtectedNameId} for user {UserId}",
                    id, User.XtremeIdiotsId());
                return RedirectToAction(nameof(ErrorsController.Display), nameof(ErrorsController)[..^10], new { id = 500 });
            }

            if (response.IsNotFound)
            {
                Logger.LogInformation("Protected name {ProtectedNameId} was already deleted before request completed", id);

                TrackSuccessTelemetry("ProtectedNameDeleteNoOp", nameof(Delete), new Dictionary<string, string>
                {
                    { "ProtectedNameId", id.ToString() }
                });

                this.AddAlertInfo("Protected name was already deleted");
            }
            else
            {
                TrackSuccessTelemetry("ProtectedNameDeleted", nameof(Delete), new Dictionary<string, string>
                {
                    { "ProtectedNameId", id.ToString() }
                });

                this.AddAlertSuccess("Protected name has been successfully deleted");
            }

            return redirectPlayerId.HasValue
                ? RedirectToAction(nameof(PlayersController.Details), nameof(PlayersController)[..^10], new { id = redirectPlayerId.Value })
                : RedirectToAction(nameof(Index));
        }, nameof(Delete), $"id: {id}, playerId: {playerId}").ConfigureAwait(false);
    }

    /// <summary>
    /// Displays a usage report for a protected name
    /// </summary>
    /// <param name="id">The protected name ID to generate report for</param>
    /// <param name="cancellationToken">Token to cancel the operation</param>
    /// <returns>View with protected name usage report</returns>
    [HttpGet]
    public async Task<IActionResult> Report(Guid id, CancellationToken cancellationToken = default)
    {
        return await ExecuteWithErrorHandlingAsync(async () =>
        {
            var canViewReport = await authorizationService.AuthorizeAsync(User, AuthPolicies.Players_ProtectedNames_Write).ConfigureAwait(false);
            if (!canViewReport.Succeeded)
                return Forbid();

            var reportResponse = await repositoryApiClient.Players.V1.GetProtectedNameUsageReport(id).ConfigureAwait(false);

            if (reportResponse.IsNotFound)
            {
                Logger.LogWarning("Protected name report {ProtectedNameId} not found", id);
                return NotFound();
            }

            if (!reportResponse.IsSuccess || reportResponse.Result?.Data is null)
            {
                Logger.LogWarning("Failed to retrieve protected name report {ProtectedNameId}", id);
                return RedirectToAction(nameof(ErrorsController.Display), nameof(ErrorsController)[..^10], new { id = 500 });
            }

            var model = new ProtectedNameReportViewModel
            {
                Report = reportResponse.Result.Data
            };

            return View(model);
        }, nameof(Report), $"id: {id}").ConfigureAwait(false);
    }
}
