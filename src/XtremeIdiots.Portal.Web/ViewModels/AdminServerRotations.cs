using System.Security.Cryptography;
using System.Text.Json;
using XtremeIdiots.Portal.Repository.Abstractions.Constants.V1;
using XtremeIdiots.Portal.Repository.Abstractions.Models.V1.MapRotations;
using XtremeIdiots.Portal.Repository.Abstractions.Models.V1.Maps;

namespace XtremeIdiots.Portal.Web.ViewModels;

public sealed class AssignedMapRotation
{
    public required MapRotationServerAssignmentDto Assignment { get; init; }
    public MapRotationDto? Rotation { get; init; }
    public List<PublicRotationMapDto> Maps { get; init; } = [];
    public bool? ConfigurationMatches { get; set; }
    public string ConfigurationEvidence { get; set; } = "Configuration evidence unavailable";
    public string Label => $"{Rotation?.Title ?? "Rotation metadata unavailable"} ({Assignment.ConfigVariableName ?? "Files only"})";
    public bool MetadataAvailable => Rotation is not null && Maps.All(map => !string.IsNullOrWhiteSpace(map.MapName));
}

public sealed class AdminServerRotations
{
    public bool AssignmentsAvailable { get; init; }
    public PublicServerRotationDto? EffectiveRotation { get; init; }
    public List<AssignedMapRotation> Assignments { get; init; } = [];
    public IReadOnlyDictionary<Guid, MapDto> Maps { get; init; } = new Dictionary<Guid, MapDto>();
    public Dictionary<string, bool> VerifiedMapFiles { get; } = new(StringComparer.OrdinalIgnoreCase);

    public IEnumerable<AssignedMapRotation> ActiveAssignments => Assignments.Where(item =>
        item.Assignment.Source == RotationSource.PortalManaged && item.Assignment.ActivationState == ActivationState.Active);

    public IEnumerable<AssignedMapRotation> Memberships(string mapName) => Assignments.Where(item =>
        item.Assignment.Source == RotationSource.PortalManaged &&
        item.Maps.Any(map => string.Equals(map.MapName, mapName, StringComparison.OrdinalIgnoreCase)));

    public bool MembershipsAvailable => AssignmentsAvailable && Assignments.All(item => item.MetadataAvailable);

    public string HealthSnapshot => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
    {
        AssignmentsAvailable,
        Assignments = Assignments.OrderBy(item => item.Assignment.MapRotationServerAssignmentId).Select(item => new
        {
            item.Assignment.MapRotationServerAssignmentId,
            item.Assignment.MapRotationId,
            item.Assignment.ConfigFilePath,
            item.Assignment.ConfigVariableName,
            item.MetadataAvailable,
            Version = item.Rotation?.Version,
            Maps = item.Maps.Select(map => new { map.MapName, map.GameMode })
        }),
        EffectiveMaps = EffectiveRotation?.Maps.Select(map => new { map.MapName, map.GameMode })
    })));

    public IEnumerable<PublicServerRotationDto> ActivePlaylists {
        get {
            foreach (var item in ActiveAssignments)
                yield return new PublicServerRotationDto
                {
                    MapRotationId = item.Assignment.MapRotationId,
                    MapRotationServerAssignmentId = item.Assignment.MapRotationServerAssignmentId,
                    RotationTitle = item.Rotation?.Title ?? "Rotation metadata unavailable",
                    Source = RotationSource.PortalManaged,
                    Maps = item.Maps
                };
            if (EffectiveRotation is { IsAvailable: true, Maps.Count: > 0 } effective && !ActiveAssignments.Any(item =>
                item.Assignment.MapRotationServerAssignmentId == effective.MapRotationServerAssignmentId))
                yield return effective;
        }
    }
}
