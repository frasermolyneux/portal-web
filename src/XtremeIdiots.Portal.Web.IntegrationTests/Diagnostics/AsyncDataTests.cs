using Microsoft.Playwright;
using System.Text.Json;
using XtremeIdiots.Portal.Web.IntegrationTests.Playwright;

namespace XtremeIdiots.Portal.Web.IntegrationTests.Diagnostics;

[Trait("Category", "Browser")]
public sealed class AsyncDataTests
{
    [Fact]
    public async Task MyAdminActionDetails_SanitizesFetchedMarkup()
    {
        await using var fixture = await BrowserFixture.CreateAsync();
        var page = fixture.Page;
        await page.RouteAsync("**/AdminActions/GetMyAdminActionsAjax", route => route.FulfillAsync(new()
        {
            ContentType = "application/json",
            Body = JsonSerializer.Serialize(new
            {
                draw = 1,
                recordsTotal = 1,
                recordsFiltered = 1,
                data = new[] { new { id = "test-id", created = "2026-01-01T00:00:00Z", type = "Ban", player = "Test", text = "Reason" } }
            })
        }));
        await page.RouteAsync("**/AdminActions/GetMyAdminActionDetails?*", route => route.FulfillAsync(new()
        {
            ContentType = "text/html",
            Body = """<strong>Safe details</strong><img src="x" onerror="window.unexpectedExecution=true"><script>window.unexpectedExecution=true</script>"""
        }));
        await page.GotoAsync(new Uri(fixture.Host.BaseAddress, "/Identity/Account/Login").AbsoluteUri);
        await page.SetContentAsync("""
            <div id="myActionsLayoutRoot"><div class="my-actions-left"><div class="ibox">
                <table id="myActionsTable"><thead><tr><th>Created</th><th>Type</th><th>Player</th><th>Text</th></tr></thead></table>
            </div></div></div>
            <select id="filterMyGameType"><option value="">All</option></select>
            <select id="filterMyAdminActionFilter"><option value="">All</option></select>
            <button id="resetMyFilters">Reset</button>
            <div id="myActionDetailsPanel"></div>
            """);
        foreach (var script in new[] { "/lib/jquery/dist/jquery.min.js", "/lib/datatables/jquery.dataTables.min.js",
            "/js/date-utils.js", "/js/vendor/dompurify.min.js", "/js/async-data.js", "/js/admin-actions-my.js" })
        {
            await page.AddScriptTagAsync(new() { Url = new Uri(fixture.Host.BaseAddress, script).AbsoluteUri });
        }

        await page.Locator("#myActionsTable tbody tr").Filter(new() { HasText = "Test" }).ClickAsync();
        await Assertions.Expect(page.Locator("#myActionDetailsPanel strong")).ToHaveTextAsync("Safe details");
        await Assertions.Expect(page.Locator("#myActionDetailsPanel script, #myActionDetailsPanel [onerror]")).ToHaveCountAsync(0);
        Assert.False(await page.EvaluateAsync<bool>("() => window.unexpectedExecution === true"));
        fixture.AssertNoBrowserErrors();
    }

    [Fact]
    public async Task SectionMarkup_PreservesUiAttributesWithoutExecutableContent()
    {
        await using var fixture = await BrowserFixture.CreateAsync();
        var page = fixture.Page;
        await page.GotoAsync(new Uri(fixture.Host.BaseAddress, "/Identity/Account/Login").AbsoluteUri);
        foreach (var script in new[] { "/js/vendor/dompurify.min.js", "/js/async-data.js" })
        {
            await page.AddScriptTagAsync(new() { Url = new Uri(fixture.Host.BaseAddress, script).AbsoluteUri });
        }

        await page.EvaluateAsync("""
            () => {
                const host = document.createElement('div');
                host.id = 'section-sanitization';
                document.body.append(host);
                PortalAsync.renderHtml(host,
                    '<span class="badge" data-testid="safe-fragment">Ready</span>' +
                    '<a href="javascript:window.unexpectedExecution=true">Unsafe link</a>' +
                    '<img onerror="window.unexpectedExecution=true">' +
                    '<script>window.unexpectedExecution=true</script>');
            }
            """);

        await Assertions.Expect(page.GetByTestId("safe-fragment")).ToHaveTextAsync("Ready");
        await Assertions.Expect(page.Locator("#section-sanitization script, #section-sanitization [onerror]")).ToHaveCountAsync(0);
        Assert.Null(await page.Locator("#section-sanitization a").GetAttributeAsync("href"));
        Assert.False(await page.EvaluateAsync<bool>("() => window.unexpectedExecution === true"));
        fixture.AssertNoBrowserErrors();
    }

    [Fact]
    public async Task Sections_EnhanceDatesAfterDynamicInsertion()
    {
        await using var fixture = await BrowserFixture.CreateAsync();
        var page = fixture.Page;
        await page.GotoAsync(new Uri(fixture.Host.BaseAddress, "/Identity/Account/Login").AbsoluteUri);
        foreach (var script in new[] { "/js/vendor/dompurify.min.js", "/js/date-utils.js", "/js/async-data.js" })
        {
            await page.AddScriptTagAsync(new() { Url = new Uri(fixture.Host.BaseAddress, script).AbsoluteUri });
        }

        await page.RouteAsync("**/test-date-section", route => route.FulfillAsync(new()
        {
            ContentType = "text/html",
            Body = """<time datetime="2026-06-01T12:34:00Z" data-dt="relative">UTC fallback</time>"""
        }));
        await page.EvaluateAsync("""
            async () => {
                const host = document.createElement('div');
                host.id = 'section-dates';
                document.body.append(host);
                await PortalAsync.loadSection(host, '/test-date-section');
            }
            """);

        var timestamp = page.Locator("#section-dates time");
        await Assertions.Expect(timestamp).Not.ToHaveTextAsync("UTC fallback");
        var expectedTitle = await page.EvaluateAsync<string>("() => portalDate.formatDateTime('2026-06-01T12:34:00Z')");
        await Assertions.Expect(timestamp).ToHaveAttributeAsync("title", expectedTitle);
        fixture.AssertNoBrowserErrors();
    }

    [Fact]
    public async Task Poller_ResumesAfterCachedPageRestoreWithoutRestartingStoppedPollers()
    {
        await using var fixture = await BrowserFixture.CreateAsync();
        var page = fixture.Page;
        await page.GotoAsync(new Uri(fixture.Host.BaseAddress, "/Identity/Account/Login").AbsoluteUri);
        await page.AddScriptTagAsync(new() { Url = new Uri(fixture.Host.BaseAddress, "/js/async-data.js").AbsoluteUri });
        await page.Clock.InstallAsync();
        await page.EvaluateAsync("""
            async () => {
                const counter = document.createElement('span');
                counter.id = 'restored-poller-count';
                document.body.append(counter);
                let calls = 0;
                window.restoredPoller = PortalAsync.createPoller({
                    intervalMs: 1000,
                    load: async signal => {
                        counter.textContent = String(++calls);
                        if (calls === 1) {
                            await new Promise((resolve, reject) =>
                                signal.addEventListener('abort', () => reject(new DOMException('Paused', 'AbortError')), { once: true }));
                        }
                    }
                });
                let stoppedCalls = 0;
                window.stoppedPoller = PortalAsync.createPoller({
                    intervalMs: 1000,
                    load: async () => { window.stoppedCalls = ++stoppedCalls; }
                });
                window.restoredPoller.start();
                window.stoppedPoller.start();
                await window.stoppedPoller.refresh();
                window.stoppedPoller.stop();
                window.dispatchEvent(new PageTransitionEvent('pagehide', { persisted: true }));
                window.dispatchEvent(new PageTransitionEvent('pageshow', { persisted: true }));
            }
            """);
        await Assertions.Expect(page.Locator("#restored-poller-count")).ToHaveTextAsync("2");
        await page.Clock.RunForAsync(1000);
        await Assertions.Expect(page.Locator("#restored-poller-count")).ToHaveTextAsync("3");
        Assert.Equal(1, await page.EvaluateAsync<int>("() => window.stoppedCalls"));
        await page.EvaluateAsync("() => { window.restoredPoller.dispose(); window.stoppedPoller.dispose(); }");
        fixture.AssertNoBrowserErrors();
    }

    [Fact]
    public async Task Section_ResumesInterruptedLoadAfterCachedPageRestore()
    {
        await using var fixture = await BrowserFixture.CreateAsync();
        var page = fixture.Page;
        await page.GotoAsync(new Uri(fixture.Host.BaseAddress, "/Identity/Account/Login").AbsoluteUri);
        foreach (var script in new[] { "/js/vendor/dompurify.min.js", "/js/async-data.js" })
        {
            await page.AddScriptTagAsync(new() { Url = new Uri(fixture.Host.BaseAddress, script).AbsoluteUri });
        }

        await page.RouteAsync("**/test-restored-section", route => route.FulfillAsync(new()
        {
            ContentType = "text/html",
            Body = "<span>Restored data</span>"
        }));
        await page.EvaluateAsync("""
            () => {
                const host = document.createElement('div');
                host.id = 'restored-section';
                document.body.append(host);
                const originalFetch = window.fetch;
                let first = true;
                window.fetch = (url, options) => {
                    if (url === '/test-restored-section' && first) {
                        first = false;
                        return new Promise((resolve, reject) =>
                            options.signal.addEventListener('abort', () => reject(new DOMException('Paused', 'AbortError')), { once: true }));
                    }
                    return originalFetch(url, options);
                };
                void PortalAsync.loadSection(host, '/test-restored-section');
                window.dispatchEvent(new PageTransitionEvent('pagehide', { persisted: true }));
                window.dispatchEvent(new PageTransitionEvent('pageshow', { persisted: true }));
            }
            """);

        await Assertions.Expect(page.Locator("#restored-section")).ToHaveTextAsync("Restored data");
        await Assertions.Expect(page.Locator("#restored-section")).Not.ToHaveAttributeAsync("aria-busy", "true");
        fixture.AssertNoBrowserErrors();
    }

    [Fact]
    public async Task Notifications_RejectsExecutableActionUrls()
    {
        await using var fixture = await BrowserFixture.CreateAsync();
        var page = fixture.Page;
        await page.RouteAsync("**/api/notifications/unread-count", route => route.FulfillAsync(new()
        {
            ContentType = "application/json",
            Body = JsonSerializer.Serialize(new { count = 2 })
        }));
        await page.RouteAsync("**/api/notifications/recent?take=10", route => route.FulfillAsync(new()
        {
            ContentType = "application/json",
            Body = JsonSerializer.Serialize(new[]
            {
                new { notificationId = "1", title = "Unsafe", actionUrl = "javascript:window.unexpectedExecution=true" },
                new { notificationId = "2", title = "Safe", actionUrl = "/Players/Details/123" }
            })
        }));
        await page.GotoAsync(new Uri(fixture.Host.BaseAddress, "/Identity/Account/Login").AbsoluteUri);
        await page.SetContentAsync("""
            <button id="notificationBell">Notifications</button>
            <button id="notificationDropdown">Open</button>
            <div id="notificationList"></div>
            """);
        foreach (var script in new[] { "/lib/jquery/dist/jquery.min.js", "/js/site.js", "/js/date-utils.js", "/js/async-data.js", "/js/notifications.js" })
        {
            await page.AddScriptTagAsync(new() { Url = new Uri(fixture.Host.BaseAddress, script).AbsoluteUri });
        }

        await page.EvaluateAsync("() => document.getElementById('notificationDropdown').dispatchEvent(new Event('show.bs.dropdown'))");
        var items = page.Locator("#notificationList .notification-item");
        await Assertions.Expect(items).ToHaveCountAsync(2);
        Assert.Equal("#", await items.Nth(0).GetAttributeAsync("href"));
        Assert.Equal(new Uri(fixture.Host.BaseAddress, "/Players/Details/123").AbsoluteUri, await items.Nth(1).GetAttributeAsync("href"));
        fixture.AssertNoBrowserErrors();
    }

    [Fact]
    public async Task Notifications_LoadCountOnInitializationAndReusePollerAfterMarkingAllRead()
    {
        await using var fixture = await BrowserFixture.CreateAsync();
        var page = fixture.Page;
        var reads = 0;
        var recentReads = 0;
        var secondCountStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseSecondCount = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondMutationApplied = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await page.RouteAsync("**/api/notifications/unread-count", async route =>
        {
            var read = Interlocked.Increment(ref reads);
            if (read == 2)
            {
                secondCountStarted.TrySetResult();
                await releaseSecondCount.Task.WaitAsync(TimeSpan.FromSeconds(10));
            }

            var count = read <= 2 ? 3 : 0;
            await route.FulfillAsync(new() { ContentType = "application/json", Body = $$"""{"count":{{count}}}""" });
        });
        await page.RouteAsync("**/api/notifications/read-all", route => route.FulfillAsync(new()
        {
            ContentType = "application/json",
            Body = "{}"
        }));
        await page.RouteAsync("**/api/notifications/recent?take=10", route =>
        {
            if (Interlocked.Increment(ref recentReads) == 2)
                secondMutationApplied.TrySetResult();
            return route.FulfillAsync(new() { ContentType = "application/json", Body = "[]" });
        });
        await page.GotoAsync(new Uri(fixture.Host.BaseAddress, "/Identity/Account/Login").AbsoluteUri);
        await page.SetContentAsync("""
            <style>.d-none { display: none; }</style>
            <button id="notificationBell">Notifications</button>
            <span id="notificationBadge" class="d-none"></span>
            <button id="markAllReadBtn">Mark all read</button>
            <div id="notificationList"></div>
            """);
        await page.Clock.InstallAsync();
        foreach (var script in new[] { "/lib/jquery/dist/jquery.min.js", "/js/async-data.js", "/js/notifications.js" })
        {
            await page.AddScriptTagAsync(new() { Url = new Uri(fixture.Host.BaseAddress, script).AbsoluteUri });
        }

        await Assertions.Expect(page.Locator("#notificationBadge")).ToHaveTextAsync("3");
        await page.Locator("#markAllReadBtn").ClickAsync();
        await secondCountStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await page.Locator("#markAllReadBtn").ClickAsync();
        await secondMutationApplied.Task.WaitAsync(TimeSpan.FromSeconds(10));
        releaseSecondCount.TrySetResult();
        await Assertions.Expect(page.Locator("#notificationBadge")).ToBeHiddenAsync();
        Assert.Equal(3, Volatile.Read(ref reads));
        await page.RunAndWaitForResponseAsync(
            () => page.Clock.RunForAsync(60000),
            response => response.Url.EndsWith("/api/notifications/unread-count", StringComparison.Ordinal));
        Assert.Equal(4, Volatile.Read(ref reads));
        fixture.AssertNoBrowserErrors();
    }

    [Fact]
    public async Task ForumWidget_EscapesQuotesInNotificationAttributes()
    {
        await using var fixture = await BrowserFixture.CreateAsync();
        var page = fixture.Page;
        const string url = "https://example.test/\" onmouseover=\"window.unexpectedExecution=true";
        await page.RouteAsync("**/api/external/notifications?*", route => route.FulfillAsync(new()
        {
            ContentType = "application/json",
            Body = JsonSerializer.Serialize(new
            {
                authenticated = false,
                notifications = new[]
                {
                    new { title = "Safe notification", message = "Test", actionUrl = url },
                    new { title = "Unsafe notification", message = "Test", actionUrl = "javascript:window.unexpectedExecution=true" }
                }
            })
        }));
        await page.GotoAsync(new Uri(fixture.Host.BaseAddress, "/Identity/Account/Login").AbsoluteUri);
        await page.EvaluateAsync("""
            () => {
                const host = document.createElement('div');
                host.id = 'portal-notifications-widget';
                host.setAttribute('data-portal-url', window.location.origin);
                document.body.append(host);
            }
            """);
        await page.AddScriptTagAsync(new() { Url = new Uri(fixture.Host.BaseAddress, "/js/forum-widget.js").AbsoluteUri });

        var item = page.Locator("#portal-notifications-widget .xi-pw-item");
        await Assertions.Expect(item).ToHaveCountAsync(2);
        Assert.Equal(url, await item.Nth(0).GetAttributeAsync("href"));
        Assert.Null(await item.Nth(0).GetAttributeAsync("onmouseover"));
        Assert.Equal(fixture.Host.BaseAddress.AbsoluteUri, await item.Nth(1).GetAttributeAsync("href"));
        Assert.False(await page.EvaluateAsync<bool>("() => window.unexpectedExecution === true"));
        fixture.AssertNoBrowserErrors();
    }

    [Fact]
    public async Task ForumWidgetFollowsHostThemeWithoutReloadingNotifications()
    {
        await using var fixture = await BrowserFixture.CreateAsync();
        var page = fixture.Page;
        var reads = 0;
        await page.RouteAsync("**/api/external/notifications?*", route =>
        {
            Interlocked.Increment(ref reads);
            return route.FulfillAsync(new() { ContentType = "application/json", Body = /*lang=json,strict*/ """{"authenticated":false,"notifications":[]}""" });
        });
        await page.GotoAsync(new Uri(fixture.Host.BaseAddress, "/Identity/Login").AbsoluteUri);
        await page.EvaluateAsync("""
            () => {
                const host = document.createElement('div');
                host.id = 'portal-notifications-widget';
                host.dataset.portalUrl = window.location.origin;
                document.body.append(host);
            }
            """);
        await page.AddScriptTagAsync(new() { Url = new Uri(fixture.Host.BaseAddress, "/js/forum-widget.js").AbsoluteUri });
        var widget = page.Locator(".xi-portal-widget");
        await Assertions.Expect(widget).ToBeVisibleAsync();
        var link = widget.Locator(".xi-pw-footer a");
        await link.FocusAsync();
        await page.GetByLabel("Theme").SelectOptionAsync("light");
        await Assertions.Expect(widget).ToHaveCSSAsync("background-color", "rgb(255, 255, 255)");
        await link.FocusAsync();
        await Assertions.Expect(link).ToHaveCSSAsync("outline-color", "rgb(8, 116, 95)");
        await page.GetByLabel("Theme").SelectOptionAsync("dark");
        await Assertions.Expect(widget).ToHaveCSSAsync("background-color", "rgb(38, 38, 38)");
        await link.FocusAsync();
        await Assertions.Expect(link).ToHaveCSSAsync("outline-color", "rgb(118, 221, 196)");
        await page.EmulateMediaAsync(new() { ColorScheme = ColorScheme.Light });
        await page.EvaluateAsync("document.documentElement.removeAttribute('data-bs-theme')");
        await Assertions.Expect(link).ToHaveCSSAsync("outline-color", "rgb(8, 116, 95)");
        await page.EmulateMediaAsync(new() { ColorScheme = ColorScheme.Dark });
        await Assertions.Expect(link).ToHaveCSSAsync("outline-color", "rgb(118, 221, 196)");
        Assert.Equal(1, Volatile.Read(ref reads));
        fixture.AssertNoBrowserErrors();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ForumWidget_ResumesDeferredVisibilityAndCachedPageLoads(bool authenticated)
    {
        await using var fixture = await BrowserFixture.CreateAsync();
        var page = fixture.Page;
        var reads = 0;
        await page.RouteAsync("**/api/external/notifications?*", route =>
        {
            var read = Interlocked.Increment(ref reads);
            return route.FulfillAsync(new()
            {
                ContentType = "application/json",
                Body = JsonSerializer.Serialize(new
                {
                    authenticated,
                    unreadCount = 0,
                    notifications = new[] { new { title = $"Feed {read}", message = "Test activity", isRead = true } }
                })
            });
        });
        await page.GotoAsync(new Uri(fixture.Host.BaseAddress, "/Identity/Account/Login").AbsoluteUri);
        await page.Clock.InstallAsync();
        await page.EvaluateAsync("""
            authenticated => {
                window.testWidgetHidden = true;
                Object.defineProperty(document, 'hidden', { configurable: true, get: () => window.testWidgetHidden });
                const host = document.createElement('div');
                host.id = 'portal-notifications-widget';
                host.setAttribute('data-portal-url', window.location.origin);
                if (authenticated) host.setAttribute('data-token', 'synthetic-widget-token');
                document.body.append(host);
            }
            """, authenticated);
        await page.AddScriptTagAsync(new() { Url = new Uri(fixture.Host.BaseAddress, "/js/forum-widget.js").AbsoluteUri });
        await Assertions.Expect(page.Locator("#portal-notifications-widget")).ToHaveTextAsync("Loading notifications...");
        Assert.Equal(0, Volatile.Read(ref reads));

        await page.EvaluateAsync("""
            () => {
                window.testWidgetHidden = false;
                document.dispatchEvent(new Event('visibilitychange'));
            }
            """);
        await Assertions.Expect(page.GetByText("Feed 1", new() { Exact = true })).ToBeVisibleAsync();
        await page.EvaluateAsync("""
            () => {
                window.dispatchEvent(new PageTransitionEvent('pagehide', { persisted: true }));
                window.dispatchEvent(new PageTransitionEvent('pageshow', { persisted: true }));
            }
            """);
        await Assertions.Expect(page.GetByText("Feed 2", new() { Exact = true })).ToBeVisibleAsync();
        await page.Clock.RunForAsync(60000);
        if (authenticated)
        {
            await Assertions.Expect(page.GetByText("Feed 3", new() { Exact = true })).ToBeVisibleAsync();
        }

        Assert.Equal(authenticated ? 3 : 2, Volatile.Read(ref reads));
        fixture.AssertNoBrowserErrors();
    }

    [Fact]
    public async Task ServerStatus_QueuesFreshMapReadAfterInFlightPoll()
    {
        await using var fixture = await BrowserFixture.CreateAsync();
        var page = fixture.Page;
        var reads = 0;
        var firstReadStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFirstRead = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await page.RouteAsync("**/ServerAdmin/GetCurrentMap/review-server", async route =>
        {
            var read = Interlocked.Increment(ref reads);
            if (read == 1)
            {
                firstReadStarted.TrySetResult();
                await releaseFirstRead.Task.WaitAsync(TimeSpan.FromSeconds(10));
            }

            var map = read == 1 ? "old-map" : "new-map";
            await route.FulfillAsync(new()
            {
                ContentType = "application/json",
                Body = JsonSerializer.Serialize(new { success = true, currentMap = map })
            });
        });
        await page.GotoAsync(new Uri(fixture.Host.BaseAddress, "/Identity/Account/Login").AbsoluteUri);
        await page.SetContentAsync("<span id=\"currentMapName\"></span>");
        foreach (var script in new[] { "/lib/jquery/dist/jquery.min.js", "/js/async-data.js", "/js/rcon-utils.js", "/js/rcon-server-status.js" })
        {
            await page.AddScriptTagAsync(new() { Url = new Uri(fixture.Host.BaseAddress, script).AbsoluteUri });
        }

        await page.EvaluateAsync("""
            () => {
                RconServerStatus.init({ serverId: 'review-server' });
                RconServerStatus.start();
            }
            """);
        await firstReadStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await page.EvaluateAsync("() => { window.afterMapChange = RconServerStatus.load(); }");
        releaseFirstRead.TrySetResult();
        await page.EvaluateAsync("async () => { await window.afterMapChange; }");
        await Assertions.Expect(page.Locator("#currentMapName")).ToHaveTextAsync("new-map");
        Assert.Equal(2, Volatile.Read(ref reads));
        await page.EvaluateAsync("() => RconServerStatus.dispose()");
        fixture.AssertNoBrowserErrors();
    }

    [Fact]
    public async Task Poller_CoalescesRefreshesAndSchedulesOnlyAfterCompletion()
    {
        await using var fixture = await BrowserFixture.CreateAsync();
        var page = fixture.Page;
        await page.GotoAsync(new Uri(fixture.Host.BaseAddress, "/Identity/Account/Login").AbsoluteUri);
        await page.AddScriptTagAsync(new()
        {
            Url = new Uri(fixture.Host.BaseAddress, "/js/async-data.js").AbsoluteUri
        });
        await page.Clock.InstallAsync();
        await page.EvaluateAsync("""
            () => {
                const counter = document.createElement('span');
                counter.id = 'poller-count';
                counter.textContent = '0';
                document.body.append(counter);
                let calls = 0;
                window.testPoller = PortalAsync.createPoller({
                    intervalMs: 1000,
                    load: async () => {
                        counter.textContent = String(++calls);
                        if (calls === 1) await new Promise(resolve => window.releasePoller = resolve);
                    }
                });
                window.testPoller.start();
                window.testPoller.refresh();
            }
            """);
        await Assertions.Expect(page.Locator("#poller-count")).ToHaveTextAsync("1");
        await page.Clock.RunForAsync(30000);
        await Assertions.Expect(page.Locator("#poller-count")).ToHaveTextAsync("1");
        await page.EvaluateAsync("async () => { window.releasePoller(); await window.testPoller.refresh(); }");
        await page.Clock.RunForAsync(1000);
        await Assertions.Expect(page.Locator("#poller-count")).ToHaveTextAsync("2");
        await page.EvaluateAsync("() => window.testPoller.dispose()");
        await page.Clock.RunForAsync(10000);
        await Assertions.Expect(page.Locator("#poller-count")).ToHaveTextAsync("2");
        fixture.AssertNoBrowserErrors();
    }
}
