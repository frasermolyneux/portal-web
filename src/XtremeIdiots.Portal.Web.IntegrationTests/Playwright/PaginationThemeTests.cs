using Microsoft.Playwright;

namespace XtremeIdiots.Portal.Web.IntegrationTests.Playwright;

[Trait("Category", "Browser")]
public class PaginationThemeTests
{
    [Theory]
    [InlineData("light")]
    [InlineData("dark")]
    public async Task PaginationAndFooterControls_AreReadableAndConsistent(string theme)
    {
        await using var fixture = await BrowserFixture.CreateAsync();
        var page = fixture.Page;
        await page.GotoAsync(new Uri(fixture.Host.BaseAddress, "/Identity/Login").AbsoluteUri);
        await page.GetByLabel("Theme").SelectOptionAsync(theme);
        await page.EvaluateAsync("""
            () => new Promise((resolve, reject) => {
                const link = document.createElement('link');
                link.rel = 'stylesheet';
                link.href = '/lib/datatables/css/jquery.dataTables.min.css';
                link.onload = resolve;
                link.onerror = reject;
                document.querySelector('link[href*="/css/app.css"]').before(link);
            })
            """);
        foreach (var script in new[] { "/lib/jquery/dist/jquery.js", "/lib/datatables/jquery.dataTables.min.js", "/js/datatable-page-jump.js" })
        {
            await page.AddScriptTagAsync(new() { Url = new Uri(fixture.Host.BaseAddress, script).AbsoluteUri });
        }

        await page.AddStyleTagAsync(new() { Content = "*, *::before, *::after { transition: none !important; }" });
        await page.EvaluateAsync("""
            () => {
                document.body.insertAdjacentHTML('beforeend', `
                    <table id="pagingTest"></table>
                    <table id="singlePageTest"></table>
                    <ul class="pagination" id="bootstrapPaging">
                        <li class="page-item disabled"><a class="page-link">Previous</a></li>
                        <li class="page-item active"><a class="page-link">1</a></li>
                        <li class="page-item"><a class="page-link" href="#">2</a></li>
                    </ul>`);
                window.pagingStarts = [];
                const table = $('#pagingTest').DataTable({
                    serverSide: true,
                    ajax: (request, callback) => {
                        window.pagingStarts.push(request.start);
                        callback({
                            draw: request.draw, recordsTotal: 100, recordsFiltered: 100,
                            data: Array.from({ length: 10 }, (_, i) => [String(request.start + i)])
                        });
                    },
                    columns: [{ title: 'Row' }]
                });
                PortalDataTableUi.attachPageJump(table);
                const single = $('#singlePageTest').DataTable({
                    data: [['one']], columns: [{ title: 'Row' }]
                });
                PortalDataTableUi.attachPageJump(single, { hideWhenSinglePage: false });
            }
            """);

        var dtCurrent = page.Locator("#pagingTest_paginate .current");
        var dtAction = page.Locator("#pagingTest_paginate .paginate_button").Filter(new() { HasText = "2" });
        var dtDisabled = page.Locator("#pagingTest_previous");
        var bootstrapCurrent = page.Locator("#bootstrapPaging .active .page-link");
        var bootstrapAction = page.Locator("#bootstrapPaging .page-item:not(.active):not(.disabled) .page-link");
        var bootstrapDisabled = page.Locator("#bootstrapPaging .disabled .page-link");

        foreach (var control in new[]
        {
            dtCurrent, dtAction, dtDisabled, bootstrapCurrent, bootstrapAction, bootstrapDisabled,
            page.Locator("#pagingTest_pageJumpInput"), page.Locator("#singlePageTest_pageJumpInput"),
            page.Locator("#pagingTest_length select"), page.Locator("#pagingTest_length label"),
            page.Locator("#pagingTest_info"), page.Locator("#pagingTest_pageJumpContainer label"),
            page.Locator("#pagingTest_pageJumpContainer .dt-page-jump__total")
        })
        {
            var contrast = await ContrastAsync(control);
            Assert.True(contrast >= 4.5, $"{theme}: {await control.EvaluateAsync<string>("e => e.outerHTML")} has contrast {contrast:F2}");
            Assert.Equal("1", await control.EvaluateAsync<string>("e => getComputedStyle(e).opacity"));
        }

        Assert.Equal(await BackgroundAsync(dtCurrent), await BackgroundAsync(bootstrapCurrent));
        Assert.Equal(await BackgroundAsync(dtAction), await BackgroundAsync(bootstrapAction));
        Assert.Equal(await BackgroundAsync(dtDisabled), await BackgroundAsync(bootstrapDisabled));
        Assert.True(await ContrastAsync(dtCurrent, "#pagingTest_paginate .paginate_button:not(.current):not(.disabled)") >= 3);
        Assert.True(await ContrastAsync(dtCurrent, "#pagingTest_previous") >= 3);
        Assert.True(await ContrastAsync(bootstrapCurrent, "#bootstrapPaging .disabled .page-link") >= 3);
        var normalBackground = await BackgroundAsync(dtAction);
        await dtAction.HoverAsync();
        var hoverBackground = await BackgroundAsync(dtAction);
        Assert.NotEqual(normalBackground, hoverBackground);
        Assert.True(await ContrastAsync(dtAction) >= 4.5);
        await bootstrapAction.HoverAsync();
        Assert.Equal(hoverBackground, await BackgroundAsync(bootstrapAction));
        Assert.True(await ContrastAsync(bootstrapAction) >= 4.5);

        await dtAction.ClickAsync();
        await Assertions.Expect(page.Locator("#pagingTest_info")).ToHaveTextAsync("Showing 11 to 20 of 100 entries");
        await page.Locator("#pagingTest_pageJumpInput").FillAsync("5");
        await page.Locator("#pagingTest_pageJumpInput").PressAsync("Enter");
        await Assertions.Expect(page.Locator("#pagingTest_info")).ToHaveTextAsync("Showing 41 to 50 of 100 entries");
        var starts = await page.EvaluateAsync<int[]>("() => window.pagingStarts");
        Assert.Equal([0, 10, 40], starts);
        fixture.AssertNoBrowserErrors();
    }

    private static Task<string> BackgroundAsync(ILocator locator)
        => locator.EvaluateAsync<string>("e => getComputedStyle(e).backgroundColor");

    private static Task<double> ContrastAsync(ILocator locator, string? adjacentSelector = null)
        => locator.EvaluateAsync<double>("""
            (element, adjacentSelector) => {
                const style = getComputedStyle(element);
                const luminance = value => {
                    const channels = value.match(/[\d.]+/g).slice(0, 3).map(Number).map(channel => {
                        const s = channel / 255;
                        return s <= 0.04045 ? s / 12.92 : ((s + 0.055) / 1.055) ** 2.4;
                    });
                    return 0.2126 * channels[0] + 0.7152 * channels[1] + 0.0722 * channels[2];
                };
                const foreground = luminance(adjacentSelector
                    ? getComputedStyle(document.querySelector(adjacentSelector)).backgroundColor
                    : style.color);
                let surface = element;
                let backgroundColor = style.backgroundColor;
                while (backgroundColor === 'rgba(0, 0, 0, 0)' && surface.parentElement) {
                    surface = surface.parentElement;
                    backgroundColor = getComputedStyle(surface).backgroundColor;
                }
                const background = luminance(backgroundColor);
                return (Math.max(foreground, background) + 0.05) / (Math.min(foreground, background) + 0.05);
            }
            """, adjacentSelector);
}
