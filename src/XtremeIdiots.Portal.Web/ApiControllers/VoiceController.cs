using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MX.Observability.ApplicationInsights.Auditing;
using Newtonsoft.Json;
using XtremeIdiots.Portal.Repository.Abstractions.Constants.V1;
using XtremeIdiots.Portal.Repository.Abstractions.Models.V1.Voice;
using XtremeIdiots.Portal.Repository.Api.Client.V1;
using XtremeIdiots.Portal.Web.Auth.Constants;
using XtremeIdiots.Portal.Web.Models;

namespace XtremeIdiots.Portal.Web.ApiControllers;

/// <summary>
/// API controller for the observed voice client listing
/// </summary>
[Authorize(Policy = AuthPolicies.VoiceProfiles_Read)]
[Route("Voice")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public class VoiceController(
    IRepositoryApiClient repositoryApiClient,
    Microsoft.ApplicationInsights.TelemetryClient telemetryClient,
    ILogger<VoiceController> logger,
    IConfiguration configuration,
    IAuditLogger auditLogger) : BaseApiController(telemetryClient, logger, configuration, auditLogger)
{
    [HttpPost("GetProfilesAjax")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> GetProfilesAjax(CancellationToken cancellationToken = default)
    {
        return await ExecuteWithErrorHandlingAsync(async () =>
        {
            using var reader = new StreamReader(Request.Body);
            var body = await reader.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
            DataTableAjaxPostModel? model;
            try
            {
                model = JsonConvert.DeserializeObject<DataTableAjaxPostModel>(body);
            }
            catch (JsonException)
            {
                return BadRequest("Invalid request data");
            }

            // The repository rejects longer filters.
            if (model is null || model.Start < 0 || model.Search?.Value?.Length > 128)
                return BadRequest("Invalid request data");

            var response = await repositoryApiClient.Voice.V1.GetProfiles(model.Search?.Value, model.Start,
                Math.Clamp(model.Length, 1, 100), GetOrder(model), cancellationToken).ConfigureAwait(false);

            if (!response.IsSuccess || response.Result?.Data?.Items is not { } profiles)
            {
                Logger.LogWarning("Failed to retrieve voice profiles");
                return StatusCode(StatusCodes.Status502BadGateway, "Failed to retrieve voice profiles");
            }

            return Ok(new
            {
                model.Draw,
                recordsTotal = response.Result.Pagination?.TotalCount,
                recordsFiltered = response.Result.Pagination?.FilteredCount,
                data = profiles.ToArray()
            });
        }, nameof(GetProfilesAjax)).ConfigureAwait(false);
    }

    private static VoiceProfilesOrder GetOrder(DataTableAjaxPostModel model)
    {
        var order = model.Order?.FirstOrDefault();
        var column = order is not null && order.Column >= 0 && order.Column < (model.Columns?.Count ?? 0)
            ? model.Columns![order.Column].Name
            : null;
        var ascending = string.Equals(order?.Dir, "asc", StringComparison.OrdinalIgnoreCase);

        return column switch
        {
            "nickname" => ascending ? VoiceProfilesOrder.NicknameAsc : VoiceProfilesOrder.NicknameDesc,
            "firstSeen" => ascending ? VoiceProfilesOrder.FirstSeenAsc : VoiceProfilesOrder.FirstSeenDesc,
            _ => ascending ? VoiceProfilesOrder.LastSeenAsc : VoiceProfilesOrder.LastSeenDesc
        };
    }
}
