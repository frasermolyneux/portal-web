using Microsoft.ApplicationInsights;
using Microsoft.ApplicationInsights.Extensibility;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Moq;
using MX.Api.Abstractions;
using MX.Observability.ApplicationInsights.Auditing;
using Newtonsoft.Json.Linq;
using System.Net;
using System.Security.Claims;
using XtremeIdiots.Portal.Repository.Abstractions.Constants.V1;
using XtremeIdiots.Portal.Repository.Api.Client.V1;
using XtremeIdiots.Portal.Web.ApiControllers;

namespace XtremeIdiots.Portal.Web.Tests.ApiControllers;

public sealed class NotificationsApiControllerTests
{
    private readonly Mock<IRepositoryApiClient> repository = new() { DefaultValue = DefaultValue.Mock };
    private readonly Mock<ILogger<NotificationsApiController>> logger = new();
    private readonly Guid userProfileId = Guid.NewGuid();

    [Theory]
    [InlineData(0)]
    [InlineData(3)]
    public async Task GetUnreadCount_ReturnsRepositoryCount(int count)
    {
        repository.Setup(r => r.Notifications.V1.GetUnreadNotificationCount(userProfileId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<int>(HttpStatusCode.OK, new ApiResponse<int>(count)));

        var result = Assert.IsType<OkObjectResult>(await CreateSut().GetUnreadCount());

        Assert.Equal(count, JObject.FromObject(result.Value!)["count"]!.Value<int>());
    }

    [Theory]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.OK)]
    public async Task GetUnreadCount_FailureOrMissingPayloadDoesNotReportZero(HttpStatusCode status)
    {
        repository.Setup(r => r.Notifications.V1.GetUnreadNotificationCount(userProfileId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<int>(status));

        var result = Assert.IsType<ObjectResult>(await CreateSut().GetUnreadCount());

        Assert.Equal(StatusCodes.Status503ServiceUnavailable, result.StatusCode);
    }

    [Fact]
    public async Task GetUnreadCount_RequestAbortPropagatesWithoutErrorLogging()
    {
        using var cancellation = new CancellationTokenSource();
        var sut = CreateSut();
        sut.HttpContext.RequestAborted = cancellation.Token;
        var exception = new TaskCanceledException("Client disconnected");
        repository.Setup(r => r.Notifications.V1.GetUnreadNotificationCount(userProfileId, cancellation.Token))
            .Returns(async () =>
            {
                await cancellation.CancelAsync();
                throw exception;
            });

        Assert.Same(exception, await Assert.ThrowsAsync<TaskCanceledException>(() => sut.GetUnreadCount(cancellation.Token)));
        logger.Verify(l => l.Log(
            It.Is<LogLevel>(level => level >= LogLevel.Warning), It.IsAny<EventId>(),
            It.IsAny<It.IsAnyType>(), It.IsAny<Exception?>(),
            It.IsAny<Func<It.IsAnyType, Exception?, string>>()), Times.Never);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GetUnreadCount_NonAbortCancellationRemainsAnError(bool unrelatedTokenCanceled)
    {
        using var unrelated = new CancellationTokenSource();
        if (unrelatedTokenCanceled)
            await unrelated.CancelAsync();
        repository.Setup(r => r.Notifications.V1.GetUnreadNotificationCount(userProfileId, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new TaskCanceledException("Dependency canceled", null, unrelated.Token));

        var result = Assert.IsType<ObjectResult>(await CreateSut().GetUnreadCount());

        Assert.Equal(StatusCodes.Status500InternalServerError, result.StatusCode);
        logger.Verify(l => l.Log(LogLevel.Error, It.IsAny<EventId>(),
            It.IsAny<It.IsAnyType>(), It.IsAny<Exception?>(),
            It.IsAny<Func<It.IsAnyType, Exception?, string>>()), Times.Once);
    }

    [Fact]
    public async Task GetUnreadCount_OrdinaryFailureDuringAbortRemainsAnError()
    {
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();
        var sut = CreateSut();
        sut.HttpContext.RequestAborted = cancellation.Token;
        repository.Setup(r => r.Notifications.V1.GetUnreadNotificationCount(userProfileId, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("Real failure"));

        var result = Assert.IsType<ObjectResult>(await sut.GetUnreadCount(cancellation.Token));

        Assert.Equal(StatusCodes.Status500InternalServerError, result.StatusCode);
    }

    private NotificationsApiController CreateSut()
    {
        return new NotificationsApiController(repository.Object, new TelemetryClient(new TelemetryConfiguration()),
            logger.Object, Mock.Of<IConfiguration>(), Mock.Of<IAuditLogger>())
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity(
                        [new Claim(UserProfileClaimType.UserProfileId, userProfileId.ToString())], "test"))
                }
            }
        };
    }
}
