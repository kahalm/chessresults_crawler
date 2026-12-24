namespace ChessResultsCrawler.DTOs;

using ChessResultsCrawler.Services;

/// <summary>
/// Ein Turnier aus dem Kalender des niederlaendischen Verbands (KNSB). Das Enddatum
/// fehlt bewusst (siehe <see cref="KnsbCalendarService"/>).
/// </summary>
public class KnsbEventResponse
{
    /// <summary>Name und Startdatum als Slug — deterministische Kennung dieser Quelle.</summary>
    public string Slug { get; set; } = "";

    public string Name { get; set; } = "";
    public string StartDate { get; set; } = "";
    public string Url { get; set; } = "";

    /// <summary>"Normaalschaak"/"Rapidschaak"/"Snelschaak" oder <c>null</c>.</summary>
    public string? Speed { get; set; }

    public bool Online { get; set; }

    /// <summary>Ort im Wortlaut der Quelle oder <c>null</c>; bei Online-Terminen auch der Name der Plattform.</summary>
    public string? City { get; set; }

    /// <summary>Anschrift als eine Zeile oder <c>null</c>.</summary>
    public string? Address { get; set; }

    public static KnsbEventResponse FromParsed(ParsedKnsbEvent e) => new()
    {
        Slug = e.Slug,
        Name = e.Name,
        StartDate = e.StartDate.ToString("yyyy-MM-dd"),
        Url = e.Url,
        Speed = e.Speed,
        Online = e.Online,
        City = e.City,
        Address = e.Address,
    };
}
