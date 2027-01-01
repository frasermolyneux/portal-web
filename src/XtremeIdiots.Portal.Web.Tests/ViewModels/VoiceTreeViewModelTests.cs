using XtremeIdiots.Portal.Repository.Abstractions.Models.V1.Voice;
using XtremeIdiots.Portal.Web.ViewModels;

namespace XtremeIdiots.Portal.Web.Tests.ViewModels;

public sealed class VoiceTreeViewModelTests
{
    [Fact]
    public void OrdersSiblingsAndPreservesOrphansAndCyclesExactlyOnce()
    {
        var model = new VoiceTreeViewModel(new VoicePublicSnapshotDto
        {
            Channels = [
                new() { ChannelId = 3, ParentChannelId = 1, Order = 2 },
                new() { ChannelId = 2, ParentChannelId = 1, Order = 1 },
                new() { ChannelId = 1, Order = 0 },
                new() { ChannelId = 4, ParentChannelId = 99, Order = 3 },
                new() { ChannelId = 5, ParentChannelId = 6 },
                new() { ChannelId = 6, ParentChannelId = 5 }
            ]
        });
        var rows = model.OrderedChannels().ToArray();
        Assert.Equal([1L, 2L, 3L, 4L, 5L, 6L], rows.Select(r => r.Channel.ChannelId));
        Assert.Equal([0, 1, 1, 0, 0, 1], rows.Select(r => r.Depth));

        var tree = model.ChannelTree();
        Assert.Equal([1L, 4L, 5L], tree.Select(n => n.Channel.ChannelId));
        Assert.Equal([2L, 3L], tree[0].Children.Select(n => n.Channel.ChannelId));
        Assert.Equal(6L, Assert.Single(tree[2].Children).Channel.ChannelId);
    }

    [Theory]
    [InlineData("[cspacer]Clan", "Clan", VoiceSpacerAlignment.Centre)]
    [InlineData("[rspacer2]Clan", "Clan", VoiceSpacerAlignment.Right)]
    [InlineData("[lspacer]Clan", "Clan", VoiceSpacerAlignment.Left)]
    [InlineData("[*spacer0]-=", "-=", VoiceSpacerAlignment.Repeat)]
    [InlineData("[spacer1]---", "---", VoiceSpacerAlignment.Repeat)]
    [InlineData("[spacer]Welcome", "Welcome", VoiceSpacerAlignment.Left)]
    public void ParsesTeamSpeakSpacerFormatting(string name, string text, VoiceSpacerAlignment alignment)
    {
        Assert.Equal(new VoiceSpacer(text, alignment), VoiceSpacer.Parse(name));
    }

    [Fact]
    public void OnlyTopLevelSpacerChannelsAreFormatted()
    {
        Assert.NotNull(new VoiceChannelNode(new() { Name = "[cspacer]A", IsSpacer = true }).Spacer);
        Assert.Null(new VoiceChannelNode(new() { Name = "[cspacer]A", IsSpacer = true, ParentChannelId = 1 }).Spacer);
        Assert.Null(new VoiceChannelNode(new() { Name = "[cspacer]A" }).Spacer);
        Assert.Null(VoiceSpacer.Parse("Lobby"));
    }
}
