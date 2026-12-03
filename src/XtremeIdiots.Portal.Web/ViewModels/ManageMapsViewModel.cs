using XtremeIdiots.Portal.Integrations.Servers.Abstractions.Models.V1.Maps;
using XtremeIdiots.Portal.Repository.Abstractions.Models.V1.GameServers;
using XtremeIdiots.Portal.Repository.Abstractions.Models.V1.LiveStatus;
using XtremeIdiots.Portal.Repository.Abstractions.Models.V1.MapRotations;
using XtremeIdiots.Portal.Repository.Abstractions.Models.V1.Maps;

namespace XtremeIdiots.Portal.Web.ViewModels;

public class ManageMapsViewModel(GameServerDto gameServer)
{
    public GameServerDto GameServer { get; private set; } = gameServer;
    public GameServerLiveStatusDto? LiveStatus { get; set; }
    public List<MapDto> Maps { get; set; } = [];
    public List<ServerMapDto> ServerMaps { get; set; } = [];
    public bool HostMapsAvailable { get; set; }
    public AdminServerRotations RotationData { get; set; } = new();
    public PublicServerRotationDto? EffectiveRotation => RotationData.EffectiveRotation;
    public List<MapRotationServerAssignmentDto> RotationAssignments => RotationData.Assignments.Select(item => item.Assignment).ToList();
    public Dictionary<Guid, MapRotationDto> Rotations => RotationData.Assignments.Where(item => item.Rotation is not null)
        .Select(item => item.Rotation!).DistinctBy(rotation => rotation.MapRotationId).ToDictionary(rotation => rotation.MapRotationId);
}
