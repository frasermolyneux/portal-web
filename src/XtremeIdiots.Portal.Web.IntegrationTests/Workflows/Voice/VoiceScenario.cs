using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using MX.Api.Abstractions;
using System.Net;
using XtremeIdiots.Portal.Repository.Abstractions.Constants.V1;
using XtremeIdiots.Portal.Repository.Abstractions.Models.V1.Voice;
using XtremeIdiots.Portal.Repository.Api.Client.V1;
using XtremeIdiots.Portal.Web.IntegrationTests.Hosting;

namespace XtremeIdiots.Portal.Web.IntegrationTests.Workflows.Voice;

internal sealed class VoiceScenario
{
    public readonly static Guid ServerId = Guid.Parse("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb");
    public readonly static Guid IdentityId = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
    public const string UniqueIdentifier = "sampleUniqueId1234567890abc=";
    public const long IconId = 4000000000;
    public readonly static byte[] IconContent = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR4nGOwal/7HwAE2wJuyyUC6AAAAABJRU5ErkJggg==");
    public Mock<IRepositoryApiClient> Repository { get; } = new() { DefaultValue = DefaultValue.Mock };
    public VoiceSnapshotDto Snapshot { get; }

    public VoiceScenario(VoiceSnapshotState state = VoiceSnapshotState.Online, bool hasObservation = true)
    {
        var now = new DateTime(2027, 1, 1, 9, 0, 0, DateTimeKind.Utc);
        Snapshot = new VoiceSnapshotDto
        {
            ServerId = ServerId, ObservedUtc = hasObservation ? now : null, LastAttemptUtc = now, State = state, Revision = 12,
            Channels = hasObservation ? [
                new() { ChannelId = 1, Name = "Sample XI TeamSpeak", Order = 0 },
                new() { ChannelId = 2, ParentChannelId = 1, Name = "Lobby", Order = 0, Topic = "Elevated-only topic" },
                new() { ChannelId = 3, ParentChannelId = 1, Name = "Call of Duty", Order = 1, IconId = IconId },
                new() { ChannelId = 4, ParentChannelId = 1, Name = "Admin lounge", Order = 2, PasswordProtected = true },
                new() { ChannelId = 5, Name = "[cspacer1]Social", Order = 1, IsSpacer = true },
                new() { ChannelId = 6, Name = "Away", Order = 2 }
            ] : [],
            Members = hasObservation ? [
                new() { VoiceIdentityId = IdentityId, ChannelId = 2, Nickname = "Sample Fraser", CountryCode = "GB", CountryName = "United Kingdom", ServerGroupIds = [6] },
                new() { VoiceIdentityId = Guid.NewGuid(), ChannelId = 3, Nickname = "Sample Ranger", CountryCode = "US", CountryName = "United States" },
                new() { VoiceIdentityId = Guid.NewGuid(), ChannelId = 3, Nickname = "<script>sample</script>", CountryCode = "../unsafe" }
            ] : []
        };
        var publicSnapshot = new VoicePublicSnapshotDto
        {
            ServerId = ServerId, ObservedUtc = Snapshot.ObservedUtc, State = state, Revision = 12,
            Channels = state == VoiceSnapshotState.Online ? Snapshot.Channels.Select(c => new VoicePublicChannelDto
            {
                ChannelId = c.ChannelId, ParentChannelId = c.ParentChannelId, Name = c.Name,
                Order = c.Order, IsSpacer = c.IsSpacer, PasswordProtected = c.PasswordProtected, IconId = c.IconId
            }).ToArray() : [],
            Members = state == VoiceSnapshotState.Online ? Snapshot.Members.Select(m => new VoicePublicMemberDto
            {
                ChannelId = m.ChannelId, Nickname = m.Nickname, CountryCode = m.CountryCode, CountryName = m.CountryName
            }).ToArray() : []
        };
        Repository.Setup(r => r.Voice.V1.GetIcon(ServerId, IconId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result(new VoiceIconDto { ContentType = "image/png", Content = IconContent }));
        Repository.Setup(r => r.Voice.V1.GetPublicSnapshot(ServerId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result(publicSnapshot));
        Repository.Setup(r => r.Voice.V1.GetSnapshot(ServerId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result(Snapshot));
        Repository.Setup(r => r.Voice.V1.GetProfile(IdentityId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result(new VoiceProfileDto { VoiceIdentityId = IdentityId, Nickname = "Sample Fraser", UniqueIdentifier = UniqueIdentifier, FirstSeenUtc = now.AddDays(-7), LastSeenUtc = now }));
        Repository.Setup(r => r.Voice.V1.GetProfiles(It.IsAny<string?>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<VoiceProfilesOrder>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<CollectionModel<VoiceProfileSummaryDto>>(HttpStatusCode.OK,
                new ApiResponse<CollectionModel<VoiceProfileSummaryDto>>(new CollectionModel<VoiceProfileSummaryDto>
                {
                    Items = [
                        new() { VoiceIdentityId = IdentityId, Nickname = "Sample Fraser", FirstSeenUtc = now.AddDays(-7), LastSeenUtc = now, CountryCode = "GB", CountryName = "United Kingdom", SessionCount = 21 },
                        new() { VoiceIdentityId = Guid.NewGuid(), Nickname = "<script>sample</script>", FirstSeenUtc = now.AddDays(-2), LastSeenUtc = now.AddDays(-1), CountryCode = "../unsafe", SessionCount = 1 }
                    ]
                })
                { Pagination = new ApiPagination(2, 2, 0, 20) }));
        Repository.Setup(r => r.Voice.V1.GetSessions(IdentityId, null, null, It.IsAny<int>(), 20, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result(new VoiceSessionPageDto
            {
                HasMore = true,
                Items = [
                    new() { VoiceSessionId = Guid.NewGuid(), ServerId = ServerId, StartUtc = now.AddHours(-1), LastConfirmedUtc = now, CountryCode = "GB", CountryName = "United Kingdom" },
                    new() { VoiceSessionId = Guid.NewGuid(), ServerId = ServerId, StartUtc = now.AddDays(-1), LastConfirmedUtc = now.AddDays(-1).AddHours(2), EndUtc = now.AddDays(-1).AddHours(2), EndReason = VoiceSessionEndReason.ObservationGap, StartedAfterGap = true }
                ]
            }));
    }

    public void Configure(IServiceCollection services)
    {
        services.AddSingleton(Repository.Object);
        var descriptor = services.Last(s => s.ServiceType == typeof(IConfiguration));
        services.AddSingleton(provider =>
        {
            var configuration = descriptor.ImplementationInstance as IConfiguration ??
                (IConfiguration)descriptor.ImplementationFactory!(provider);
            configuration["Voice:ServerId"] = ServerId.ToString();
            return configuration;
        });
    }

    private static ApiResult<T> Result<T>(T value) => new(HttpStatusCode.OK, new ApiResponse<T>(value));
}
