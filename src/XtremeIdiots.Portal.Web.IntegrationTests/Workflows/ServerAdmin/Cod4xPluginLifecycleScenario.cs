using Azure;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Moq;
using MX.Api.Abstractions;
using Newtonsoft.Json;
using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;
using XtremeIdiots.Portal.Integrations.Servers.Abstractions.Models.V1.Rcon;
using XtremeIdiots.Portal.Integrations.Servers.Api.Client.V1;
using XtremeIdiots.Portal.Repository.Abstractions.Constants.V1;
using XtremeIdiots.Portal.Repository.Abstractions.Models.V1.Configurations;
using XtremeIdiots.Portal.Repository.Abstractions.Models.V1.GameServers;
using XtremeIdiots.Portal.Repository.Api.Client.V1;
using XtremeIdiots.Portal.Settings.Contracts.V1.Contracts.Cod4xPlugin;
using XtremeIdiots.Portal.Web.IntegrationTests.Synchronization;
using XtremeIdiots.Portal.Web.Services;
using XtremeIdiots.Portal.Web.ViewModels;

namespace XtremeIdiots.Portal.Web.IntegrationTests.Workflows.ServerAdmin;

internal sealed class Cod4xPluginLifecycleScenario
{
    private readonly static JsonSerializerOptions jsonOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
    };

    public Cod4xPluginLifecycleScenario(
        bool upsertSucceeds = true,
        bool configurationLoadSucceeds = true,
        bool malformedConfiguration = false,
        bool pendingRequest = false,
        bool holdUpsert = false,
        bool publishedVersions = false)
    {
        PublishedVersions = publishedVersions;
        GameServerId = Guid.Parse("12121212-1212-1212-1212-121212121212");
        GameServer = CreateGameServer(GameServerId);
        CurrentConfiguration = CreateConfiguration(malformedConfiguration ? "{ malformed" : CreateExistingConfigurationJson(pendingRequest));
        RepositoryClient = new Mock<IRepositoryApiClient>(MockBehavior.Default) { DefaultValue = DefaultValue.Mock };
        ServersClient = new Mock<IServersApiClient>(MockBehavior.Default) { DefaultValue = DefaultValue.Mock };
        AgentTelemetry = new Mock<IAgentTelemetryService>(MockBehavior.Strict);
        UpsertGate = new RequestGate(holdUpsert);

        Mock.Get(ServersClient.Object.CoD4xRcon.V1)
            .Setup(api => api.Status(GameServerId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<CoD4xStatusResponseDto>(HttpStatusCode.OK,
                new ApiResponse<CoD4xStatusResponseDto>(JsonConvert.DeserializeObject<CoD4xStatusResponseDto>(/*lang=json,strict*/ """{"players":[]}"""))));
        Mock.Get(RepositoryClient.Object.GameServers.V1)
            .Setup(api => api.GetGameServer(GameServerId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<GameServerDto>(HttpStatusCode.OK, new ApiResponse<GameServerDto>(GameServer)));
        Mock.Get(RepositoryClient.Object.GameServerConfigurations.V1)
            .Setup(api => api.GetConfigurations(GameServerId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => configurationLoadSucceeds
                ? new ApiResult<CollectionModel<ConfigurationDto>>(
                    HttpStatusCode.OK,
                    new ApiResponse<CollectionModel<ConfigurationDto>>(new CollectionModel<ConfigurationDto>([CurrentConfiguration])))
                : new ApiResult<CollectionModel<ConfigurationDto>>(HttpStatusCode.InternalServerError));
        Mock.Get(RepositoryClient.Object.GameServerConfigurations.V1)
            .Setup(api => api.UpsertConfiguration(
                GameServerId,
                Cod4xPluginSettingsConstants.Namespace,
                It.IsAny<UpsertConfigurationDto>(),
                It.IsAny<CancellationToken>()))
            .Callback<Guid, string, UpsertConfigurationDto, CancellationToken>((_, _, dto, _) =>
            {
                AttemptedConfigurations.Enqueue(dto.Configuration);
                if (upsertSucceeds)
                    CurrentConfiguration = CreateConfiguration(dto.Configuration);
            })
            .Returns(async (Guid _, string _, UpsertConfigurationDto _, CancellationToken cancellationToken) =>
            {
                await UpsertGate.WaitAsync(cancellationToken);
                return new ApiResult(upsertSucceeds ? HttpStatusCode.OK : HttpStatusCode.InternalServerError);
            });
        AgentTelemetry
            .Setup(service => service.GetServerStatusAsync(GameServerId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AgentServerStatus { ActivityStatus = AgentActivityStatus.Offline });
    }

    public Mock<IAgentTelemetryService> AgentTelemetry { get; }
    public ConcurrentQueue<string> AttemptedConfigurations { get; } = new();
    public ConfigurationDto CurrentConfiguration { get; private set; }
    public GameServerDto GameServer { get; }
    public Guid GameServerId { get; }
    public Mock<IRepositoryApiClient> RepositoryClient { get; }
    public Mock<IServersApiClient> ServersClient { get; }
    public RequestGate UpsertGate { get; }
    private bool PublishedVersions { get; }

    public void ConfigureServices(IServiceCollection services)
    {
        services.RemoveAll<IRepositoryApiClient>();
        services.RemoveAll<IServersApiClient>();
        services.RemoveAll<IAgentTelemetryService>();
        services.AddSingleton(RepositoryClient.Object);
        services.AddSingleton(ServersClient.Object);
        services.AddSingleton(AgentTelemetry.Object);
        var configurationDescriptor = services.Last(descriptor => descriptor.ServiceType == typeof(IConfiguration));
        services.Remove(configurationDescriptor);
        services.AddSingleton<IConfiguration>(provider =>
        {
            var original = configurationDescriptor.ImplementationInstance as IConfiguration
                ?? configurationDescriptor.ImplementationFactory?.Invoke(provider) as IConfiguration
                ?? throw new InvalidOperationException("Test configuration is unavailable.");
            return new ConfigurationBuilder().AddConfiguration(original).AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["CoD4xPluginLifecycle:ArtifactsStorageAccountName"] = "testartifacts",
                ["CoD4xPluginLifecycle:ArtifactsContainerName"] = "plugins"
            }).Build();
        });
        var blob = new Mock<BlobClient>();
        blob.Setup(client => client.ExistsAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(Response.FromValue(true, Mock.Of<Response>()));
        var container = new Mock<BlobContainerClient>();
        container.Setup(client => client.GetBlobClient(It.IsAny<string>())).Returns(blob.Object);
        container.Setup(client => client.GetBlobsByHierarchyAsync(
                It.IsAny<BlobTraits>(), It.IsAny<BlobStates>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns(AsyncPageable<BlobHierarchyItem>.FromPages([]));
        var factory = new Mock<ICod4xArtifactClientFactory>();
        factory.Setup(client => client.Create(It.IsAny<Uri>(), It.IsAny<string?>())).Returns(container.Object);
        services.RemoveAll<ICod4xArtifactClientFactory>();
        services.AddSingleton(factory.Object);
        if (PublishedVersions)
            services.Configure<MvcOptions>(options => options.Filters.Add(new PublishedVersionsFilter()));
    }

    private sealed class PublishedVersionsFilter : IResultFilter
    {
        public void OnResultExecuting(ResultExecutingContext context)
        {
            if (context.Result is ViewResult { Model: ServerDetailViewModel model })
                model.Cod4xAvailableVersions = ["1.2.4", "1.2.3"];
        }

        public void OnResultExecuted(ResultExecutedContext context) { }
    }

    public Cod4xPluginSettingsDocument GetAttemptedDocument()
    {
        return System.Text.Json.JsonSerializer.Deserialize<Cod4xPluginSettingsDocument>(
            Assert.Single(AttemptedConfigurations),
            jsonOptions) ?? throw new InvalidOperationException("Queued lifecycle document was empty.");
    }

    private static string CreateExistingConfigurationJson(bool pendingRequest)
    {
        return System.Text.Json.JsonSerializer.Serialize(new Cod4xPluginSettingsDocument
        {
            SchemaVersion = Cod4xPluginSettingsConstants.SchemaVersion,
            Enabled = true,
            PluginRootDirectory = "/plugins",
            RuntimeState = new Cod4xPluginRuntimeState
            {
                CurrentVersion = "1.2.3",
                PreviousKnownGoodVersion = "1.2.2",
                LastOperationId = "previous-operation",
                LastOperationStatus = Cod4xPluginOperationStatus.Succeeded,
                LastOperationUtc = DateTimeOffset.Parse("2026-01-01T12:00:00Z"),
            },
            OperationRequest = pendingRequest
                ? new Cod4xPluginOperationRequest
                {
                    OperationId = "pending-operation",
                    Action = Cod4xPluginOperationAction.Rollback,
                    RequestedAtUtc = DateTimeOffset.Parse("2026-01-02T12:00:00Z"),
                    RequestedBy = "Existing Operator",
                }
                : null,
        }, jsonOptions);
    }

    private static ConfigurationDto CreateConfiguration(string configuration)
    {
        return JsonConvert.DeserializeObject<ConfigurationDto>(JsonConvert.SerializeObject(new
        {
            Namespace = Cod4xPluginSettingsConstants.Namespace,
            Configuration = configuration,
            LastModifiedUtc = DateTime.UtcNow,
        }))!;
    }

    private static GameServerDto CreateGameServer(Guid id)
    {
        return JsonConvert.DeserializeObject<GameServerDto>(JsonConvert.SerializeObject(new
        {
            GameServerId = id,
            Title = "Lifecycle CoD4x Server",
            GameType = GameType.CallOfDuty4x.ToString(),
            Platform = GameServerPlatform.Linux.ToString(),
            Hostname = "127.0.0.9",
            QueryPort = 28967,
            AgentEnabled = true,
            FileTransportEnabled = false,
            FileTransportType = FileTransportType.Ftp.ToString(),
            RconEnabled = true,
            BanFileSyncEnabled = false,
            BanFileRootPath = "/",
            ServerListEnabled = false,
            ServerListPosition = 8,
        }))!;
    }
}
