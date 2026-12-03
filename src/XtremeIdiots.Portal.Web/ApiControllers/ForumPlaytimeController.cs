using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Cors;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Caching.Memory;
using XtremeIdiots.Portal.Repository.Api.Client.V1;
using XtremeIdiots.Portal.Web.Auth.Constants;
using XtremeIdiots.Portal.Web.Services;

namespace XtremeIdiots.Portal.Web.ApiControllers;

[ApiController]
[Route("api/integration/v1/playtime-totals")]
[EnableCors("ForumIntegration")]
[Authorize(Policy = AuthPolicies.Dashboard_Read)]
[SkipStatusCodePages]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class ForumPlaytimeController(
    IRepositoryApiClient repository, IMemoryCache cache, DependencyReadCoordinator coordinator,
    ILogger<ForumPlaytimeController> logger) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> Get(CancellationToken cancellationToken)
    {
        var result = await OptionalOverviewCache.ReadAsync(cache, coordinator, "forum:playtime-totals", async token =>
        {
            var to = DateTime.UtcNow;
            var response = await repository.Playtime.V1.GetTotals(DateTime.UnixEpoch, to, null, null, null, null, token)
                .ConfigureAwait(false);
            if (!response.IsSuccess || response.Result?.Data is not { } totals)
                throw new InvalidOperationException("Playtime totals are unavailable.");

            return new PlaytimeTotals(DateTime.UnixEpoch, to, totals.MeasuredSeconds, totals.UnknownMapSeconds,
                totals.UnclassifiedPlayerSeconds, totals.DataThroughUtc == DateTime.UnixEpoch ? null : totals.DataThroughUtc);
        }, logger, cancellationToken).ConfigureAwait(false);
        if (result.Data is not { } data)
            return StatusCode(StatusCodes.Status503ServiceUnavailable);

        return Ok(new
        {
            data.FromUtc,
            data.ToUtc,
            data.MeasuredSeconds,
            data.UnknownMapSeconds,
            data.UnclassifiedPlayerSeconds,
            data.DataThroughUtc,
            coverage = "unknown",
            state = result.State.ToString().ToLowerInvariant(),
            observedAtUtc = result.ObservedAt
        });
    }

    private sealed record PlaytimeTotals(DateTime FromUtc, DateTime ToUtc, long MeasuredSeconds, long UnknownMapSeconds,
        long UnclassifiedPlayerSeconds, DateTime? DataThroughUtc);
}
