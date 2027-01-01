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
    }
}
