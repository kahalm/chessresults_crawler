using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ChessResultsCrawler.Services;

/// <summary>Ein Turnier aus dem Kalender des niederlaendischen Verbands (KNSB).</summary>
public class ParsedKnsbEvent
{
    /// <summary>
    /// Name und Startdatum als Slug (<c>"zomeravondcompetitie-2027-07-19"</c>) — die Kennung dieser Quelle.
    /// Bis Dezember 2026 kam er fertig vom Verband; seither baut ihn
    /// <see cref="KnsbCalendarService.SlugOf"/> nach derselben Regel. Die Nummer der neuen Quelle waere
    /// bequemer, aber RookHubs bestehende Eintraege haengen am Slug.
    /// </summary>
    public string Slug { get; set; } = "";

    public string Name { get; set; } = "";
    public DateOnly StartDate { get; set; }
    public string Url { get; set; } = "";

    /// <summary>"Normaalschaak", "Rapidschaak" oder "Snelschaak"; <c>null</c>, wenn die Quelle nichts nennt.</summary>
    public string? Speed { get; set; }

    /// <summary>Als "Internetschaak" gefuehrt — kein Spielort.</summary>
    public bool Online { get; set; }

    /// <summary>
    /// Der Ort, wie der Veranstalter ihn eintraegt ("Utrecht", auch "1749AJ Warmenhuizen" oder bei
    /// Online-Terminen "Tornelo.com"); <c>null</c>, wenn er fehlt (Runden eines groesseren Turniers).
    /// </summary>
    public string? City { get; set; }

    /// <summary>Freitext-Anschrift ohne Umbrueche, oft mit Postleitzahl; <c>null</c>, wenn sie fehlt.</summary>
    public string? Address { get; set; }
}

/// <summary>
/// Der Terminkalender des niederlaendischen Verbands (KNSB).
///
/// <para><b>Seit Dezember 2026 liegt er auf schaakkalender.nl.</b> Bis dahin stand er als WordPress-Liste auf
/// schaakbond.nl; die antwortet weiter mit HTTP 200 und JSON, aber LEER. Die Kalenderseiten des Verbands
/// (schaakbond.nl/toernooien/) binden stattdessen ein Widget ein, das <b>eine</b> oeffentliche JSON-Datei liest:
/// <c>https://schaakkalender.nl/events/list.json</c> (2026-12-23: 207 Termine, rund 600 KB, kein Blaettern).
/// Die robots.txt sperrt nur <c>/users</c>.</para>
///
/// <para><b>Dieselben Turniere.</b> Der alte Slug laesst sich aus Name und Startdatum nachbilden: 136 der 140
/// kuenftigen RookHub-Eintraege dieser Quelle fanden sich so wieder, die uebrigen vier heissen beim Verband
/// inzwischen anders.</para>
///
/// <para><b>Personenbezogene Felder bleiben liegen.</b> Die Datei nennt zu jedem Termin Kontaktperson, E-Mail
/// und Telefon. Sie werden weder gelesen noch protokolliert — auch nicht in Tests.</para>
///
/// <para><b>Ort und Anschrift</b> (<c>city</c>, <c>address</c>) gehen unveraendert mit, nur ohne Umbrueche: am
/// 2026-12-24 hatten 178 von 206 Terminen einen Ort und 174 eine Anschrift. Was davon ein Spielort ist,
/// entscheidet RookHub.</para>
///
/// <para><b>Das Enddatum (<c>date_end</c>) bleibt bewusst liegen</b>: die Datei nennt nur Termine, die noch nicht
/// begonnen haben — ein laufendes Turnier saehe fuer RookHubs Verschwunden-Erkennung wie abgesagt aus.</para>
/// </summary>
public class KnsbCalendarService
{
    internal const string AllowedHost = "schaakkalender.nl";

    internal const string EventsUrl = "https://schaakkalender.nl/events/list.json";

    /// <summary>"Internetschaak" — die Online-Kategorie (gemessen 2026-12-23).</summary>
    private const int OnlineCategoryId = 9;

    private static readonly Regex ClockTime = new(@"\b\d{1,2}[:.]\d{2}\b", RegexOptions.Compiled);

    private static readonly Regex Whitespace = new(@"\s+", RegexOptions.Compiled);

    private readonly HttpClient _http;
    private readonly ILogger<KnsbCalendarService> _log;

    public KnsbCalendarService(HttpClient http, ILogger<KnsbCalendarService> log)
    {
        _http = http;
        _log = log;
    }

    public async Task<List<ParsedKnsbEvent>> FetchAsync(DateOnly from, CancellationToken ct = default)
    {
        var all = ParseEvents(await GetAsync(EventsUrl, ct));

        // Genau so fiel die alte Adresse aus: HTTP 200, gueltiges JSON, keine Zeile.
        if (all.Count == 0)
            _log.LogWarning("KNSB: {Url} lieferte keinen einzigen Termin — Quelle umgezogen oder umgebaut?", EventsUrl);

        var events = all.Where(e => e.StartDate >= from).OrderBy(e => e.StartDate).ToList();
        _log.LogInformation(
            "KNSB-Kalender ab {From}: {Count} Turniere, {Online} online, Bedenkzeit {Normal}/{Rapid}/{Blitz} (Normaal/Rapid/Snelschaak)",
            from, events.Count, events.Count(e => e.Online),
            events.Count(e => e.Speed == "Normaalschaak"),
            events.Count(e => e.Speed == "Rapidschaak"),
            events.Count(e => e.Speed == "Snelschaak"));
        return events;
    }

    private async Task<string> GetAsync(string url, CancellationToken ct)
    {
        var target = new Uri(url);
        EnsureAllowedTarget(target);

        using var response = await _http.GetAsync(target, ct);
        var body = await response.Content.ReadAsStringAsync(ct);
        var status = (int)response.StatusCode;
        var mediaType = response.Content.Headers.ContentType?.MediaType;
        try
        {
            // Eine Fehlerantwort ist KEIN leerer Kalender. Und eine Sperrseite (HTTP 200, text/html) wird
            // gemeldet, nicht umgangen.
            if (!response.IsSuccessStatusCode) throw new SourceResponseException("KNSB", status, mediaType, SourceResponse.ExcerptOf(body));
            SourceResponse.EnsureJson("KNSB", status, mediaType, body);
        }
        catch (SourceResponseException ex)
        {
            _log.LogWarning("{Message}", ex.Message);
            throw;
        }
        return body;
    }

    /// <summary>Die Termine aus <c>{"items": [...]}</c>, je Slug genau einer.</summary>
    internal static List<ParsedKnsbEvent> ParseEvents(string json)
    {
        var results = new List<ParsedKnsbEvent>();
        using var document = JsonDocument.Parse(json);
        if (document.RootElement.ValueKind != JsonValueKind.Object
            || !document.RootElement.TryGetProperty("items", out var items)
            || items.ValueKind != JsonValueKind.Array) return results;

        var rows = items.EnumerateArray().Where(r => r.ValueKind == JsonValueKind.Object).ToList();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        // Nach Nummer: bei zwei gleichnamigen Terminen am selben Tag behaelt immer derselbe den blanken Slug.
        foreach (var row in rows.OrderBy(r => Number(r, "event_id") ?? int.MaxValue))
        {
            if (Number(row, "event_id") is not { } id || Text(row, "name") is not { Length: > 0 } name) continue;
            if (!DateOnly.TryParseExact(Text(row, "date_start"), "yyyy-MM-dd", CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out var start)) continue;
            if (row.TryGetProperty("hidden", out var hidden) && hidden.ValueKind == JsonValueKind.True) continue;

            // "proxy_for" = einzelner Termin eines groesseren Turniers. Manche Veranstalter tragen dort ihr
            // Tagesprogramm ein ("Ronde 1 13:00", "Schakersmaaltijd 18:00"): das ist kein eigener Termin. Ob das
            // Turnier selbst dasteht, sagt nichts: hat es begonnen, fehlt es, und der Rest des Programms bleibt.
            var parentId = Number(row, "proxy_for");
            if (parentId is not null && ClockTime.IsMatch(name)) continue;

            var slug = SlugOf(name, start);
            if (!seen.Add(slug) && !seen.Add(slug = $"{slug}-{id}")) continue;

            results.Add(new ParsedKnsbEvent
            {
                Slug = slug,
                Name = DisplayName(name, parentId is null ? null : Text(row, "parent_name")),
                StartDate = start,
                Url = parentId is { } parent
                    ? $"https://{AllowedHost}/events/{parent}?round={id}"
                    : $"https://{AllowedHost}/events/{id}",
                Speed = row.TryGetProperty("speed", out var speed) && speed.ValueKind == JsonValueKind.Object
                    ? Text(speed, "name") : null,
                Online = HasCategory(row, OnlineCategoryId),
                City = OneLine(Text(row, "city")),
                Address = OneLine(Text(row, "address")),
            });
        }
        return results;
    }

    /// <summary>"Ronde 4" allein sagt im Verzeichnis nichts — der Name des Turniers gehoert davor.</summary>
    private static string DisplayName(string name, string? parentName) =>
        parentName is { Length: > 0 } && !name.Contains(parentName, StringComparison.OrdinalIgnoreCase)
            ? $"{parentName}, {name}" : name;

    /// <summary>
    /// Der Slug, den WordPress aus Name und Startdatum gebildet haette: Akzente weg, klein, Punkt/Schraegstrich/
    /// Gedankenstrich und Leerraum als "-", alles Uebrige gestrichen. Aus dem NAMEN DER QUELLE, nicht aus dem
    /// Anzeigenamen. An dieser Regel haengt die Kennung der bestehenden RookHub-Eintraege.
    /// </summary>
    internal static string SlugOf(string name, DateOnly start)
    {
        var slug = new StringBuilder();
        foreach (var c in name.Normalize(NormalizationForm.FormD).ToLowerInvariant())
        {
            if (char.IsAsciiLetterOrDigit(c) || c == '_') slug.Append(c);
            else if (c is '.' or '/' or '-' or '–' or '—' || char.IsWhiteSpace(c))
            {
                if (slug.Length > 0 && slug[^1] != '-') slug.Append('-');
            }
        }
        return $"{slug.ToString().Trim('-')}-{start:yyyy-MM-dd}";
    }

    // ----- Hilfen ------------------------------------------------------------

    private static string? Text(JsonElement row, string name) =>
        row.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? WebUtility.HtmlDecode(value.GetString())?.Trim() : null;

    /// <summary>
    /// Mehrzeiligen Freitext zu einer Zeile machen: Umbrueche werden zum Komma, uebriger Leerraum zu einem
    /// Leerzeichen. Ein Feld ohne Buchstaben und Ziffern ("- ") gilt als leer.
    /// </summary>
    internal static string? OneLine(string? text)
    {
        if (text is null || !text.Any(char.IsLetterOrDigit)) return null;
        var lines = text.Split(['\r', '\n'])
            .Select(line => Whitespace.Replace(line, " ").Trim(' ', ',')).Where(line => line.Length > 0);
        return string.Join(", ", lines);
    }

    private static int? Number(JsonElement row, string name) =>
        row.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number
        && value.TryGetInt32(out var n) ? n : null;

    private static bool HasCategory(JsonElement row, int id) =>
        row.TryGetProperty("categories", out var list) && list.ValueKind == JsonValueKind.Array
        && list.EnumerateArray().Any(c => c.ValueKind == JsonValueKind.Object && Number(c, "category_id") == id);

    internal static void EnsureAllowedTarget(Uri url) => SourceHostGuard.Ensure(url, AllowedHost);
}
