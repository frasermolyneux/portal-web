using Microsoft.AspNetCore.Authorization;
using XtremeIdiots.Portal.Repository.Abstractions.Constants.V1;
using XtremeIdiots.Portal.Web.Auth.Requirements;

namespace XtremeIdiots.Portal.Web.Auth.Handlers;

public sealed class VoiceAuthHandler : AuthorizationHandler<VoiceRead>
{
    protected override Task HandleRequirementAsync(AuthorizationHandlerContext context, VoiceRead requirement)
    {
        if (context.User.Identity?.IsAuthenticated == true)
            BaseAuthorizationHelper.CheckClaimTypes(context, requirement,
                [UserProfileClaimType.Webmaster, UserProfileClaimType.SeniorAdmin, UserProfileClaimType.HeadAdmin]);
        return Task.CompletedTask;
    }
}
