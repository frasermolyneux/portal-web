using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using MX.Api.Abstractions;
using System.Net;
using XtremeIdiots.Portal.Repository.Abstractions.Constants.V1;
using XtremeIdiots.Portal.Repository.Abstractions.Models.V1.Analytics.Maps;
using XtremeIdiots.Portal.Repository.Abstractions.Models.V1.LiveStatus;
using XtremeIdiots.Portal.Repository.Abstractions.Models.V1.MapRotations;
using XtremeIdiots.Portal.Repository.Abstractions.Models.V1.Maps;
using XtremeIdiots.Portal.Repository.Api.Client.V1;
using XtremeIdiots.Portal.Web.Extensions;
using XtremeIdiots.Portal.Web.Services;

namespace XtremeIdiots.Portal.Web.Tests.Services;

public sealed class MapExperienceServiceTests : IDisposable
{
    private readonly MemoryCache cache = new(new MemoryCacheOptions());
    private readonly DependencyReadCoordinator coordinator = new();
    private readonly Mock<IRepositoryApiClient> repository = new() { DefaultValue = DefaultValue.Mock };
    private readonly ServiceProvider services;

    public MapExperienceServiceTests()
    {
        services = new ServiceCollection().AddSingleton(repository.Object).BuildServiceProvider();
    }

    private MapExperienceService CreateService()
    {
        return new(repository.Object, cache, coordinator, services.GetRequiredService<IServiceScopeFactory>());
    }

    [Fact]
    public async Task Rotations_ExcludeVoiceFromRawAndBrowsableCachedSnapshots()
    {
        var id = Guid.NewGuid();
        repository.Setup(r => r.MapRotations.V1.GetPublicServerRotations(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<PublicServerRotationsDto>(HttpStatusCode.OK,
                new ApiResponse<PublicServerRotationsDto>(new PublicServerRotationsDto
                {
                    Servers =
                    [
                        new() { GameServerId = Guid.NewGuid(), GameType = GameType.TeamSpeak3, Maps = [new() { MapName = "mp_voice" }] },
                        new() { GameServerId = id, GameType = GameType.CallOfDuty4, Maps = [new() { MapName = "mp_game" }] }
                    ]
                })));
        repository.Setup(r => r.LiveStatus.V1.GetAllGameServerLiveStatuses(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<CollectionModel<GameServerLiveStatusDto>>(HttpStatusCode.ServiceUnavailable));
        var service = CreateService();

        Assert.Equal(id, Assert.Single((await service.Rotations(CancellationToken.None)).Servers).GameServerId);
        Assert.Equal(id, Assert.Single((await service.BrowsableRotations(CancellationToken.None)).Servers).GameServerId);
        repository.Verify(r => r.MapRotations.V1.GetPublicServerRotations(It.IsAny<CancellationToken>()), Times.Once);
    }

    [Theory]
    [InlineData("^2Public ^1name", "Public name")]
    [InlineData("^2", "Backend name")]
    [InlineData("^7   ", "Backend name")]
    public async Task Rotations_UsePlainPublicNames_WithoutChangingCachedServerIdentity(string liveTitle, string expectedTitle)
    {
        var id = Guid.NewGuid();
        repository.Setup(r => r.MapRotations.V1.GetPublicServerRotations(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<PublicServerRotationsDto>(HttpStatusCode.OK,
                new ApiResponse<PublicServerRotationsDto>(new PublicServerRotationsDto
                {
                    Servers = [new() { GameServerId = id, Title = "Backend name", GameType = GameType.CallOfDuty4x,
                        Maps = [new() { MapName = "mp_custom" }] }]
                })));
        var live = Newtonsoft.Json.JsonConvert.DeserializeObject<GameServerLiveStatusDto>(
            Newtonsoft.Json.JsonConvert.SerializeObject(new { ServerId = id, Title = liveTitle }))!;
        repository.Setup(r => r.LiveStatus.V1.GetAllGameServerLiveStatuses(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<CollectionModel<GameServerLiveStatusDto>>(HttpStatusCode.OK,
                new ApiResponse<CollectionModel<GameServerLiveStatusDto>>(new CollectionModel<GameServerLiveStatusDto>([live]))));
        var service = CreateService();
        var server = Assert.Single((await service.BrowsableRotations(CancellationToken.None)).Servers);
        Assert.Equal(expectedTitle, server.Title);
        Assert.Equal(id, server.GameServerId);
        Assert.Equal(GameType.CallOfDuty4x, server.GameType);
        Assert.Same(server, Assert.Single((await service.Rotations(CancellationToken.None)).Servers));
        repository.Verify(r => r.LiveStatus.V1.GetAllGameServerLiveStatuses(It.IsAny<CancellationToken>()), Times.Once);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Rotations_StillLoadWhenOptionalLiveNamesAreUnavailable(bool throws)
    {
        repository.Setup(r => r.MapRotations.V1.GetPublicServerRotations(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<PublicServerRotationsDto>(HttpStatusCode.OK,
                new ApiResponse<PublicServerRotationsDto>(new PublicServerRotationsDto
                {
                    Servers = [new() { GameServerId = Guid.NewGuid(), Title = "^2Fallback name" }]
                })));
        var setup = repository.Setup(r => r.LiveStatus.V1.GetAllGameServerLiveStatuses(It.IsAny<CancellationToken>()));
        if (throws)
            setup.ThrowsAsync(new HttpRequestException("Live names unavailable"));
        else
            setup.ReturnsAsync(new ApiResult<CollectionModel<GameServerLiveStatusDto>>(HttpStatusCode.ServiceUnavailable));
        var service = CreateService();
        Assert.Equal("Fallback name", Assert.Single((await service.Rotations(CancellationToken.None)).Servers).Title);
    }

    [Fact]
    public void RotationSelection_PreservesLegacyRotationAlongsideManagedVariants()
    {
        var assignmentId = Guid.NewGuid();
        var rotationId = Guid.NewGuid();
        var server = new PublicServerRotationDto
        {
            Maps = [new() { MapName = "mp_observed" }],
            IsObservedHistory = true,
            Source = RotationSource.ServerObserved,
            ObservedAt = DateTime.UtcNow,
            ManagedVariants = [new()
            {
                MapRotationId = rotationId, MapRotationServerAssignmentId = assignmentId,
                RotationTitle = "Small", ConfigVariableName = "scr_small_rotation",
                Maps = [new() { MapName = "mp_small" }]
            }]
        };
        Assert.Same(server, server.SelectPublicRotation(null));
        Assert.Equal("mp_observed", Assert.Single(server.SelectPublicRotation(null)!.Maps).MapName);
        var selected = server.SelectPublicRotation(assignmentId)!;
        Assert.Equal("mp_small", Assert.Single(selected.Maps).MapName);
        Assert.Equal(rotationId, selected.MapRotationId);
        Assert.Equal(assignmentId, selected.MapRotationServerAssignmentId);
        Assert.Equal(RotationSource.PortalManaged, selected.Source);
        Assert.False(selected.IsObservedHistory);
        Assert.Null(selected.ObservedAt);
        Assert.Empty(selected.ManagedVariants);
        Assert.Null(server.SelectPublicRotation(Guid.NewGuid()));
        Assert.True(server.IsObservedHistory);
    }

    [Fact]
    public async Task CatalogueGames_ObserveFirstMapAdded_AndLastMapRemoved()
    {
        static ApiResult<MapGamesDto> Games(params GameType[] games)
        {
            return new(HttpStatusCode.OK,
            new ApiResponse<MapGamesDto>(new MapGamesDto { Games = [.. games] }));
        }

        repository.SetupSequence(r => r.Maps.V1.GetMapGames(It.IsAny<CancellationToken>()))
            .ReturnsAsync(Games())
            .ReturnsAsync(Games(GameType.CallOfDuty4))
            .ReturnsAsync(Games());
        var service = CreateService();
        Assert.Empty((await service.Games(CancellationToken.None)).Games);
        Assert.Equal(GameType.CallOfDuty4, Assert.Single((await service.Games(CancellationToken.None)).Games));
        Assert.Empty((await service.Games(CancellationToken.None)).Games);
    }

    [Fact]
    public async Task Rotations_FallBackWhenLiveNamesReachTheirOwnDeadline()
    {
        repository.Setup(r => r.MapRotations.V1.GetPublicServerRotations(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<PublicServerRotationsDto>(HttpStatusCode.OK,
                new ApiResponse<PublicServerRotationsDto>(new PublicServerRotationsDto
                {
                    Servers = [new() { Title = "Fallback name" }]
                })));
        var names = new TaskCompletionSource<ApiResult<CollectionModel<GameServerLiveStatusDto>>>(TaskCreationOptions.RunContinuationsAsynchronously);
        repository.Setup(r => r.LiveStatus.V1.GetAllGameServerLiveStatuses(It.IsAny<CancellationToken>()))
            .Returns((CancellationToken ct) => names.Task.WaitAsync(ct));
        var service = CreateService();
        Assert.Equal("Fallback name", Assert.Single((await service.Rotations(CancellationToken.None)).Servers).Title);
    }

    [Fact]
    public async Task Rotations_PropagateActualRequestCancellation()
    {
        using var request = new CancellationTokenSource();
        repository.Setup(r => r.MapRotations.V1.GetPublicServerRotations(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<PublicServerRotationsDto>(HttpStatusCode.OK,
                new ApiResponse<PublicServerRotationsDto>(new PublicServerRotationsDto())));
        repository.Setup(r => r.LiveStatus.V1.GetAllGameServerLiveStatuses(It.IsAny<CancellationToken>()))
            .Returns(async (CancellationToken ct) =>
            {
                await request.CancelAsync();
                return await Task.FromCanceled<ApiResult<CollectionModel<GameServerLiveStatusDto>>>(ct);
            });
        var service = CreateService();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.Rotations(request.Token));
    }

    [Fact]
    public async Task DownloadPreviews_CoalesceConcurrentReads_AndNeverCacheFailures()
    {
        var service = CreateService();
        var id = Guid.NewGuid();
        var server = new PublicServerRotationDto { GameServerId = id };
        var calls = 0;
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task<ApiResult<PublicServerRotationDto>> Read(CancellationToken ct)
        {
            if (++calls == 1)
                return new ApiResult<PublicServerRotationDto>(HttpStatusCode.ServiceUnavailable);
            await gate.Task.WaitAsync(ct);
            return new ApiResult<PublicServerRotationDto>(HttpStatusCode.OK,
                new ApiResponse<PublicServerRotationDto>(new PublicServerRotationDto { GameServerId = id }));
        }

        Assert.False((await service.DownloadPreview(server, Read, CancellationToken.None)).IsSuccess);
        var first = service.DownloadPreview(server, Read, CancellationToken.None);
        var second = service.DownloadPreview(server, Read, CancellationToken.None);
        gate.SetResult();
        await Task.WhenAll(first, second);
        var cached = await service.DownloadPreview(server, Read, CancellationToken.None);
        Assert.True(cached.IsSuccess);
        Assert.Equal(id, cached.Result!.Data!.GameServerId);
        Assert.InRange(calls, 1, 2);
    }

    [Fact]
    public async Task CatalogueGames_ShareOnlyInFlightReads_AcrossRequests()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        repository.Setup(r => r.Maps.V1.GetMapGames(It.IsAny<CancellationToken>()))
            .Returns(async (CancellationToken ct) =>
            {
                calls++;
                await gate.Task.WaitAsync(ct);
                return new ApiResult<MapGamesDto>(HttpStatusCode.OK, new ApiResponse<MapGamesDto>(
                    new MapGamesDto { Games = [GameType.CallOfDuty4] }));
            });
        var service = CreateService();
        var otherRequest = CreateService();
        using var cancelled = new CancellationTokenSource();
        var first = service.Games(cancelled.Token);
        var second = otherRequest.Games(CancellationToken.None);
        await cancelled.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
        Assert.Equal(1, calls);
        gate.SetResult();
        Assert.Single((await second).Games);
        Assert.Single((await service.Games(CancellationToken.None)).Games);
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task CatalogueGames_OwnDependenciesUntilSharedReadCompletes_AfterOriginatingRequestDisposal()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var disposedClients = 0;
        using var provider = new ServiceCollection().AddScoped(_ =>
        {
            var client = new Mock<IRepositoryApiClient> { DefaultValue = DefaultValue.Mock };
            var disposed = false;
            client.As<IDisposable>().Setup(c => c.Dispose()).Callback(() =>
            {
                disposed = true;
                Interlocked.Increment(ref disposedClients);
            });
            client.Setup(c => c.Maps.V1.GetMapGames(It.IsAny<CancellationToken>()))
                .Returns(async (CancellationToken ct) =>
                {
                    entered.TrySetResult();
                    await gate.Task.WaitAsync(ct);
                    Assert.False(disposed);
                    return new ApiResult<MapGamesDto>(HttpStatusCode.OK,
                        new ApiResponse<MapGamesDto>(new MapGamesDto { Games = [GameType.CallOfDuty4] }));
                });
            return client.Object;
        }).BuildServiceProvider();
        var factory = provider.GetRequiredService<IServiceScopeFactory>();
        using var firstScope = provider.CreateScope();
        using var secondScope = provider.CreateScope();
        var firstService = new MapExperienceService(firstScope.ServiceProvider.GetRequiredService<IRepositoryApiClient>(),
            cache, coordinator, factory);
        var secondService = new MapExperienceService(secondScope.ServiceProvider.GetRequiredService<IRepositoryApiClient>(),
            cache, coordinator, factory);
        using var cancellation = new CancellationTokenSource();
        var first = firstService.Games(cancellation.Token);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var remaining = secondService.Games(CancellationToken.None);
        try
        {
            await cancellation.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
            firstScope.Dispose();
            Assert.Equal(1, disposedClients);
        }
        finally
        {
            gate.TrySetResult();
        }

        Assert.Equal(GameType.CallOfDuty4, Assert.Single((await remaining).Games));
        Assert.Equal(2, disposedClients);
    }

    [Fact]
    public async Task CatalogueGames_HoldTheRepositoryPermitUntilTheSharedReadCompletes()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var entered = 0;
        repository.Setup(r => r.Maps.V1.GetMapGames(It.IsAny<CancellationToken>()))
            .Returns(async (CancellationToken ct) =>
            {
                Interlocked.Increment(ref entered);
                await gate.Task.WaitAsync(ct);
                return new ApiResult<MapGamesDto>(HttpStatusCode.OK, new ApiResponse<MapGamesDto>(new MapGamesDto()));
            });
        var service = CreateService();
        var games = service.Games(CancellationToken.None);
        var otherReads = Enumerable.Range(0, 4).Select(i =>
            coordinator.RunAsync(DependencyWorkload.MapMetadata, $"other-metadata:{i}", async () =>
            {
                Interlocked.Increment(ref entered);
                await gate.Task;
                return i;
            })).ToArray();
        try
        {
            Assert.InRange(entered, 1, 4);
        }
        finally
        {
            gate.SetResult();
            await games;
            await Task.WhenAll(otherReads);
        }
    }

    [Fact]
    public async Task DownloadPreviews_ChangeWithTheRotationSnapshot()
    {
        var service = CreateService();
        var server = new PublicServerRotationDto { GameServerId = Guid.NewGuid(), GameType = GameType.CallOfDuty4 };
        var calls = 0;
        Task<ApiResult<PublicServerRotationDto>> Read(CancellationToken _)
        {
            calls++;
            return Task.FromResult(new ApiResult<PublicServerRotationDto>(HttpStatusCode.OK,
                new ApiResponse<PublicServerRotationDto>(server)));
        }

        Assert.Empty((await service.DownloadPreview(server, Read, CancellationToken.None)).Result!.Data!.Maps);
        server = server with { Maps = [new() { MapName = "mp_added" }] };
        Assert.Single((await service.DownloadPreview(server, Read, CancellationToken.None)).Result!.Data!.Maps);
        Assert.Single((await service.DownloadPreview(server, Read, CancellationToken.None)).Result!.Data!.Maps);
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task SlowDownloadPreviews_DoNotBlockRepositoryReads()
    {
        var service = CreateService();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        async Task<ApiResult<PublicServerRotationDto>> Read(CancellationToken ct)
        {
            Interlocked.Increment(ref calls);
            await gate.Task.WaitAsync(ct);
            return new ApiResult<PublicServerRotationDto>(HttpStatusCode.OK, new ApiResponse<PublicServerRotationDto>(new PublicServerRotationDto()));
        }

        var previews = Enumerable.Range(0, 4).Select(_ => service.DownloadPreview(
            new PublicServerRotationDto { GameServerId = Guid.NewGuid() }, Read, CancellationToken.None)).ToArray();
        repository.Setup(r => r.MapRotations.V1.GetPublicServerRotations(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<PublicServerRotationsDto>(HttpStatusCode.OK,
                new ApiResponse<PublicServerRotationsDto>(new PublicServerRotationsDto())));
        try
        {
            await service.Rotations(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(2, calls);
        }
        finally
        {
            gate.SetResult();
            await Task.WhenAll(previews);
        }
    }

    [Fact]
    public async Task Insights_IncludesCurrentVotes_AndCoalescesConcurrentReads()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var before = DateTime.UtcNow;
        DateTime observedFrom = default, observedTo = default;
        var calls = 0;
        repository.Setup(r => r.MapAnalytics.V1.GetVoteInsights(It.IsAny<DateTime>(), It.IsAny<DateTime>(),
            null, null, It.IsAny<CancellationToken>()))
            .Returns(async (DateTime from, DateTime to, GameType? _, Guid? _, CancellationToken ct) =>
            {
                calls++;
                observedFrom = from;
                observedTo = to;
                await gate.Task.WaitAsync(ct);
                return new ApiResult<MapInsightsDto>(HttpStatusCode.OK, new ApiResponse<MapInsightsDto>(new MapInsightsDto { TotalLikes = 7 }));
            });
        var service = CreateService();
        var first = service.Insights(30, null, null, CancellationToken.None);
        var second = service.Insights(30, null, null, CancellationToken.None);
        gate.SetResult();
        await Task.WhenAll(first, second);
        var cached = await service.Insights(30, null, null, CancellationToken.None);
        Assert.Equal(1, calls);
        Assert.InRange(observedTo, before, DateTime.UtcNow);
        Assert.Equal(TimeSpan.FromDays(30), observedTo - observedFrom);
        Assert.Equal(7, cached.TotalVotes);
    }

    [Fact]
    public async Task Insights_DoesNotCacheDependencyFailureAsEmptySuccess()
    {
        repository.SetupSequence(r => r.MapAnalytics.V1.GetVoteInsights(It.IsAny<DateTime>(), It.IsAny<DateTime>(),
                null, null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<MapInsightsDto>(HttpStatusCode.ServiceUnavailable))
            .ReturnsAsync(new ApiResult<MapInsightsDto>(HttpStatusCode.OK, new ApiResponse<MapInsightsDto>(new MapInsightsDto { TotalLikes = 3 })));
        var service = CreateService();
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.Insights(7, null, null, CancellationToken.None));
        Assert.Equal(3, (await service.Insights(7, null, null, CancellationToken.None)).TotalVotes);
    }

    public void Dispose()
    {
        services.Dispose();
        cache.Dispose();
        coordinator.Dispose();
    }
}
