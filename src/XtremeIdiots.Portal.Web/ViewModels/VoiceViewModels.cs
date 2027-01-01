using XtremeIdiots.Portal.Repository.Abstractions.Models.V1.Voice;

namespace XtremeIdiots.Portal.Web.ViewModels;

public sealed record VoiceTreeViewModel(VoicePublicSnapshotDto Snapshot, VoiceSnapshotDto? Elevated = null)
{
    public IEnumerable<(VoicePublicChannelDto Channel, int Depth)> OrderedChannels()
    {
        var visited = new HashSet<long>();
        var children = Snapshot.Channels.ToLookup(c => c.ParentChannelId ?? 0);
        var roots = Snapshot.Channels.Where(c => c.ParentChannelId is null or 0 ||
            !Snapshot.Channels.Any(parent => parent.ChannelId == c.ParentChannelId));
        // Include orphaned/cyclic channels once without recursive rendering.
        foreach (var root in roots.OrderBy(c => c.Order).ThenBy(c => c.ChannelId).Concat(Snapshot.Channels))
        {
            var pending = new Stack<(VoicePublicChannelDto Channel, int Depth)>();
            pending.Push((root, 0));
            while (pending.TryPop(out var row))
            {
                if (!visited.Add(row.Channel.ChannelId))
                    continue;
                yield return row;
                foreach (var child in children[row.Channel.ChannelId].OrderByDescending(c => c.Order).ThenByDescending(c => c.ChannelId))
                    pending.Push((child, row.Depth + 1));
            }
        }
    }
}

public sealed record VoiceProfileViewModel(VoiceProfileDto Profile, VoiceSessionPageDto Sessions, int Skip);
