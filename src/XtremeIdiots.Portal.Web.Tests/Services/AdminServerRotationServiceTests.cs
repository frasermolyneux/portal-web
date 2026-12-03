using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using MX.Api.Abstractions;
using Newtonsoft.Json;
using System.Net;
using XtremeIdiots.Portal.Integrations.Servers.Abstractions.Models.V1.Config;
using XtremeIdiots.Portal.Integrations.Servers.Abstractions.Models.V1.Maps;
using XtremeIdiots.Portal.Integrations.Servers.Api.Client.V1;
using XtremeIdiots.Portal.Repository.Abstractions.Constants.V1;
using XtremeIdiots.Portal.Repository.Abstractions.Models.V1.MapRotations;
using XtremeIdiots.Portal.Repository.Abstractions.Models.V1.Maps;
using XtremeIdiots.Portal.Repository.Api.Client.V1;
using XtremeIdiots.Portal.Web.Services;
using XtremeIdiots.Portal.Web.ViewModels;

namespace XtremeIdiots.Portal.Web.Tests.Services;

public sealed class AdminServerRotationServiceTests : IDisposable
{
    private readonly Guid serverId = Guid.NewGuid();
    private readonly Guid mapId = Guid.NewGuid();
    private readonly Mock<IRepositoryApiClient> repository = new() { DefaultValue = DefaultValue.Mock };
    private readonly Mock<IServersApiClient> servers = new() { DefaultValue = DefaultValue.Mock };
    private readonly Mock<IMapMetadataService> metadata = new();
    private readonly DependencyReadCoordinator coordinator = new();

    private AdminServerRotationService Service => new(repository.Object, servers.Object, metadata.Object,
        coordinator, NullLogger<AdminServerRotationService>.Instance);

    [Fact]
    public async Task Load_IncludesAllAssignmentPagesAndMemberships_WithoutInferringLivePlaylist()
    {
        var first = Assignment("scr_small_rotation", ActivationState.Active);
        var second = Assignment("custom_rotation", ActivationState.Active);
        var inactive = Assignment("scr_med_rotation", ActivationState.Inactive);
        var removed = Assignment("scr_large_rotation", ActivationState.Active) with { DeploymentState = DeploymentState.Removed };
        var page = Enumerable.Range(0, 17).Select(_ => Assignment("files", ActivationState.Inactive)).ToList();
        page.AddRange([first, second, inactive]);
        repository.Setup(x => x.MapRotations.V1.GetServerAssignments(null, serverId, null, 0, 20, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Ok(new CollectionModel<MapRotationServerAssignmentDto>(page)));
        repository.Setup(x => x.MapRotations.V1.GetServerAssignments(null, serverId, null, 20, 20, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Ok(new CollectionModel<MapRotationServerAssignmentDto>([Assignment("custom_extra", ActivationState.Inactive), removed])));
        repository.Setup(x => x.MapRotations.V1.GetMapRotation(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Guid id, CancellationToken _) => Ok(Rotation(id)));
        repository.Setup(x => x.MapRotations.V1.GetEffectiveServerRotation(serverId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Ok(new PublicServerRotationDto { GameServerId = serverId, ManagedVariants = [] }));
        metadata.Setup(x => x.GetAsync(It.IsAny<IEnumerable<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Dictionary<Guid, MapDto>());

        var result = await Service.LoadAsync(serverId, CancellationToken.None);

        Assert.True(result.MembershipsAvailable);
        Assert.Equal(21, result.Assignments.Count);
        Assert.Equal(2, result.ActivePlaylists.Count());
        Assert.Equal(21, result.Memberships("MP_REPEAT").Count());
        var maps = result.ActivePlaylists.First().Maps;
        Assert.Equal(["mp_repeat", "mp_repeat"], maps.Select(map => map.MapName));
        Assert.Equal(["war", "dm"], maps.Select(map => map.GameMode));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Load_UnavailableAssignmentsOrMetadata_DoesNotProveAbsentMembership(bool assignmentAvailable)
    {
        var assignment = Assignment("custom_playlist", ActivationState.Active);
        repository.Setup(x => x.MapRotations.V1.GetServerAssignments(null, serverId, null, 0, 20, It.IsAny<CancellationToken>()))
            .ReturnsAsync(assignmentAvailable ? Ok(new CollectionModel<MapRotationServerAssignmentDto>([assignment]))
                : new ApiResult<CollectionModel<MapRotationServerAssignmentDto>>(HttpStatusCode.ServiceUnavailable));
        var result = await Service.LoadAsync(serverId, CancellationToken.None);
        Assert.False(result.MembershipsAvailable);
        Assert.Equal(assignmentAvailable ? 1 : 0, result.ActivePlaylists.Count());
    }

    [Fact]
    public async Task Load_BlankEntryModeInheritsDefaultAndMissingMapNamesRemainUnknown()
    {
        var assignment = Assignment("custom_playlist", ActivationState.Active);
        var rotation = Rotation(assignment.MapRotationId);
        rotation = rotation with
        {
            MapRotationMaps = [rotation.MapRotationMaps[0] with { GameMode = " ", MapName = "" }]
        };
        repository.Setup(x => x.MapRotations.V1.GetServerAssignments(null, serverId, null, 0, 20, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Ok(new CollectionModel<MapRotationServerAssignmentDto>([assignment])));
        repository.Setup(x => x.MapRotations.V1.GetMapRotation(assignment.MapRotationId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Ok(rotation));
        metadata.Setup(x => x.GetAsync(It.IsAny<IEnumerable<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Dictionary<Guid, MapDto>());

        var result = await Service.LoadAsync(serverId, CancellationToken.None);

        Assert.False(result.MembershipsAvailable);
        Assert.Equal("dm", Assert.Single(Assert.Single(result.ActivePlaylists).Maps).GameMode);
    }

    [Theory]
    [InlineData("set custom_playlist \"gametype war map mp_repeat gametype dm map mp_repeat\"", true)]
    [InlineData("set custom_playlist \"gametype war map mp_repeat\"\nset custom_playlist_1 \"gametype dm map mp_repeat\"", true)]
    [InlineData("set custom_playlist \"gametype war map mp_repeat\"\n//set custom_playlist_1 \"gametype dm map mp_repeat\"", false)]
    [InlineData("set custom_playlist \"gametype war map mp_repeat\"\nset custom_playlist_1 \"gametype dm map mp_repeat\"\nset custom_playlist_1 \"\"", false)]
    [InlineData("set custom_playlist \"gametype war map mp_repeat gametype dm map mp_repeat\"\n//set custom_playlist_1 \"map mp_other\"", true)]
    [InlineData("set custom_playlist \"gametype dm map mp_repeat gametype war map mp_repeat\"", false)]
    [InlineData("//set custom_playlist \"gametype war map mp_repeat gametype dm map mp_repeat\"", false)]
    [InlineData("set custom_playlist \"gametype war map mp_repeat gametype dm map mp_repeat\"\nset custom_playlist \"map mp_other\"", false)]
    public async Task Health_ComparesActualCustomTargetIncludingOrderModesAndDuplicates(string content, bool matches)
    {
        var assignment = Assignment("custom_playlist", ActivationState.Active);
        var item = new AssignedMapRotation
        {
            Assignment = assignment,
            Rotation = Rotation(assignment.MapRotationId),
            Maps = [new() { MapName = "mp_repeat", GameMode = "war" }, new() { MapName = "mp_repeat", GameMode = "dm" }]
        };
        var rotations = new AdminServerRotations { Assignments = [item] };
        servers.Setup(x => x.Config.V1.GetConfigFile(serverId, "rotations.cfg", It.IsAny<CancellationToken>()))
            .ReturnsAsync(Ok(new ConfigFileContentDto("rotations.cfg", content)));
        servers.Setup(x => x.Maps.V1.VerifyServerMaps(serverId, It.IsAny<List<string>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Ok(new MapVerificationCollectionDto([new MapVerificationResultDto("mp_repeat", true)])));

        await Service.CheckHealthAsync(serverId, GameType.CallOfDuty5, rotations, CancellationToken.None);

        Assert.Equal(matches, item.ConfigurationMatches);
        Assert.True(rotations.VerifiedMapFiles["mp_repeat"]);
        servers.Verify(x => x.Maps.V1.VerifyServerMaps(serverId,
            It.Is<List<string>>(names => names.SequenceEqual(new[] { "mp_repeat" })), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Health_SharedConfigChecksEachVariableIndependently_AndDoesNotUseSyncedAsProof()
    {
        var first = Assignment("scr_small_rotation", ActivationState.Active);
        var second = Assignment("scr_med_rotation", ActivationState.Active);
        var rotations = new AdminServerRotations
        {
            Assignments = new[] { first, second }.Select(assignment => new AssignedMapRotation
            {
                Assignment = assignment, Rotation = Rotation(assignment.MapRotationId),
                Maps = [new() { MapName = "mp_repeat", GameMode = "dm" }]
            }).ToList()
        };
        servers.Setup(x => x.Config.V1.GetConfigFile(serverId, "rotations.cfg", It.IsAny<CancellationToken>()))
            .ReturnsAsync(Ok(new ConfigFileContentDto("rotations.cfg",
                "set scr_small_rotation \"gametype dm map mp_repeat\"\nset scr_med_rotation \"gametype dm map mp_other\"")));
        servers.Setup(x => x.Maps.V1.VerifyServerMaps(serverId, It.IsAny<List<string>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Ok(new MapVerificationCollectionDto([new MapVerificationResultDto("mp_repeat", false)])));

        await Service.CheckHealthAsync(serverId, GameType.CallOfDuty5, rotations, CancellationToken.None);

        Assert.True(rotations.Assignments[0].ConfigurationMatches);
        Assert.False(rotations.Assignments[1].ConfigurationMatches);
        Assert.False(rotations.VerifiedMapFiles["mp_repeat"]);
        servers.Verify(x => x.Config.V1.GetConfigFile(serverId, "rotations.cfg", It.IsAny<CancellationToken>()), Times.Once);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Health_UnavailableEvidenceRemainsUnknown(bool throws)
    {
        var assignment = Assignment("custom_playlist", ActivationState.Active);
        var item = new AssignedMapRotation
        {
            Assignment = assignment, Rotation = Rotation(assignment.MapRotationId),
            Maps = [new() { MapName = "mp_repeat", GameMode = "dm" }]
        };
        var rotations = new AdminServerRotations { Assignments = [item] };
        var config = servers.Setup(x => x.Config.V1.GetConfigFile(serverId, "rotations.cfg", It.IsAny<CancellationToken>()));
        var files = servers.Setup(x => x.Maps.V1.VerifyServerMaps(serverId, It.IsAny<List<string>>(), It.IsAny<CancellationToken>()));
        if (throws)
        {
            config.ThrowsAsync(new HttpRequestException("synthetic transport failure"));
            files.ThrowsAsync(new HttpRequestException("synthetic transport failure"));
        }
        else
        {
            config.ReturnsAsync(new ApiResult<ConfigFileContentDto>(HttpStatusCode.BadGateway));
            files.ReturnsAsync(new ApiResult<MapVerificationCollectionDto>(HttpStatusCode.BadGateway));
        }

        await Service.CheckHealthAsync(serverId, GameType.CallOfDuty5, rotations, CancellationToken.None);

        Assert.Null(item.ConfigurationMatches);
        Assert.Empty(rotations.VerifiedMapFiles);
        Assert.Contains("unavailable", item.ConfigurationEvidence);
    }

    private MapRotationServerAssignmentDto Assignment(string variable, ActivationState activation) => new(
        Guid.NewGuid(), Guid.NewGuid(), serverId, DeploymentState.Synced, activation, 1, 1, "rotations.cfg", variable,
        null, null, DateTime.UtcNow, DateTime.UtcNow, null);

    private MapRotationDto Rotation(Guid id) => JsonConvert.DeserializeObject<MapRotationDto>(JsonConvert.SerializeObject(new
    {
        MapRotationId = id,
        Title = "Assigned playlist",
        GameType = GameType.CallOfDuty5,
        GameMode = "dm",
        Version = 1,
        MapRotationMaps = new[]
        {
            new { MapId = mapId, MapName = "mp_repeat", GameMode = "dm", SortOrder = 2 },
            new { MapId = mapId, MapName = "mp_repeat", GameMode = "war", SortOrder = 1 }
        }
    }))!;

    private static ApiResult<T> Ok<T>(T data) => new(HttpStatusCode.OK, new ApiResponse<T>(data));

    public void Dispose() => coordinator.Dispose();
}
