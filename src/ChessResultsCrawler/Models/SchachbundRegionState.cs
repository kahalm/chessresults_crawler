namespace ChessResultsCrawler.Models;

/// <summary>Der zuletzt gelesene Stand einer Region der Schachbund-Turnierdatenbank (eine Zeile je Region).</summary>
public class SchachbundRegionState
{
    /// <summary>Der Regions-Schluessel der Uebersichtsseite („nordrhein-westfalen").</summary>
    public string Region { get; set; } = "";

    /// <summary>Die Termine als JSON; <c>null</c>, solange die Region nie gelesen wurde.</summary>
    public string? EventsJson { get; set; }

    /// <summary>Seit wann die Region unlesbar ist (UTC); <c>null</c> nach jedem gelungenen Abruf.</summary>
    public DateTime? UnreadableSince { get; set; }
}
