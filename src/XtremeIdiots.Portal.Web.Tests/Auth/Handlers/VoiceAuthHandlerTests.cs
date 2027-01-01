using Microsoft.AspNetCore.Authorization;
using System.Security.Claims;
using XtremeIdiots.Portal.Repository.Abstractions.Constants.V1;
using XtremeIdiots.Portal.Web.Auth.Handlers;
using XtremeIdiots.Portal.Web.Auth.Requirements;

namespace XtremeIdiots.Portal.Web.Tests.Auth.Handlers;

public sealed class VoiceAuthHandlerTests
{
    public static TheoryData<string, string, bool> Roles => new()
    {
        { UserProfileClaimType.Webmaster, "true", true },
        { UserProfileClaimType.SeniorAdmin, "true", true },
        { UserProfileClaimType.HeadAdmin, "CallOfDuty4", true },
        { UserProfileClaimType.HeadAdmin, "CallOfDuty5", true },
        { UserProfileClaimType.GameAdmin, "CallOfDuty4", false },
        { UserProfileClaimType.Moderator, "CallOfDuty4", false },
        { "Voice.Read", "true", false }
    };

    [Theory]
    [MemberData(nameof(Roles))]
    public async Task ElevatedAudienceIsExplicit(string claim, string value, bool allowed)
    {
        var requirement = new VoiceRead();
        var user = new ClaimsPrincipal(new ClaimsIdentity([new Claim(claim, value)], "Test"));
        var context = new AuthorizationHandlerContext([requirement], user, null);
        await new VoiceAuthHandler().HandleAsync(context);
        Assert.Equal(allowed, context.HasSucceeded);
    }

    [Fact]
    public async Task AnonymousCannotUseElevatedClaim()
    {
        var context = new AuthorizationHandlerContext([new VoiceRead()],
            new ClaimsPrincipal(new ClaimsIdentity([new Claim(UserProfileClaimType.Webmaster, "true")])), null);
        await new VoiceAuthHandler().HandleAsync(context);
        Assert.False(context.HasSucceeded);
    }
}
