using Microsoft.Playwright;
using Moq;
using MX.Api.Abstractions;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using XtremeIdiots.Portal.Repository.Abstractions.Constants.V1;
using XtremeIdiots.Portal.Repository.Abstractions.Models.V1.Players;
using XtremeIdiots.Portal.Repository.Abstractions.Models.V1.Tags;
using XtremeIdiots.Portal.Web.IntegrationTests.Authentication;
using JsonConvert = Newtonsoft.Json.JsonConvert;

namespace XtremeIdiots.Portal.Web.IntegrationTests.Playwright.Players;

[Trait("Category", "Browser")]
public sealed class PlayerProfileRegressionTests
{
    [Fact]
    public async Task EmptyCollectionsShowEmptyStates()
    {
        var player = new PlayerDtoBuilder().Build();
        var scenario = new PlayersDetailsScenario(player);
        await using var browser = await BrowserFixture.CreateAsync(TestPrincipalProfiles.SeniorAdmin, scenario.ConfigureServices);
        await browser.Page.GotoAsync(new Uri(browser.Host.BaseAddress, $"/Players/Details/{player.PlayerId}").AbsoluteUri);
        await Assertions.Expect(browser.Page.Locator("#aliasesTable tbody tr")).ToHaveCountAsync(0);
        await browser.Page.GetByRole(AriaRole.Tab, new() { Name = "IP History", Exact = false }).ClickAsync();
        await Assertions.Expect(browser.Page.Locator("#ipAddressesTable tbody tr")).ToHaveCountAsync(0);
        await browser.Page.GetByRole(AriaRole.Tab, new() { Name = "Protected Names", Exact = false }).ClickAsync();
        await Assertions.Expect(browser.Page.GetByText("This player has no protected names.")).ToBeVisibleAsync();
        await browser.Page.GetByRole(AriaRole.Tab, new() { Name = "Tags", Exact = false }).ClickAsync();
        await Assertions.Expect(browser.Page.GetByText("No tags assigned to this player.")).ToBeVisibleAsync();
    }

    [Fact]
    public async Task RelatedPlayerLinkIsKeyboardAccessibleAtNarrowViewport()
    {
        var player = new PlayerDtoBuilder()
            .WithRelatedPlayer("Neighbour", "198.51.100.7", isCurrentIp: false, sharedIpCount: 3)
            .Build();
        var related = Assert.Single(player.RelatedPlayers!);
        var scenario = new PlayersDetailsScenario(player);
        await using var browser = await BrowserFixture.CreateAsync(TestPrincipalProfiles.SeniorAdmin, scenario.ConfigureServices);
        await browser.Page.SetViewportSizeAsync(390, 844);
        await browser.Page.GotoAsync(new Uri(browser.Host.BaseAddress, $"/Players/Details/{player.PlayerId}").AbsoluteUri);
        var table = browser.Page.Locator("#relatedPlayersTable");
        await Assertions.Expect(table).ToContainTextAsync("198.51.100.7");
        await Assertions.Expect(table).ToContainTextAsync("Historical");
        await Assertions.Expect(table).ToContainTextAsync("3");
        var link = table.GetByRole(AriaRole.Link, new() { Name = "Neighbour" });
        await Assertions.Expect(link).ToHaveAttributeAsync("href", $"/Players/Details/{related.PlayerId}");
        await link.FocusAsync();
        await Assertions.Expect(link).ToBeFocusedAsync();
        await link.PressAsync("Enter");
        await Assertions.Expect(browser.Page).ToHaveURLAsync(new Regex($"/Players/Details/{related.PlayerId}$"));
    }

    [Theory]
    [InlineData(TestPrincipalProfiles.SeniorAdmin, true)]
    [InlineData(TestPrincipalProfiles.Moderator, false)]
    public async Task TagControlsRespectPermissionAndSystemManagedState(string profile, bool canEdit)
    {
        var player = new PlayerDtoBuilder().Build();
        var scenario = new PlayersDetailsScenario(player);
        var tags = new[]
        {
            new PlayerTagDto { PlayerId = player.PlayerId, PlayerTagId = Guid.NewGuid(),
                Tag = new TagDto { Name = "Manual", TagHtml = "<span>Manual</span>", UserDefined = true } },
            new PlayerTagDto { PlayerId = player.PlayerId, PlayerTagId = Guid.NewGuid(),
                Tag = new TagDto { Name = "Automatic", TagHtml = "<span>Automatic</span>", UserDefined = false } }
        };
        scenario.RepositoryClient.Setup(x => x.Players.V1.GetPlayerTags(player.PlayerId))
            .ReturnsAsync(new ApiResult<CollectionModel<PlayerTagDto>>(HttpStatusCode.OK,
                new ApiResponse<CollectionModel<PlayerTagDto>>(new CollectionModel<PlayerTagDto>(tags))));
        await using var browser = await BrowserFixture.CreateAsync(profile, scenario.ConfigureServices);
        await browser.Page.GotoAsync(new Uri(browser.Host.BaseAddress, $"/Players/Details/{player.PlayerId}").AbsoluteUri);
        await browser.Page.GetByRole(AriaRole.Tab, new() { Name = "Tags", Exact = false }).ClickAsync();

        var tagsPanel = browser.Page.Locator("#playerTags");
        await Assertions.Expect(tagsPanel.GetByText("Manual", new() { Exact = true })).ToBeVisibleAsync();
        await Assertions.Expect(tagsPanel.GetByText("Automatic", new() { Exact = true })).ToBeVisibleAsync();
        await Assertions.Expect(tagsPanel.GetByText("System managed", new() { Exact = true })).ToBeVisibleAsync();
        await Assertions.Expect(tagsPanel.GetByRole(AriaRole.Link, new() { Name = "Remove tag" })).ToHaveCountAsync(canEdit ? 1 : 0);
        await Assertions.Expect(tagsPanel.GetByRole(AriaRole.Link, new() { Name = "Add Tag" })).ToHaveCountAsync(canEdit ? 1 : 0);
    }

    [Fact]
    public async Task AuthorizedUserCanAssignAndRemoveUserDefinedTag()
    {
        var player = new PlayerDtoBuilder().Build();
        var scenario = new PlayersDetailsScenario(player);
        var tag = new TagDto { TagId = Guid.NewGuid(), Name = "Trusted", TagHtml = "<span>Trusted</span>", UserDefined = true };
        var assignments = new List<PlayerTagDto>();
        scenario.RepositoryClient.Setup(x => x.Tags.V1.GetTags(0, 100, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<CollectionModel<TagDto>>(HttpStatusCode.OK,
                new ApiResponse<CollectionModel<TagDto>>(new CollectionModel<TagDto>([tag]))));
        scenario.RepositoryClient.Setup(x => x.Tags.V1.GetTag(tag.TagId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<TagDto>(HttpStatusCode.OK, new ApiResponse<TagDto>(tag)));
        scenario.RepositoryClient.Setup(x => x.Players.V1.GetPlayerTags(player.PlayerId))
            .ReturnsAsync(() => new ApiResult<CollectionModel<PlayerTagDto>>(HttpStatusCode.OK,
                new ApiResponse<CollectionModel<PlayerTagDto>>(new CollectionModel<PlayerTagDto>(assignments.ToArray()))));
        scenario.RepositoryClient.Setup(x => x.Players.V1.AddPlayerTag(player.PlayerId, It.IsAny<PlayerTagDto>()))
            .Callback<Guid, PlayerTagDto>((_, dto) => assignments.Add(new PlayerTagDto
            {
                PlayerId = dto.PlayerId,
                TagId = dto.TagId,
                PlayerTagId = Guid.NewGuid(),
                Tag = tag,
                Assigned = dto.Assigned
            }))
            .ReturnsAsync(new ApiResult(HttpStatusCode.Created));
        scenario.RepositoryClient.Setup(x => x.Players.V1.RemovePlayerTag(player.PlayerId, It.IsAny<Guid>()))
            .Callback<Guid, Guid>((_, id) => assignments.RemoveAll(assignment => assignment.PlayerTagId == id))
            .ReturnsAsync(new ApiResult(HttpStatusCode.OK));
        await using var browser = await BrowserFixture.CreateAsync(TestPrincipalProfiles.SeniorAdmin, scenario.ConfigureServices);
        await browser.Page.GotoAsync(new Uri(browser.Host.BaseAddress, $"/Players/Details/{player.PlayerId}").AbsoluteUri);
        await browser.Page.GetByRole(AriaRole.Tab, new() { Name = "Tags", Exact = false }).ClickAsync();
        await browser.Page.Locator("#playerTags").GetByRole(AriaRole.Link, new() { Name = "Add Tag" }).ClickAsync();
        await browser.Page.Locator("#TagId").SelectOptionAsync(tag.TagId.ToString());
        await browser.Page.GetByRole(AriaRole.Button, new() { Name = "Add Tag" }).ClickAsync();
        await browser.Page.GetByRole(AriaRole.Tab, new() { Name = "Tags", Exact = false }).ClickAsync();
        await Assertions.Expect(browser.Page.Locator("#playerTags").GetByText("Trusted", new() { Exact = true })).ToBeVisibleAsync();
        await browser.Page.Locator("#playerTags").GetByRole(AriaRole.Link, new() { Name = "Remove tag" }).ClickAsync();
        await browser.Page.GetByRole(AriaRole.Button, new() { Name = "Remove Tag" }).ClickAsync();
        await browser.Page.GetByRole(AriaRole.Tab, new() { Name = "Tags", Exact = false }).ClickAsync();
        await Assertions.Expect(browser.Page.GetByText("No tags assigned to this player.")).ToBeVisibleAsync();
        Assert.Empty(assignments);
    }

    [Fact]
    public async Task AuthorizedUserCanAddAndDeleteProtectedName()
    {
        var player = new PlayerDtoBuilder().Build();
        var protectedNameId = Guid.NewGuid();
        var exists = false;
        var scenario = new PlayersDetailsScenario(player);
        scenario.RepositoryClient.Setup(x => x.Players.V1.GetPlayer(player.PlayerId, It.IsAny<PlayerEntityOptions>()))
            .ReturnsAsync(() =>
            {
                var builder = new PlayerDtoBuilder { PlayerId = player.PlayerId };
                if (exists)
                    builder.WithProtectedName("ReservedName", id: protectedNameId);
                return new ApiResult<PlayerDto>(HttpStatusCode.OK, new ApiResponse<PlayerDto>(builder.Build()));
            });
        scenario.RepositoryClient.Setup(x => x.Players.V1.CreateProtectedName(It.IsAny<CreateProtectedNameDto>()))
            .Callback<CreateProtectedNameDto>(_ => exists = true)
            .ReturnsAsync(new ApiResult(HttpStatusCode.Created));
        var name = JsonConvert.DeserializeObject<ProtectedNameDto>(JsonConvert.SerializeObject(new
        {
            protectedNameId,
            playerId = player.PlayerId,
            name = "ReservedName"
        }))!;
        scenario.RepositoryClient.Setup(x => x.Players.V1.GetProtectedName(protectedNameId))
            .ReturnsAsync(new ApiResult<ProtectedNameDto>(HttpStatusCode.OK, new ApiResponse<ProtectedNameDto>(name)));
        scenario.RepositoryClient.Setup(x => x.Players.V1.DeleteProtectedName(It.IsAny<DeleteProtectedNameDto>()))
            .Callback<DeleteProtectedNameDto>(_ => exists = false)
            .ReturnsAsync(new ApiResult(HttpStatusCode.OK));
        await using var browser = await BrowserFixture.CreateAsync(TestPrincipalProfiles.SeniorAdmin, scenario.ConfigureServices);
        await browser.Page.GotoAsync(new Uri(browser.Host.BaseAddress, $"/Players/Details/{player.PlayerId}").AbsoluteUri);
        await browser.Page.GetByRole(AriaRole.Tab, new() { Name = "Protected Names", Exact = false }).ClickAsync();
        await browser.Page.Locator("#protectedNames").GetByRole(AriaRole.Link, new() { Name = "Add Protected Name" }).ClickAsync();
        await browser.Page.GetByLabel("Protected Name", new() { Exact = true }).FillAsync("ReservedName");
        await browser.Page.GetByRole(AriaRole.Button, new() { Name = "Add Protected Name" }).ClickAsync();
        await Assertions.Expect(browser.Page).ToHaveURLAsync(new Regex($"/Players/Details/{player.PlayerId}$"));
        await browser.Page.GetByRole(AriaRole.Tab, new() { Name = "Protected Names", Exact = false }).ClickAsync();
        await Assertions.Expect(browser.Page.Locator("#protectedNames").GetByText("ReservedName", new() { Exact = true })).ToBeVisibleAsync();
        browser.Page.Dialog += (_, dialog) => _ = dialog.AcceptAsync();
        await browser.Page.Locator("#protectedNames").GetByRole(AriaRole.Link, new() { Name = "Delete" }).ClickAsync();
        await Assertions.Expect(browser.Page).ToHaveURLAsync(new Regex($"/Players/Details/{player.PlayerId}$"));
        await browser.Page.GetByRole(AriaRole.Tab, new() { Name = "Protected Names", Exact = false }).ClickAsync();
        await Assertions.Expect(browser.Page.GetByText("This player has no protected names.")).ToBeVisibleAsync();
        Assert.False(exists);
        scenario.RepositoryClient.Verify(x => x.Players.V1.CreateProtectedName(
            It.Is<CreateProtectedNameDto>(dto => dto.PlayerId == player.PlayerId && dto.Name == "ReservedName")), Times.Once);
        scenario.RepositoryClient.Verify(x => x.Players.V1.DeleteProtectedName(
            It.Is<DeleteProtectedNameDto>(dto => dto.ProtectedNameId == protectedNameId)), Times.Once);
    }

    [Fact]
    public async Task PlayerChatFilteringResetAndPagingKeepThePlayerScope()
    {
        var player = new PlayerDtoBuilder().Build();
        var scenario = new PlayersDetailsScenario(player);
        await using var browser = await BrowserFixture.CreateAsync(TestPrincipalProfiles.SeniorAdmin, scenario.ConfigureServices);
        var path = $"/ServerAdmin/GetPlayerChatLog/{player.PlayerId}";
        await browser.Page.RouteAsync("**/ServerAdmin/GetPlayerChatLog/**", async route =>
        {
            using var request = JsonDocument.Parse(route.Request.PostData!);
            var start = request.RootElement.GetProperty("start").GetInt32();
            var length = request.RootElement.GetProperty("length").GetInt32();
            var rows = Enumerable.Range(0, 12).Skip(start).Take(length).Select(index => new
            {
                timestamp = DateTime.UtcNow.AddMinutes(-index).ToString("O"),
                username = player.Username,
                playerId = player.PlayerId,
                chatType = "Say",
                message = $"Message-{index}",
                chatMessageId = Guid.NewGuid(),
                locked = true,
                gameServer = new { liveTitle = "Example server" }
            }).ToArray();
            await route.FulfillAsync(new()
            {
                ContentType = "application/json",
                Body = JsonSerializer.Serialize(new
                {
                    draw = request.RootElement.GetProperty("draw").GetInt32(),
                    start,
                    hasMore = start + rows.Length < 12,
                    data = rows
                })
            });
        });
        var initial = await browser.Page.RunAndWaitForResponseAsync(
            () => browser.Page.GotoAsync(new Uri(browser.Host.BaseAddress, $"/Players/Details/{player.PlayerId}").AbsoluteUri),
            response => new Uri(response.Url).AbsolutePath == path && response.Request.Method == "POST");
        Assert.True(initial.Ok);
        await browser.Page.GetByRole(AriaRole.Tab, new() { Name = "ChatLog", Exact = true }).ClickAsync();
        await Assertions.Expect(browser.Page.Locator("#dataTable_info")).ToHaveTextAsync("Showing 1 to 10");
        var next = await browser.Page.RunAndWaitForResponseAsync(
            () => browser.Page.Locator("#dataTable_next").ClickAsync(),
            response => new Uri(response.Url).AbsolutePath == path && response.Request.Method == "POST");
        using (var request = JsonDocument.Parse(next.Request.PostData!))
            Assert.Equal(10, request.RootElement.GetProperty("start").GetInt32());
        await Assertions.Expect(browser.Page.Locator("#dataTable_info")).ToHaveTextAsync("Showing 11 to 12");
        var locked = await browser.Page.RunAndWaitForResponseAsync(
            () => browser.Page.GetByRole(AriaRole.Combobox, new() { Name = "Locked", Exact = true }).SelectOptionAsync("true"),
            response => new Uri(response.Url).AbsolutePath == path && new Uri(response.Url).Query.Contains("lockedOnly=true", StringComparison.Ordinal));
        Assert.True(locked.Ok);
        var reset = await browser.Page.RunAndWaitForResponseAsync(
            () => browser.Page.GetByRole(AriaRole.Button, new() { Name = "Reset", Exact = true }).ClickAsync(),
            response => new Uri(response.Url).AbsolutePath.StartsWith("/ServerAdmin/", StringComparison.Ordinal) && response.Request.Method == "POST");
        Assert.Equal(path, new Uri(reset.Url).AbsolutePath);
        Assert.DoesNotContain("lockedOnly", new Uri(reset.Url).Query, StringComparison.Ordinal);
        using (var request = JsonDocument.Parse(reset.Request.PostData!))
            Assert.Equal(0, request.RootElement.GetProperty("start").GetInt32());
        await Assertions.Expect(browser.Page.GetByRole(AriaRole.Combobox, new() { Name = "Locked", Exact = true })).ToHaveValueAsync("");
    }
}
