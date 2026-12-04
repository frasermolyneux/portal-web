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

    [Fact]
    public async Task Load_OptionalReadFailuresPreserveAvailableRotationsAndEffectivePlaylist()
    {
        var good = Assignment("scr_small_rotation", ActivationState.Active);
        var bad = Assignment("scr_med_rotation", ActivationState.Inactive);
        var effective = new PublicServerRotationDto { GameServerId = serverId, IsAvailable = true, Maps = [new() { MapName = "mp_live" }] };
        repository.Setup(x => x.MapRotations.V1.GetEffectiveServerRotation(serverId, It.IsAny<CancellationToken>())).ReturnsAsync(Ok(effective));
        repository.Setup(x => x.MapRotations.V1.GetServerAssignments(null, serverId, null, 0, 20, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Ok(new CollectionModel<MapRotationServerAssignmentDto>([good, bad])));
        repository.Setup(x => x.MapRotations.V1.GetMapRotation(good.MapRotationId, It.IsAny<CancellationToken>())).ReturnsAsync(Ok(Rotation(good.MapRotationId)));
        repository.Setup(x => x.MapRotations.V1.GetMapRotation(bad.MapRotationId, It.IsAny<CancellationToken>())).ThrowsAsync(new HttpRequestException("synthetic"));
        metadata.Setup(x => x.GetAsync(It.IsAny<IEnumerable<Guid>>(), It.IsAny<CancellationToken>())).ThrowsAsync(new HttpRequestException("synthetic"));

        var result = await Service.LoadAsync(serverId, CancellationToken.None);

        Assert.False(result.MembershipsAvailable);
        Assert.NotNull(result.Assignments[0].Rotation);
        Assert.Null(result.Assignments[1].Rotation);
        Assert.Equal(2, result.ActivePlaylists.Count());
        Assert.Same(effective, result.EffectiveRotation);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Load_EffectiveOrAssignmentsTransportFailure_PreservesOtherData(bool effectiveFails)
    {
        var assignment = Assignment("scr_small_rotation", ActivationState.Active);
        var effective = new PublicServerRotationDto { GameServerId = serverId, IsAvailable = true, Maps = [new() { MapName = "mp_live" }] };
        var effectiveRead = repository.Setup(x => x.MapRotations.V1.GetEffectiveServerRotation(serverId, It.IsAny<CancellationToken>()));
        var assignmentRead = repository.Setup(x => x.MapRotations.V1.GetServerAssignments(null, serverId, null, 0, 20, It.IsAny<CancellationToken>()));
        if (effectiveFails)
        {
            effectiveRead.ThrowsAsync(new HttpRequestException("synthetic"));
            assignmentRead.ReturnsAsync(Ok(new CollectionModel<MapRotationServerAssignmentDto>([assignment])));
        }
        else
        {
            effectiveRead.ReturnsAsync(Ok(effective));
            assignmentRead.ThrowsAsync(new HttpRequestException("synthetic"));
        }

        repository.Setup(x => x.MapRotations.V1.GetMapRotation(assignment.MapRotationId, It.IsAny<CancellationToken>())).ReturnsAsync(Ok(Rotation(assignment.MapRotationId)));
        metadata.Setup(x => x.GetAsync(It.IsAny<IEnumerable<Guid>>(), It.IsAny<CancellationToken>())).ReturnsAsync(new Dictionary<Guid, MapDto>());

        var result = await Service.LoadAsync(serverId, CancellationToken.None);

        Assert.Single(result.ActivePlaylists);
        Assert.Equal(effectiveFails, result.AssignmentsAvailable);
        Assert.Equal(!effectiveFails, result.EffectiveRotation is not null);
    }

    [Fact]
    public async Task Load_RequestCancellationPropagates()
    {
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        repository.Setup(x => x.MapRotations.V1.GetEffectiveServerRotation(serverId, cts.Token)).ThrowsAsync(new OperationCanceledException(cts.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Service.LoadAsync(serverId, cts.Token));
    }

    [Theory]
    [InlineData("path")]
    [InlineData("variable")]
    [InlineData("order")]
    [InlineData("duplicate")]
    [InlineData("mode")]
    public void HealthSnapshot_DetectsTargetAndOrderedPlaylistEditsWithStableAssignmentId(string edit)
    {
        var assignment = Assignment("custom_playlist", ActivationState.Active);
        var maps = new List<PublicRotationMapDto>
        {
            new() { MapName = "mp_first", GameMode = "war" }, new() { MapName = "mp_second", GameMode = "dm" }
        };
        var initial = new AdminServerRotations { Assignments = [new() { Assignment = assignment, Maps = maps.ToList() }] }.HealthSnapshot;
        if (edit == "path")
            assignment = assignment with { ConfigFilePath = "changed.cfg" };
        if (edit == "variable")
            assignment = assignment with { ConfigVariableName = "changed_playlist" };
        if (edit == "order")
            maps.Reverse();
        if (edit == "duplicate")
            maps.Add(maps[0]);
        if (edit == "mode")
            maps[0] = new() { MapName = maps[0].MapName, GameMode = "dm" };
        var changed = new AdminServerRotations { Assignments = [new() { Assignment = assignment, Maps = maps }] }.HealthSnapshot;
        Assert.NotEqual(initial, changed);
    }

    [Theory]
    [InlineData("set custom_playlist \"gametype war map mp_repeat gametype dm map mp_repeat\"", true)]
    [InlineData("  set custom_playlist \"gametype war map mp_repeat gametype dm map mp_repeat\"", true)]
    [InlineData("set custom_playlist \"gametype war map mp_repeat\"\nset custom_playlist_1 \"gametype dm map mp_repeat\"", false)]
    [InlineData("set custom_playlist \"gametype war map mp_repeat\"\n//set custom_playlist_1 \"gametype dm map mp_repeat\"", false)]
    [InlineData("set custom_playlist \"gametype war map mp_repeat gametype dm map mp_repeat\"\n//set custom_playlist_1 \"map mp_other\"", true)]
    [InlineData("set custom_playlist \"gametype war map mp_repeat gametype dm map mp_repeat\"\nset custom_playlist_1 \"map mp_other\"", true)]
    [InlineData("set custom_playlist \"gametype dm map mp_repeat gametype war map mp_repeat\"", false)]
    [InlineData("//set custom_playlist \"gametype war map mp_repeat gametype dm map mp_repeat\"", false)]
    [InlineData("set custom_playlist \"gametype war map mp_repeat gametype dm map mp_repeat\"\nset custom_playlist \"map mp_other\"", false)]
    [InlineData("set custom_playlist \"gametype war map mp_repeat gametype dm map mp_repeat\"\nset custom_playlist \"\"", false)]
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

    [Theory]
    [InlineData("set sv_maprotation \"gametype war map mp_repeat\"\nset sv_maprotation_1 \"gametype dm map mp_repeat\"", true)]
    [InlineData("set sv_maprotation \"gametype war map mp_repeat\"\nset sv_maprotation_1 \"gametype dm map mp_repeat\"\nset sv_maprotation_1 \"\"", false)]
    [InlineData("set sv_maprotation \"gametype war map mp_repeat\"\n//set sv_maprotation_1 \"gametype dm map mp_repeat\"", false)]
    public async Task Health_StandardContinuationEvidence(string content, bool matches)
    {
        var assignment = Assignment("sv_maprotation", ActivationState.Active);
        var item = new AssignedMapRotation
        {
            Assignment = assignment, Rotation = Rotation(assignment.MapRotationId),
            Maps = [new() { MapName = "mp_repeat", GameMode = "war" }, new() { MapName = "mp_repeat", GameMode = "dm" }]
        };
        servers.Setup(x => x.Config.V1.GetConfigFile(serverId, "rotations.cfg", It.IsAny<CancellationToken>()))
            .ReturnsAsync(Ok(new ConfigFileContentDto("rotations.cfg", content)));

        await Service.CheckHealthAsync(serverId, GameType.CallOfDuty5, new AdminServerRotations { Assignments = [item] }, CancellationToken.None);

        Assert.Equal(matches, item.ConfigurationMatches);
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
