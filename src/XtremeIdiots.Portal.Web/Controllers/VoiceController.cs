using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Cors;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using XtremeIdiots.Portal.Repository.Abstractions.Models.V1.Voice;
using XtremeIdiots.Portal.Repository.Api.Client.V1;
using XtremeIdiots.Portal.Web.Auth.Constants;
using XtremeIdiots.Portal.Web.ViewModels;

namespace XtremeIdiots.Portal.Web.Controllers;

[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
[SkipStatusCodePages]
public sealed class VoiceController(IRepositoryApiClient repository, IConfiguration configuration,
    ILogger<VoiceController> logger) : Controller
{
    private Guid? ServerId => Guid.TryParse(configuration["Voice:ServerId"], out var id) && id != Guid.Empty ? id : null;

    [HttpGet]
    [AllowAnonymous]
    public async Task<IActionResult> Index(CancellationToken cancellationToken)
    {
        if (ServerId is not { } id)
            return View(new VoiceTreeViewModel(new VoicePublicSnapshotDto()));
        var result = await repository.Voice.V1.GetPublicSnapshot(id, cancellationToken).ConfigureAwait(false);
        if (!result.IsSuccess || result.Result?.Data is not { } snapshot)
            return Unavailable();
        return View(new VoiceTreeViewModel(snapshot));
    }

    [HttpGet("/api/integration/v1/voice")]
    [AllowAnonymous]
    [EnableCors("ForumIntegration")]
    [SkipStatusCodePages]
    public async Task<IActionResult> PublicSnapshot(CancellationToken cancellationToken)
    {
        if (ServerId is not { } id)
            return Unavailable();
        var result = await repository.Voice.V1.GetPublicSnapshot(id, cancellationToken).ConfigureAwait(false);
        if (!result.IsSuccess || result.Result?.Data is not { } snapshot)
            return Unavailable();
        return Ok(snapshot);
    }

    [HttpGet]
    [Authorize(Policy = AuthPolicies.Voice_Read)]
    public async Task<IActionResult> Admin(CancellationToken cancellationToken)
    {
        if (ServerId is not { } id)
            return View("Index", new VoiceTreeViewModel(new VoicePublicSnapshotDto(), new VoiceSnapshotDto()));
        var result = await repository.Voice.V1.GetSnapshot(id, cancellationToken).ConfigureAwait(false);
        if (!result.IsSuccess || result.Result?.Data is not { } snapshot)
            return Unavailable();
        var tree = new VoicePublicSnapshotDto
        {
            ServerId = snapshot.ServerId, Revision = snapshot.Revision, ObservedUtc = snapshot.ObservedUtc, State = snapshot.State,
            Channels = snapshot.Channels.Select(c => new VoicePublicChannelDto
            {
                ChannelId = c.ChannelId, ParentChannelId = c.ParentChannelId, Order = c.Order, Name = c.Name,
                IsSpacer = c.IsSpacer, PasswordProtected = c.PasswordProtected
            }).ToArray(),
            Members = snapshot.Members.Select(m => new VoicePublicMemberDto
            {
                ChannelId = m.ChannelId, Order = m.Order, Nickname = m.Nickname,
                CountryCode = m.CountryCode, CountryName = m.CountryName
            }).ToArray()
        };
        return View("Index", new VoiceTreeViewModel(tree, snapshot));
    }

    [HttpGet]
    [Authorize(Policy = AuthPolicies.VoiceProfiles_Read)]
    public IActionResult Clients()
    {
        return View();
    }

    [HttpGet]
    [Authorize(Policy = AuthPolicies.VoiceProfiles_Read)]
    public async Task<IActionResult> Profile(Guid id, int skip = 0, CancellationToken cancellationToken = default)
    {
        if (!ModelState.IsValid || id == Guid.Empty || skip < 0 || skip > int.MaxValue - 20)
            return BadRequest();
        var result = await repository.Voice.V1.GetProfile(id, cancellationToken).ConfigureAwait(false);
        if (result.StatusCode == System.Net.HttpStatusCode.NotFound)
            return NotFound();
        if (!result.IsSuccess || result.Result?.Data is not { } profile)
            return Unavailable();
        var sessions = await repository.Voice.V1.GetSessions(id, skipEntries: skip, takeEntries: 20,
            cancellationToken: cancellationToken).ConfigureAwait(false);
        if (!sessions.IsSuccess || sessions.Result?.Data is not { } page)
            return Unavailable();
        return View(new VoiceProfileViewModel(profile, page, skip));
    }

    private IActionResult Unavailable()
    {
        logger.LogWarning("Voice data unavailable for configured server {ServerId}", ServerId);
        if (RouteData.Values["action"]?.ToString() == nameof(PublicSnapshot))
            return StatusCode(StatusCodes.Status503ServiceUnavailable);
        Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
        return View("Unavailable");
    }

    public override void OnActionExecuted(ActionExecutedContext context)
    {
        if (context.Exception is HttpRequestException requestException)
        {
            context.ExceptionHandled = true;
            context.Result = requestException.StatusCode == System.Net.HttpStatusCode.NotFound &&
                context.ActionDescriptor.RouteValues["action"] == nameof(Profile) ? NotFound() : Unavailable();
        }
        else if (context.Exception is OperationCanceledException && !HttpContext.RequestAborted.IsCancellationRequested)
        {
            context.ExceptionHandled = true;
            context.Result = Unavailable();
        }

        base.OnActionExecuted(context);
    }
}
