using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Playwright;
using Moq;
using MX.Api.Abstractions;
using MX.InvisionCommunity.Api.Abstractions;
using MX.InvisionCommunity.Api.Abstractions.Models;
using Newtonsoft.Json;
using System.Net;
using XtremeIdiots.Portal.Repository.Abstractions.Constants.V1;
using XtremeIdiots.Portal.Repository.Abstractions.Models.V1.UserProfiles;
using XtremeIdiots.Portal.Repository.Api.Client.V1;
using XtremeIdiots.Portal.Web.IntegrationTests.Authentication;

namespace XtremeIdiots.Portal.Web.IntegrationTests.Playwright.UserManagement;

[Trait("Category", "Browser")]
public sealed class UserArchiveUiTests
{
    private readonly static Guid ProfileId = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private readonly Mock<IRepositoryApiClient> repository = new() { DefaultValue = DefaultValue.Mock };
    private readonly Mock<IInvisionApiClient> forums = new() { DefaultValue = DefaultValue.Mock };

    [Fact]
    public async Task Archive_confirmation_displays_the_risk_and_submits_the_reason()
    {
        var profile = JsonConvert.DeserializeObject<UserProfileDto>(JsonConvert.SerializeObject(new
        {
            UserProfileId = ProfileId,
            XtremeIdiotsForumId = "42",
            DisplayName = "Former Forum User",
            UserProfileClaims = Array.Empty<object>()
        }))!;

        repository.Setup(client => client.UserProfiles.V1.GetUserProfileIncludingArchived(ProfileId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<UserProfileDto>(HttpStatusCode.OK, new ApiResponse<UserProfileDto>(profile)));
        repository.Setup(client => client.UserProfiles.V1.ArchiveUserProfile(
                It.IsAny<ArchiveUserProfileDto>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult(HttpStatusCode.OK));
        repository.Setup(client => client.UserProfiles.V1.GetUserProfiles(
                It.IsAny<string?>(),
                It.IsAny<UserProfileFilter?>(),
                It.IsAny<int>(),
                It.IsAny<int>(),
                It.IsAny<UserProfilesOrder?>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<CollectionModel<UserProfileDto>>(
                HttpStatusCode.OK,
                new ApiResponse<CollectionModel<UserProfileDto>>(new CollectionModel<UserProfileDto>([]))
                {
                    Pagination = new ApiPagination { TotalCount = 0, FilteredCount = 0 }
                }));
        forums.Setup(client => client.Core.GetMember("42", It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<MemberDto>(HttpStatusCode.NotFound));

        await using var fixture = await BrowserFixture.CreateAsync(
            TestPrincipalProfiles.SeniorAdmin,
            services =>
            {
                services.RemoveAll<IRepositoryApiClient>();
                services.AddSingleton(repository.Object);
                services.RemoveAll<IInvisionApiClient>();
                services.AddSingleton(forums.Object);
            });

        var confirmation = await fixture.Page.GotoAsync(
            new Uri(fixture.Host.BaseAddress, $"/User/Archive/{ProfileId}").AbsoluteUri);

        Assert.NotNull(confirmation);
        Assert.True(confirmation.Ok);
        await Assertions.Expect(fixture.Page.GetByText(
            "Archive this portal profile only if its upstream forum account has been deleted.",
            new() { Exact = false })).ToBeVisibleAsync();
        await Assertions.Expect(fixture.Page.GetByText(
            "Historical actions, demos and other attribution are preserved.",
            new() { Exact = false })).ToBeVisibleAsync();

        var reason = fixture.Page.Locator("#Reason");
        await Assertions.Expect(reason).ToHaveValueAsync("Upstream forum account no longer exists.");
        await reason.FillAsync("Forum account deleted.");

        var result = await fixture.Page.RunAndWaitForResponseAsync(
            () => fixture.Page.GetByRole(AriaRole.Button, new() { Name = "Archive Portal Profile" }).ClickAsync(),
            response => response.Request.Method == "POST" &&
                new Uri(response.Url).AbsolutePath.StartsWith("/User/Archive", StringComparison.Ordinal));

        Assert.Equal(302, result.Status);
        Assert.Equal("/User", result.Headers["location"]);
        repository.Verify(client => client.UserProfiles.V1.ArchiveUserProfile(
            It.Is<ArchiveUserProfileDto>(dto => dto.UserProfileId == ProfileId &&
                dto.ArchivedByUserProfileId == Guid.Parse("11111111-1111-1111-1111-111111111111") &&
                dto.Reason == "Forum account deleted."),
            It.IsAny<CancellationToken>()), Times.Once);
        await Assertions.Expect(fixture.Page).ToHaveURLAsync(new Uri(fixture.Host.BaseAddress, "/User").AbsoluteUri);
        fixture.AssertNoBrowserErrors();
    }
}
