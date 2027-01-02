using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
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

    public IReadOnlyList<VoiceChannelNode> ChannelTree()
    {
        var roots = new List<VoiceChannelNode>();
        var path = new List<VoiceChannelNode>();
        foreach (var (channel, depth) in OrderedChannels())
        {
            var node = new VoiceChannelNode(channel);
            path.RemoveRange(depth, path.Count - depth);
            (depth == 0 ? roots : path[depth - 1].Children).Add(node);
            path.Add(node);
        }

        return roots;
    }
}

public static class VoiceIcons
{
    public const string Route = "/api/integration/v1/voice/icons";

    public static string? Path(long? iconId)
    {
        return iconId is { } id ? $"{Route}/{id}" : null;
    }
}

/// <summary>Public feed channel: the repository allowlist with the icon ID replaced by a URL consumers can load.</summary>
public sealed record VoiceFeedChannel(long ChannelId, long? ParentChannelId, long Order, string Name, bool IsSpacer,
    bool PasswordProtected, [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? IconUrl);

public sealed record VoiceChannelNode(VoicePublicChannelDto Channel)
{
    public List<VoiceChannelNode> Children { get; } = [];

    /// <summary>TeamSpeak channel icon; a glyph is shown when absent.</summary>
    public string? IconUrl => VoiceIcons.Path(Channel.IconId);

    public VoiceSpacer? Spacer => Channel.IsSpacer && Channel.ParentChannelId is null or 0
        ? VoiceSpacer.Parse(Channel.Name)
        : null;
}

public enum VoiceSpacerAlignment
{
    Left,
    Centre,
    Right,
    Repeat
}

/// <summary>TeamSpeak renders top-level "[xspacerN]text" channels as layout text.</summary>
public sealed partial record VoiceSpacer(string Text, VoiceSpacerAlignment Alignment)
{
    private const int RepeatedLength = 200;

    public string DisplayText => Alignment != VoiceSpacerAlignment.Repeat || Text.Length == 0
        ? Text
        : string.Concat(Enumerable.Repeat(Text, (RepeatedLength + Text.Length - 1) / Text.Length));

    public static VoiceSpacer? Parse(string name)
    {
        var match = SpacerName().Match(name);
        if (!match.Success)
            return null;

        var text = match.Groups["text"].Value;
        var alignment = match.Groups["align"].Value.ToUpperInvariant() switch
        {
            "C" => VoiceSpacerAlignment.Centre,
            "R" => VoiceSpacerAlignment.Right,
            "*" => VoiceSpacerAlignment.Repeat,
            "L" => VoiceSpacerAlignment.Left,
            // Without an alignment, TeamSpeak draws these as full-width lines.
            _ => text is "---" or "___" or "..." or "-.-" or "-.." ? VoiceSpacerAlignment.Repeat : VoiceSpacerAlignment.Left
        };
        return new VoiceSpacer(text, alignment);
    }

    [GeneratedRegex(@"^\[(?<align>[lrc*])?spacer[^\]]*\](?<text>.*)$", RegexOptions.IgnoreCase)]
    private static partial Regex SpacerName();
}

public sealed record VoiceChannelNodeViewModel(VoiceTreeViewModel Tree, VoiceChannelNode Node);

public sealed record VoiceProfileViewModel(VoiceProfileDto Profile, VoiceSessionPageDto Sessions, int Skip);
