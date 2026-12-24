using System.Net;
using ChessResultsCrawler.Services;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace ChessResultsCrawler.Tests.Services;

/// <summary>
/// Der Kalender des niederlaendischen Verbands (KNSB). Fixture: zwoelf Termine aus
/// schaakkalender.nl/events/list.json (2026-12-23), OHNE Kontaktperson, E-Mail und Telefon.
/// </summary>
public class KnsbCalendarServiceTests
{
    private static readonly string Fixture =
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "knsb-events.json"));

    private static List<ParsedKnsbEvent> Events() => KnsbCalendarService.ParseEvents(Fixture);

    private sealed class Handler(HttpStatusCode status, string body, List<string>? requests = null) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            requests?.Add(request.RequestUri!.ToString());
            return Task.FromResult(new HttpResponseMessage(status)
            {
                Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json"),
            });
        }
    }

    /// <summary>
    /// RookHubs bestehende Eintraege haengen am Slug der ALTEN Quelle. Rechts stehen Slugs aus dem Bestand:
    /// weicht die Nachbildung ab, wird jedes Turnier doppelt angelegt und das alte zurueckgezogen.
    /// </summary>
    [Theory]
    [InlineData("2512 Kerstschaaktoernooi Denksportcentrum Dijckzigt", "2026-12-25", "2512-kerstschaaktoernooi-denksportcentrum-dijckzigt-2026-12-25")]
    [InlineData("(open) LK snelschaken", "2026-12-27", "open-lk-snelschaken-2026-12-27")]
    [InlineData("Open Capels Jeugdkampioenschap 2026 (OCJK 2026) ", "2026-12-30", "open-capels-jeugdkampioenschap-2026-ocjk-2026-2026-12-30")]
    [InlineData("2027 Chess.com Botwinnik Open", "2027-01-01", "2027-chess-com-botwinnik-open-2027-01-01")]
    public void SlugOf_RebuildsTheSlugOfTheOldSource(string name, string start, string slug) =>
        Assert.Equal(slug, KnsbCalendarService.SlugOf(name, DateOnly.Parse(start)));

    [Theory]
    [InlineData("Café – Schaak & Dam ’87", "cafe-schaak-dam-87-2027-01-01")]
    [InlineData("--- 5/6 mei...", "5-6-mei-2027-01-01")]
    public void SlugOf_DropsAccentsAndPunctuation(string name, string slug) =>
        Assert.Equal(slug, KnsbCalendarService.SlugOf(name, new DateOnly(2027, 1, 1)));

    [Fact]
    public void ParseEvents_ReadsNameDateSpeedAndLink()
    {
        var e = Events().Single(x => x.Slug == "open-lk-snelschaken-2026-12-27");

        Assert.Equal("(open) LK snelschaken", e.Name);
        Assert.Equal(new DateOnly(2026, 12, 27), e.StartDate);
        Assert.Equal("Snelschaak", e.Speed);
        Assert.Equal("https://schaakkalender.nl/events/9309", e.Url);
        Assert.False(e.Online);
    }

    /// <summary>Ort und Anschrift im Wortlaut der Quelle, Umbrueche werden zum Komma, Leeres zu null.</summary>
    [Fact]
    public void ParseEvents_PassesCityAndAddressAsOneLine()
    {
        Assert.Equal("Elsloo", Events().Single(x => x.Slug == "open-lk-snelschaken-2026-12-27").City);
        Assert.Null(Events().Single(x => x.Slug == "ronde-4-2027-01-18").City);

        var events = KnsbCalendarService.ParseEvents(
            """
            {"items":[{"event_id":1,"name":"A","date_start":"2027-01-01","city":"Utrecht ","address":"\tDenksportcentrum Dijckzigt\nBoorstraat 107\t\r\n3513 SE  Utrecht"},
             {"event_id":2,"name":"B","date_start":"2027-01-02","city":"Rijswijk","address":"- "},
             {"event_id":3,"name":"C","date_start":"2027-01-03","city":"Breda","address":"\n"},
             {"event_id":4,"name":"D","date_start":"2027-01-04","city":"","address":null}]}
            """);

        Assert.Equal(
            [("Utrecht", "Denksportcentrum Dijckzigt, Boorstraat 107, 3513 SE Utrecht"), ("Rijswijk", null), ("Breda", null), (null, null)],
            events.Select(e => ((string?)e.City, e.Address)));

        var dto = ChessResultsCrawler.DTOs.KnsbEventResponse.FromParsed(events[0]);
        Assert.Equal(("Utrecht", events[0].Address), (dto.City!, dto.Address));
    }

    [Fact]
    public void ParseEvents_MarksInternetschaakAsOnline() =>
        Assert.Equal(new DateOnly(2027, 4, 16), Assert.Single(Events(), e => e.Online).StartDate);

    /// <summary>Ein Einzeltermin behaelt seine Kennung ("ronde-4-…"), heisst aber nach dem Turnier.</summary>
    [Fact]
    public void ParseEvents_RoundOfAnEvent_KeepsTheSlugAndNamesTheEvent()
    {
        var round = Events().Single(e => e.Slug == "ronde-4-2027-01-18");
        Assert.Equal("Open Kampioenschap Wassenaar 9, Ronde 4", round.Name);
        Assert.Equal("https://schaakkalender.nl/events/9157?round=9163", round.Url);

        // Der Turniername steht schon im Termin: nicht verdoppeln.
        Assert.Contains(Events(), e => e.Name == "KNSB competitie 2026-2027 ronde 6");
    }

    /// <summary>Das Tagesprogramm eines Turniers, das selbst in der Liste steht, sind keine Turniere.</summary>
    [Fact]
    public void ParseEvents_SkipsTheDayProgrammeOfAListedEvent()
    {
        var events = Events();

        Assert.Equal(10, events.Count);
        Assert.Contains(events, e => e.Name.StartsWith("39e Hein de Vries"));
        Assert.DoesNotContain(events, e => e.Name.Contains("13:00") || e.Name.Contains("Schakersmaaltijd"));
    }

    /// <summary>
    /// Hat das Turnier begonnen, faellt es aus der Datei, seine restlichen Programmpunkte bleiben stehen. Runden
    /// ohne Uhrzeit behalten ihre bisherige Kennung.
    /// </summary>
    [Fact]
    public void ParseEvents_SkipsTheDayProgrammeOfAnEventThatHasBegun()
    {
        var events = KnsbCalendarService.ParseEvents(
            """
            {"items":[{"event_id":9405,"name":"Ronde 3 13:00","parent_name":"39e Hein de Vries","proxy_for":9402,"date_start":"2026-12-30"},
             {"event_id":9411,"name":"Prijsuitreiking circa 17:00","parent_name":"39e Hein de Vries","proxy_for":9402,"date_start":"2026-12-31"},
             {"event_id":9163,"name":"Ronde 4","parent_name":"Open Wassenaar","proxy_for":9157,"date_start":"2027-01-18"},
             {"event_id":1,"name":"Snelschaak 19:30","proxy_for":null,"date_start":"2027-01-20"}]}
            """);

        Assert.Equal(["ronde-4-2027-01-18", "snelschaak-1930-2027-01-20"], events.Select(e => e.Slug).Order());
    }

    [Fact]
    public void ParseEvents_SkipsUnusableAndHiddenRows_AndKeepsSlugsUnique()
    {
        var events = KnsbCalendarService.ParseEvents(
            """
            {"items":[{"event_id":5,"name":"Twee","date_start":"2027-01-01"},
             {"event_id":4,"name":"Twee","date_start":"2027-01-01"},
             {"event_id":1,"name":"","date_start":"2027-01-01"},
             {"event_id":2,"name":"Ohne Datum","date_start":null},
             {"event_id":3,"name":"Versteckt","date_start":"2027-01-01","hidden":true}, 7]}
            """);

        Assert.Equal([("twee-2027-01-01", 4), ("twee-2027-01-01-5", 5)],
            events.Select(e => (e.Slug, int.Parse(e.Url[(e.Url.LastIndexOf('/') + 1)..]))));
        Assert.Null(events[0].Speed);
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("""{"events":[]}""")]
    public void ParseEvents_ReturnsNothingForAnotherStructure(string json) =>
        Assert.Empty(KnsbCalendarService.ParseEvents(json));

    // ----- Abruf ---------------------------------------------------------------

    [Fact]
    public async Task FetchAsync_IsOneRequest_AndDropsEarlierEvents()
    {
        var requests = new List<string>();
        var service = new KnsbCalendarService(new HttpClient(new Handler(HttpStatusCode.OK, Fixture, requests)),
            NullLogger<KnsbCalendarService>.Instance);

        var events = await service.FetchAsync(new DateOnly(2027, 1, 1));

        Assert.Equal("https://schaakkalender.nl/events/list.json", Assert.Single(requests));
        Assert.All(events, e => Assert.True(e.StartDate >= new DateOnly(2027, 1, 1)));
        Assert.Equal(events.OrderBy(e => e.StartDate).Select(e => e.Slug), events.Select(e => e.Slug));
    }

    /// <summary>Fehlerstatus ist kein leerer Kalender (frueher kam hier still eine leere Liste).</summary>
    [Fact]
    public async Task FetchAsync_ErrorStatus_FailsInsteadOfReturningNothing()
    {
        var service = new KnsbCalendarService(new HttpClient(new Handler(HttpStatusCode.NotFound, "{}")),
            NullLogger<KnsbCalendarService>.Instance);

        Assert.Equal(404, (await Assert.ThrowsAsync<SourceResponseException>(
            () => service.FetchAsync(new DateOnly(2027, 1, 1)))).StatusCode);
    }

    /// <summary>So fiel die alte Quelle aus: HTTP 200, JSON, null Termine — wochenlang unbemerkt.</summary>
    [Fact]
    public async Task FetchAsync_EmptyCalendar_Warns()
    {
        var log = new Mock<ILogger<KnsbCalendarService>>();
        var service = new KnsbCalendarService(
            new HttpClient(new Handler(HttpStatusCode.OK, """{"items":[]}""")), log.Object);

        Assert.Empty(await service.FetchAsync(new DateOnly(2027, 1, 1)));

        log.Verify(l => l.Log(LogLevel.Warning, It.IsAny<EventId>(), It.IsAny<It.IsAnyType>(),
            It.IsAny<Exception?>(), It.IsAny<Func<It.IsAnyType, Exception?, string>>()), Times.Once);
    }

    [Fact]
    public void EnsureAllowedTarget_RefusesAnyOtherHostAndPlainHttp()
    {
        Assert.Throws<InvalidOperationException>(() =>
            KnsbCalendarService.EnsureAllowedTarget(new Uri("https://example.com/events/list.json")));
        Assert.Throws<InvalidOperationException>(() =>
            KnsbCalendarService.EnsureAllowedTarget(new Uri("http://schaakkalender.nl/events/list.json")));

        KnsbCalendarService.EnsureAllowedTarget(new Uri(KnsbCalendarService.EventsUrl));
    }
}
