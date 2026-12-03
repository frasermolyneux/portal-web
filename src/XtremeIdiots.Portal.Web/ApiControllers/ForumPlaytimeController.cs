using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Cors;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Caching.Memory;
using XtremeIdiots.Portal.Repository.Abstractions.Constants.V1;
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
    IAuthorizationService authorization, ILogger<ForumPlaytimeController> logger) : ControllerBase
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

    [HttpGet("/api/integration/v1/playtime-leaderboard")]
    public async Task<IActionResult> Leaderboard(int take = 10, CancellationToken cancellationToken = default)
    {
        if (take is < 1 or > 100)
            return BadRequest();

        var result = await OptionalOverviewCache.ReadAsync(cache, coordinator, $"forum:playtime-leaderboard:{take}",
            async token =>
            {
                var response = await repository.Playtime.V1.GetLeaderboard(take, token).ConfigureAwait(false);
                if (!response.IsSuccess || response.Result?.Data is not { Entries: not null } data || data.Entries.Count > take)
                    throw new InvalidOperationException("Playtime leaderboard is unavailable.");
                return data;
            }, logger, cancellationToken).ConfigureAwait(false);
        if (result.Data is not { } leaderboard)
            return StatusCode(StatusCodes.Status503ServiceUnavailable);

        var allowedGames = new Dictionary<GameType, bool>();
        var entries = new List<LeaderboardEntry>();
        for (var index = 0; index < leaderboard.Entries.Count; index++)
        {
            var entry = leaderboard.Entries[index];
            if (!Enum.IsDefined(entry.GameType) || entry.GameType == GameType.Unknown)
                continue;
            if (!allowedGames.TryGetValue(entry.GameType, out var allowed))
            {
                allowed = (await authorization.AuthorizeAsync(User, entry.GameType, AuthPolicies.Players_Read).ConfigureAwait(false)).Succeeded;
                allowedGames.Add(entry.GameType, allowed);
            }

            if (allowed)
                entries.Add(new LeaderboardEntry(index + 1, entry.PlayerId, entry.Username, entry.GameType.ToString(),
                    entry.MeasuredSeconds, entry.UnclassifiedPlayerSeconds, entry.HumanOnlyCoverage));
        }

        return Ok(new
        {
            entries,
            leaderboard.TrackingCoverage,
            leaderboard.DataThroughUtc,
            state = result.State.ToString().ToLowerInvariant(),
            observedAtUtc = result.ObservedAt
        });
    }

    private sealed record PlaytimeTotals(DateTime FromUtc, DateTime ToUtc, long MeasuredSeconds, long UnknownMapSeconds,
        long UnclassifiedPlayerSeconds, DateTime? DataThroughUtc);
    private sealed record LeaderboardEntry(int Rank, Guid PlayerId, string? Username, string GameType, long MeasuredSeconds,
        long UnclassifiedPlayerSeconds, bool HumanOnlyCoverage);
}
