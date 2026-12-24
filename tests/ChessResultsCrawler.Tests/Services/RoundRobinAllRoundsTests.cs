using System.Net;
using ChessResultsCrawler.Data;
using ChessResultsCrawler.Models;
using ChessResultsCrawler.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Moq;

namespace ChessResultsCrawler.Tests.Services;

/// <summary>
/// Einzel-Rundenturnier (tnr394375): chess-results zeigt unter <c>art=2&amp;rd=N</c> bei JEDER Runde alle Runden in
/// einer Tabelle. Alle Zeilen landeten in Runde 1, die Brettnummern kollidierten (Duplicate entry), und der
/// Auftrag blieb danach auf Running, weil der Fehlerstatus mit denselben kaputten Zeilen gespeichert wurde.
/// Fixture: die echte Seite, gekuerzt auf Runde 1-3 und 9, Namen ersetzt.
/// </summary>
public class RoundRobinAllRoundsTests : IDisposable
{
    private readonly AppDbContext _db;
    private readonly FailOncePairings _failure = new();
    private readonly List<string> _requests = [];

    public RoundRobinAllRoundsTests()
    {
        _db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning))
            .AddInterceptors(_failure)
            .Options);
    }

    public void Dispose() => _db.Dispose();

    private static readonly string Page =
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "round-robin-all-rounds.html"));

    /// <summary>Wie MariaDB beim eindeutigen Index: jedes Speichern mit neuen Paarungen scheitert.</summary>
    private sealed class FailOncePairings : SaveChangesInterceptor
    {
        public bool Armed { get; set; }

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData data, InterceptionResult<int> result, CancellationToken ct = default) =>
            Armed && data.Context!.ChangeTracker.Entries<Pairing>().Any(e => e.State == EntityState.Added)
                ? throw new DbUpdateException("Duplicate entry '1-1' for key 'IX_Pairings_RoundId_BoardNumber'")
                : base.SavingChangesAsync(data, result, ct);
    }

    private sealed class Handler(Func<HttpRequestMessage, string> route, List<string> requests) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            requests.Add($"{request.Method} {request.RequestUri}");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(route(request)),
                RequestMessage = request,
            });
        }
    }

    private async Task<CrawlJob> RunAsync(Func<HttpRequestMessage, string> route, string tnr)
    {
        if (!_db.Tournaments.Any(t => t.ChessResultsId == tnr))
            _db.Tournaments.Add(new Tournament { ChessResultsId = tnr, Name = "Blitz" });
        var job = new CrawlJob { ChessResultsId = tnr, JobType = CrawlJobType.PairingsOnly, Status = CrawlJobStatus.Queued };
        _db.CrawlJobs.Add(job);
        await _db.SaveChangesAsync();

        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Gluetun:ApiUrl"] = "http://localhost:8000",
            ["Crawler:RetryDelayMs"] = "0",
            ["Crawler:MinDelayMs"] = "0",
            ["Crawler:CrawlMaxAttempts"] = "1",
            ["Crawler:RotateAfterRequests"] = "1000000",
        }).Build();
        return await new CrawlerService(new HttpClient(new Handler(route, _requests)), new HtmlParserService(),
            _db, Mock.Of<ILogger<CrawlerService>>(), config, TestVpnGate.Unused()).ExecuteCrawlAsync(job);
    }

    private static bool IsPairings(HttpRequestMessage r) => r.RequestUri!.Query.Contains("art=2");
    private const string Details = "<html><body><h2>Blitz</h2></body></html>";

    [Fact]
    public async Task ParseIndividualPairingsAsync_WithRound_ReadsOnlyThatRound()
    {
        var parser = new HtmlParserService();

        Assert.Equal([1, 2, 3, 9], await parser.ParseRoundHeadingsAsync(Page));
        Assert.Equal(20, (await parser.ParseIndividualPairingsAsync(Page)).Count);

        var second = await parser.ParseIndividualPairingsAsync(Page, 2);
        Assert.Equal([1, 2, 3, 4, 5], second.Select(p => p.BoardNumber));
        Assert.Equal((10, 6, "0-1"), (second[0].WhiteSnr, second[0].BlackSnr, second[0].Result));
        Assert.StartsWith("Spieler ", second[0].WhiteName);
        Assert.StartsWith("Spieler ", second[0].BlackName);

        Assert.Empty(await parser.ParseIndividualPairingsAsync(Page, 4));
    }

    [Theory]
    [InlineData("1. Runde am 02.12.2018 um 8:30", 1)]
    [InlineData("Round 3 on 2018/12/02 at 09:10", 3)]
    [InlineData("8. Runde", 8)]
    [InlineData("3. Runde verschoben", null)]
    public async Task ParseRoundHeadingsAsync_AcceptsADateBehindTheRound(string heading, int? round)
    {
        var rounds = await new HtmlParserService().ParseRoundHeadingsAsync(
            $"<html><body><table class='CRs1'><tr><td colspan='10'>{heading}</td></tr></table></body></html>");
        Assert.Equal(round is { } r ? [r] : [], rounds);
    }

    [Fact]
    public async Task Crawl_AllRoundsOnOnePage_StoresEachRoundOnce()
    {
        var job = await RunAsync(r => IsPairings(r) ? Page : Details, "99394375");

        Assert.Equal(CrawlJobStatus.Completed, job.Status);
        var perRound = _db.Rounds.Include(r => r.Pairings).OrderBy(r => r.RoundNumber).ToList();
        // Runde 4-8 fehlen in der gekuerzten Fixture: sie bleiben leer, statt fremde Paarungen zu bekommen.
        Assert.Equal([1, 2, 3, 9], perRound.Where(r => r.Pairings.Count > 0).Select(r => r.RoundNumber));
        Assert.All(perRound.Where(r => r.Pairings.Count > 0),
            r => Assert.Equal([1, 2, 3, 4, 5], r.Pairings.Select(p => p.BoardNumber).Order()));
    }

    /// <summary>Unbekanntes Layout mit doppelten Brettnummern: Runde auslassen statt raten oder scheitern.</summary>
    [Fact]
    public async Task Crawl_DuplicateBoardsWithoutHeadings_SkipsTheRound()
    {
        var page = System.Text.RegularExpressions.Regex.Replace(Page, "<tr[^>]*><td class=\"none\".*?</tr>", "")
            .Replace("<h2>", "<a href='tnr1.aspx?art=2&rd=1'>Rd.1</a><h2>");

        var job = await RunAsync(r => IsPairings(r) ? page : Details, "99394376");

        Assert.Equal(CrawlJobStatus.Completed, job.Status);
        Assert.Empty(_db.Pairings);
    }

    /// <summary>Scheitert das Speichern, endet der Auftrag als Failed — nicht fuer immer auf Running.</summary>
    [Fact]
    public async Task Crawl_WhenSavingPairingsFails_JobEndsAsFailed()
    {
        _failure.Armed = true;

        var job = await RunAsync(r => IsPairings(r) ? Page : Details, "99394377");

        Assert.Equal(CrawlJobStatus.Failed, job.Status);
        _db.ChangeTracker.Clear();
        var stored = await _db.CrawlJobs.SingleAsync();
        Assert.Equal(CrawlJobStatus.Failed, stored.Status);
        Assert.NotNull(stored.TournamentId);
        Assert.NotNull(stored.CompletedAt);
        Assert.False(string.IsNullOrEmpty(stored.ErrorMessage));
        Assert.Empty(_db.Pairings);
    }

    // ----- ausgeblendete Turnierdetails --------------------------------------

    private const string HiddenDetails = "<html><body><h2>Blitz</h2><form>" +
        "<input type='hidden' name='__VIEWSTATE' value='vs'><input type='submit' name='cb_alleDetails' value='Turnierdetails anzeigen'></form></body></html>";
    private const string ShownDetails = "<html><body><h2>Blitz</h2><table>" +
        "<tr><td class='CR'>Rundenanzahl</td><td class='CR'>9</td></tr>" +
        "<tr><td class='CR'>Datum</td><td class='CR'>02.12.2018</td></tr>" +
        "<tr><td class='CR'>Turnierauswahl</td><td class='CR'><a href='tnr99394381.aspx'>Gruppe A</a>, <i><b>Blitz</b></i></td></tr>" +
        "</table></body></html>";

    /// <summary>Ein aelteres Turnier zeigt Datum und Rundenzahl erst auf Knopfdruck — ohne sie galt es RookHub ewig als laufend.</summary>
    [Fact]
    public async Task Crawl_HiddenDetails_FetchesDateAndRoundsOnce()
    {
        string Route(HttpRequestMessage r) =>
            r.Method == HttpMethod.Post ? ShownDetails : IsPairings(r) ? Page : HiddenDetails;

        await RunAsync(Route, "99394378");
        await RunAsync(Route, "99394378");

        var tournament = await _db.Tournaments.SingleAsync();
        Assert.Equal("02.12.2018", tournament.DateText);
        Assert.Equal(9, tournament.TotalRounds);
        Assert.Single(_requests, r => r.StartsWith("POST"));
        // Der zweite Crawl sieht die Gruppen nicht und fragt nicht mehr nach: er darf sie nicht loeschen.
        Assert.Equal(["99394381", "99394378"],
            TournamentGroups.Deserialize(tournament.GroupsJson, "99394378").Select(g => g.ChessResultsId));
    }

    /// <summary>Zeigt die Seite ihre Details und keine Auswahl mehr, gibt es die Gruppen wirklich nicht mehr.</summary>
    [Fact]
    public async Task Crawl_ShownDetailsWithoutGroups_ClearsTheGroups()
    {
        await RunAsync(r => IsPairings(r) ? Page : ShownDetails, "99394382");
        Assert.NotNull((await _db.Tournaments.SingleAsync()).GroupsJson);

        await RunAsync(r => IsPairings(r) ? Page : Details, "99394382");
        Assert.Null((await _db.Tournaments.SingleAsync()).GroupsJson);
    }

    /// <summary>
    /// Der Knopf wird nur einmal gedrueckt: was er brachte, muss auch dann gespeichert sein, wenn der Crawl danach
    /// scheitert — sonst bliebe das Turnier bis zum Neustart ohne Datum.
    /// </summary>
    [Fact]
    public async Task Crawl_FailsAfterHiddenDetails_KeepsThemAndTheTournamentOfTheJob()
    {
        await RunAsync(r => r.Method == HttpMethod.Post ? ShownDetails
            : IsPairings(r) ? throw new HttpRequestException("weg") : HiddenDetails, "99394383");

        _db.ChangeTracker.Clear();
        var tournament = await _db.Tournaments.SingleAsync();
        var job = await _db.CrawlJobs.SingleAsync();
        Assert.Equal(CrawlJobStatus.Failed, job.Status);
        Assert.Equal(tournament.Id, job.TournamentId);
        Assert.Equal(("02.12.2018", 9), (tournament.DateText, tournament.TotalRounds));
    }

    [Fact]
    public async Task Crawl_HiddenDetailsWithoutADate_AreNotAskedForAgain()
    {
        string Route(HttpRequestMessage r) =>
            r.Method == HttpMethod.Post ? Details : IsPairings(r) ? Page : HiddenDetails;

        Assert.Equal(CrawlJobStatus.Completed, (await RunAsync(Route, "99394379")).Status);
        await RunAsync(Route, "99394379");

        Assert.Single(_requests, r => r.StartsWith("POST"));
    }

    [Fact]
    public async Task Crawl_HiddenDetailsFail_TheCrawlStillCompletes()
    {
        var job = await RunAsync(r => r.Method == HttpMethod.Post
            ? throw new HttpRequestException("weg") : IsPairings(r) ? Page : HiddenDetails, "99394380");

        Assert.Equal(CrawlJobStatus.Completed, job.Status);
        Assert.Equal(20, _db.Pairings.Count());
    }
}
