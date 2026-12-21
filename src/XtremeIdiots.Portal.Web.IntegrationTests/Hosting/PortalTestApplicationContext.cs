using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Moq;
using MX.Api.Abstractions;
using MX.GeoLocation.Api.Client.V1;
using MX.InvisionCommunity.Api.Abstractions;
using System.Linq.Expressions;
using System.Net;
using XtremeIdiots.Portal.Integrations.Servers.Api.Client.V1;
using XtremeIdiots.Portal.Repository.Abstractions.Constants.V1;
using XtremeIdiots.Portal.Repository.Abstractions.Models.V1.MapRotations;
using XtremeIdiots.Portal.Repository.Abstractions.Models.V1.Maps;
using XtremeIdiots.Portal.Repository.Api.Client.V1;
using XtremeIdiots.Portal.Web;
using XtremeIdiots.Portal.Web.Areas.Identity.Data;
using XtremeIdiots.Portal.Web.IntegrationTests.Authentication;
using XtremeIdiots.Portal.Web.IntegrationTests.Diagnostics;
using XtremeIdiots.Redirect.Api.Abstractions.V1;
using XtremeIdiots.Redirect.Api.Client.Testing;

namespace XtremeIdiots.Portal.Web.IntegrationTests.Hosting;

internal sealed class PortalTestApplicationContext : IAsyncDisposable
{
    private readonly SqliteConnection sqliteConnection;
    private readonly ServiceProvider sqliteServiceProvider;
    private readonly TestDiagnosticScope diagnostics;
    private int disposed;

    private PortalTestApplicationContext(
        WebApplicationBuilder builder,
        SqliteConnection sqliteConnection,
        ServiceProvider sqliteServiceProvider,
        TestDiagnosticScope diagnostics)
    {
        Builder = builder;
        this.sqliteConnection = sqliteConnection;
        this.sqliteServiceProvider = sqliteServiceProvider;
        this.diagnostics = diagnostics;
    }

    public WebApplicationBuilder Builder { get; }

    public async static Task<PortalTestApplicationContext> CreateAsync(
        Action<IServiceCollection>? configureServices = null,
        CancellationToken cancellationToken = default)
    {
        var diagnostics = TestDiagnosticScope.Current
            ?? throw new InvalidOperationException("Test application contexts require a host diagnostic scope.");
        var sqliteConnection = new SqliteConnection("Data Source=:memory:");
        ServiceProvider? sqliteServiceProvider = null;

        try
        {
            await sqliteConnection.OpenAsync(cancellationToken).ConfigureAwait(false);
            sqliteServiceProvider = new ServiceCollection().AddEntityFrameworkSqlite().BuildServiceProvider();
            var builder = PortalWebApplication.CreateBuilder(
                new WebApplicationOptions
                {
                    ApplicationName = typeof(PortalWebApplication).Assembly.FullName,
                    ContentRootPath = FindWebContentRoot(),
                    EnvironmentName = Environments.Development,
                },
                webApplicationBuilder => webApplicationBuilder.Configuration.AddInMemoryCollection(PortalTestConfiguration.Values));

            ReplaceIdentityDatabase(builder.Services, sqliteConnection, sqliteServiceProvider);
            builder.Logging.AddProvider(new DiagnosticLoggerProvider());
            builder.Services.AddTransient<IStartupFilter, DiagnosticRequestStartupFilter>();
            builder.Services.AddPortalTestAuthentication();
            ReplaceExternalApiClients(builder.Services);
            configureServices?.Invoke(builder.Services);
            ConfigureLayoutNotificationDefaults(builder.Services);
            cancellationToken.ThrowIfCancellationRequested();
            return new PortalTestApplicationContext(builder, sqliteConnection, sqliteServiceProvider, diagnostics);
        }
        catch (Exception exception)
        {
            var cleanup = new DiagnosticResourceCleanup(diagnostics);
            if (sqliteServiceProvider is not null)
            {
                await cleanup.RunAsync("Disposing failed SQLite services", () => sqliteServiceProvider.DisposeAsync().AsTask()).ConfigureAwait(false);
            }

            await cleanup.RunAsync("Closing failed SQLite connection", () => sqliteConnection.DisposeAsync().AsTask()).ConfigureAwait(false);
            cleanup.AttachToPrimaryException(exception);
            throw;
        }
    }

    public ValueTask DisposeAsync() => DisposeAsync(additionalWebRootProviders: null);

    public async ValueTask DisposeAsync(IEnumerable<PhysicalFileProvider>? additionalWebRootProviders)
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0)
        {
            return;
        }

        var cleanup = new DiagnosticResourceCleanup(diagnostics);
        // The static-assets composite does not dispose its web-root physical providers.
        var physicalProviders = PhysicalWebRootProviders(Builder.Environment.WebRootFileProvider);
        if (additionalWebRootProviders is not null)
            physicalProviders = physicalProviders.Concat(additionalWebRootProviders);

        foreach (var provider in physicalProviders.Distinct())
            cleanup.Run("Disposing test web-root file provider", provider.Dispose);
        await cleanup.RunAsync("Disposing SQLite services", () => sqliteServiceProvider.DisposeAsync().AsTask()).ConfigureAwait(false);
        await cleanup.RunAsync("Closing SQLite connection", () => sqliteConnection.DisposeAsync().AsTask()).ConfigureAwait(false);
        cleanup.ThrowIfFailed();
    }

    internal static IEnumerable<PhysicalFileProvider> PhysicalWebRootProviders(IFileProvider provider)
        => provider is CompositeFileProvider composite
            ? composite.FileProviders.SelectMany(PhysicalWebRootProviders)
            : provider is PhysicalFileProvider physical ? [physical] : [];

    private static string FindWebContentRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);

        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "XtremeIdiots.Portal.Web.slnx")))
        {
            directory = directory.Parent;
        }

        return directory is null
            ? throw new DirectoryNotFoundException("Could not locate the portal-web source directory.")
            : Path.Combine(directory.FullName, "XtremeIdiots.Portal.Web");
    }
    private static void ReplaceExternalApiClients(IServiceCollection services)
    {
        services.RemoveAll<IRepositoryApiClient>();
        services.RemoveAll<IServersApiClient>();
        services.RemoveAll<IGeoLocationApiClient>();
        services.RemoveAll<IInvisionApiClient>();
        services.RemoveAll<IRedirectApiClient>();
        services.AddFakeRedirectApiClient();

        var repository = new Mock<IRepositoryApiClient>(MockBehavior.Default)
        {
            DefaultValue = DefaultValue.Mock,
        };
        repository.Setup(x => x.MapRotations.V1.GetMapRotations(
                It.IsAny<GameType[]>(), null, null, 0, 100, MapRotationsOrder.TitleAsc, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<CollectionModel<MapRotationDto>>(HttpStatusCode.OK,
                new ApiResponse<CollectionModel<MapRotationDto>>(new CollectionModel<MapRotationDto>([]))));
        repository.Setup(x => x.MapRotations.V1.GetPublicServerRotations(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<PublicServerRotationsDto>(HttpStatusCode.OK,
                new ApiResponse<PublicServerRotationsDto>(new PublicServerRotationsDto())));
        repository.Setup(x => x.Maps.V1.GetMapGames(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<MapGamesDto>(HttpStatusCode.OK, new ApiResponse<MapGamesDto>(new MapGamesDto())));
        services.AddSingleton(repository.Object);
        services.AddSingleton(new Mock<IServersApiClient>(MockBehavior.Default)
        {
            DefaultValue = DefaultValue.Mock,
        }.Object);
        services.AddSingleton(new Mock<IGeoLocationApiClient>(MockBehavior.Default)
        {
            DefaultValue = DefaultValue.Mock,
        }.Object);
        services.AddSingleton(new Mock<IInvisionApiClient>(MockBehavior.Default)
        {
            DefaultValue = DefaultValue.Mock,
        }.Object);
    }

    private static void ReplaceIdentityDatabase(
        IServiceCollection services,
        SqliteConnection sqliteConnection,
        IServiceProvider sqliteServiceProvider)
    {
        services.RemoveAll<IDbContextOptionsConfiguration<IdentityDataContext>>();
        services.RemoveAll<IdentityDataContext>();
        services.RemoveAll<DbContextOptions<IdentityDataContext>>();
        services.RemoveAll<IIdentityDatabaseInitializer>();

        services.AddDbContext<IdentityDataContext>(options =>
            options.UseSqlite(sqliteConnection).UseInternalServiceProvider(sqliteServiceProvider));
        services.AddScoped<IIdentityDatabaseInitializer, TestIdentityDatabaseInitializer>();
    }

    private static void ConfigureLayoutNotificationDefaults(IServiceCollection services)
    {
        if (services.LastOrDefault(service => service.ServiceType == typeof(IRepositoryApiClient))?.ImplementationInstance
            is not IMocked<IRepositoryApiClient> repository)
            return;

        var notifications = Mock.Get(repository.Mock.Object.Notifications.V1);
        if (!notifications.Setups.Any(setup => setup.Expression.Body is MethodCallExpression call &&
            call.Method.Name == nameof(notifications.Object.GetUnreadNotificationCount)))
        {
            notifications.Setup(api => api.GetUnreadNotificationCount(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new ApiResult<int>(HttpStatusCode.OK, new ApiResponse<int>(0)));
        }
    }
}
