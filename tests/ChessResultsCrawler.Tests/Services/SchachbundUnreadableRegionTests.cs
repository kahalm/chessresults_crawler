using System.Net;
using ChessResultsCrawler.Data;
using ChessResultsCrawler.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace ChessResultsCrawler.Tests.Services;

/// <summary>
/// Eine Region, deren Seite nicht lesbar ist, fehlt nicht still in der Antwort — RookHub hielte ihre Turniere nach
/// zwei Naechten fuer zurueckgezogen.
/// </summary>
public class SchachbundUnreadableRegionTests
{
    private static readonly DateOnly From = new(2026, 9, 1);

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now = new(2026, 9, 1, 2, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    /// <summary>
    /// Zwei Regionen ohne Feed; <see cref="Broken"/> antwortet mit 500, <see cref="Empty"/> mit 200 und der
    /// Cookie-Zwischenseite.
    /// </summary>
    private sealed class Site : HttpMessageHandler
    {
        public readonly HashSet<string> Broken = [];
        public readonly HashSet<string> Empty = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var path = request.RequestUri!.AbsolutePath;
            var region = new[] { "schach960", "problemschach" }.FirstOrDefault(path.Contains);
            if (region is not null && Broken.Contains(region))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError));
            var html = region is null
                ? "<a href=\"turnierdatenbank-schach960.html\"></a><a href=\"turnierdatenbank-problemschach.html\"></a>"
                : Empty.Contains(region)
                ? "Einen Moment …<script>document.cookie=\"dwzc=1\"; location.reload()</script>"
                : $"<div class=\"layout_teaser\"><div class=\"event_titel\"><a href=\"turnierdetails/{region}-cup.html\" "
                  + $"title=\"{region} (12.09.2026)\">{region}</a></div><div class=\"more\"></div></div>";
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(html) });
        }
    }

    private readonly Clock _clock = new();
    private readonly Site _site = new();
    private readonly string _database = Guid.NewGuid().ToString();

    /// <summary>Jeder Lauf wie nach einem Neustart: nur die Datenbank ist dieselbe.</summary>
    private async Task<string[]> RunAsync(DateOnly? from = null)
    {
        await using var provider = new ServiceCollection()
            .AddDbContext<AppDbContext>(o => o.UseInMemoryDatabase(_database)).BuildServiceProvider();
        var memory = new SchachbundRegionMemory(provider.GetRequiredService<IServiceScopeFactory>(),
            NullLogger<SchachbundRegionMemory>.Instance, _clock);
        var service = new SchachbundCalendarService(new HttpClient(_site), memory,
            NullLogger<SchachbundCalendarService>.Instance) { Delay = TimeSpan.Zero };
        return [.. (await service.FetchAsync(from ?? From)).Select(e => e.EventId).Order()];
    }

    [Fact]
    public async Task FetchAsync_RegionUnreadableTwoNights_KeepsItsLastKnownEvents()
    {
        Assert.Equal(["problemschach-cup", "schach960-cup"], await RunAsync());

        _site.Broken.Add("schach960");
        for (var night = 0; night < 2; night++)
        {
            _clock.Now += TimeSpan.FromDays(1);
            Assert.Equal(["problemschach-cup", "schach960-cup"], await RunAsync());
        }

        // Vergangenes kommt auch aus dem gemerkten Stand nicht zurueck.
        Assert.Empty(await RunAsync(new DateOnly(2026, 9, 13)));
    }

    [Fact]
    public async Task FetchAsync_RegionUnreadableWithoutKnownState_FailsInsteadOfReturningAPartialList()
    {
        _site.Broken.Add("schach960");
        await Assert.ThrowsAsync<HttpRequestException>(() => RunAsync());

        // Der Durchgang hat die lesbare Region trotzdem gemerkt.
        _site.Broken.Clear();
        _site.Broken.Add("problemschach");
        Assert.Equal(["problemschach-cup", "schach960-cup"], await RunAsync());
    }

    [Fact]
    public async Task FetchAsync_RegionUnreadableForWeeks_CountsAsGone()
    {
        await RunAsync();
        _site.Broken.Add("schach960");
        await RunAsync();

        _clock.Now += SchachbundRegionMemory.KeepFor + TimeSpan.FromHours(1);
        Assert.Equal(["problemschach-cup"], await RunAsync());

        // Wieder lesbar, danach erneut gestoert: die Frist beginnt neu.
        _site.Broken.Clear();
        await RunAsync();
        _site.Broken.Add("schach960");
        Assert.Equal(["problemschach-cup", "schach960-cup"], await RunAsync());
    }

    [Fact]
    public async Task FetchAsync_RegionNeverReadable_StopsBlockingTheOthersDespiteRestarts()
    {
        _site.Broken.Add("schach960");
        await Assert.ThrowsAsync<HttpRequestException>(() => RunAsync());
        _clock.Now += SchachbundRegionMemory.WaitForUnknown;
        await Assert.ThrowsAsync<HttpRequestException>(() => RunAsync());

        for (var night = 0; night < 10; night++)
        {
            _clock.Now += TimeSpan.FromDays(1);
            Assert.Equal(["problemschach-cup"], await RunAsync());
        }
    }

    [Fact]
    public async Task FetchAsync_PageWithoutEvents_CountsAsUnreadableWhileTheLastStateHasUpcomingOnes()
    {
        await RunAsync();
        _site.Empty.Add("schach960");
        for (var night = 0; night < 3; night++)
        {
            _clock.Now += TimeSpan.FromDays(1);
            Assert.Equal(["problemschach-cup", "schach960-cup"], await RunAsync());
        }

        _clock.Now += SchachbundRegionMemory.KeepFor;
        Assert.Equal(["problemschach-cup"], await RunAsync());
    }

    [Fact]
    public async Task FetchAsync_PageWithoutEventsAfterTheLastOneIsOver_IsReadAsEmpty()
    {
        await RunAsync();
        _site.Empty.Add("schach960");
        Assert.Empty(await RunAsync(new DateOnly(2026, 9, 13)));

        // Als leer gelesen und so gemerkt: der alte Termin kommt nicht wieder.
        Assert.Equal(["problemschach-cup"], await RunAsync());
    }
}
