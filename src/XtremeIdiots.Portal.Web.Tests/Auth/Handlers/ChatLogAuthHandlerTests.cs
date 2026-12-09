using Microsoft.AspNetCore.Authorization;
using System.Security.Claims;
using XtremeIdiots.Portal.Repository.Abstractions.Constants.V1;
using XtremeIdiots.Portal.Web.Auth;
using XtremeIdiots.Portal.Web.Auth.Constants;
using XtremeIdiots.Portal.Web.Auth.Handlers;
using XtremeIdiots.Portal.Web.Auth.Requirements;

namespace XtremeIdiots.Portal.Web.Tests.Auth.Handlers;

public class ChatLogAuthHandlerTests
{
    public static TheoryData<string> ServerReaders => new()
    {
        UserProfileClaimType.Moderator,
        UserProfileClaimType.GameAdmin,
        UserProfileClaimType.HeadAdmin,
        AuthPolicies.ChatLog_ReadServer
    };

    public static TheoryData<string> GlobalAdmins => new()
    {
        UserProfileClaimType.SeniorAdmin,
        UserProfileClaimType.Webmaster
    };

    public static TheoryData<string> GameReaders => new()
    {
        UserProfileClaimType.HeadAdmin,
        UserProfileClaimType.GameAdmin,
        AuthPolicies.ChatLog_Read
    };

    public static TheoryData<string> ChatLockers => new()
    {
        UserProfileClaimType.HeadAdmin,
        UserProfileClaimType.GameAdmin,
        UserProfileClaimType.Moderator,
        AuthPolicies.ChatLog_Lock
    };

    [Theory]
    [MemberData(nameof(ServerReaders))]
    public async Task ReadServerRequiresMatchingGameForRolesAndDirectGrants(string claimType)
    {
        var claim = new Claim(claimType, GameType.CallOfDuty4.ToString());
        Assert.True(await Authorize(claim, GameType.CallOfDuty4));
        Assert.True(await Authorize(claim, GameType.CallOfDuty4x));
        Assert.False(await Authorize(claim, GameType.CallOfDuty2));
        Assert.False(await Authorize(claim, null));
        Assert.True(await Authorize(claim, PotentialAccessProbe.Instance));
    }

    [Theory]
    [MemberData(nameof(GlobalAdmins))]
    public async Task ReadServerAllowsGlobalRolesAcrossGames(string claimType)
    {
        var claim = new Claim(claimType, bool.TrueString);
        Assert.True(await Authorize(claim, GameType.CallOfDuty2));
        Assert.True(await Authorize(claim, null));
    }

    [Theory]
    [MemberData(nameof(GameReaders))]
    public async Task GameChatReadRequiresMatchingGame(string claimType)
    {
        var claim = new Claim(claimType, GameType.CallOfDuty4.ToString());
        Assert.True(await Authorize(claim, GameType.CallOfDuty4, new ChatLogRead()));
        Assert.True(await Authorize(claim, GameType.CallOfDuty4x, new ChatLogRead()));
        Assert.False(await Authorize(claim, GameType.CallOfDuty2, new ChatLogRead()));
    }

    [Theory]
    [MemberData(nameof(ChatLockers))]
    public async Task ChatLockRequiresMatchingGame(string claimType)
    {
        var claim = new Claim(claimType, GameType.CallOfDuty4.ToString());
        Assert.True(await Authorize(claim, GameType.CallOfDuty4, new ChatLogLock()));
        Assert.True(await Authorize(claim, GameType.CallOfDuty4x, new ChatLogLock()));
        Assert.False(await Authorize(claim, GameType.CallOfDuty2, new ChatLogLock()));
        Assert.False(await Authorize(claim, null, new ChatLogLock()));
    }

    [Fact]
    public async Task ModeratorCannotReadGameWideChat()
    {
        Assert.False(await Authorize(new Claim(UserProfileClaimType.Moderator, GameType.CallOfDuty4.ToString()),
            GameType.CallOfDuty4, new ChatLogRead()));
    }

    private async static Task<bool> Authorize(Claim claim, object? resource, IAuthorizationRequirement? requirement = null)
    {
        var principal = new ClaimsPrincipal(new ClaimsIdentity([claim], "Test"));
        var context = new AuthorizationHandlerContext([requirement ?? new ChatLogReadServer()], principal, resource);
        await new ChatLogAuthHandler().HandleAsync(context);
        return context.HasSucceeded;
    }
}
