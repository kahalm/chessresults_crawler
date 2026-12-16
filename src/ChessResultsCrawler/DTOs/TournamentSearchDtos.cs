using ChessResultsCrawler.Services;

namespace ChessResultsCrawler.DTOs;

/// <summary>
/// Eine Zeile der chess-results-Turniersuche. Bewusst flach und ohne Persistenz: der Crawler
/// speichert das Verzeichnis nicht, er reicht es an RookHub durch (siehe TournamentSearchController).
/// </summary>
public class DirectoryTournamentResponse
{
    public string ChessResultsId { get; set; } = "";
    public string Name { get; set; } = "";
    public string? Federation { get; set; }
    public string? State { get; set; }
    /// <summary>ISO-Datum (yyyy-MM-dd) oder null, wenn die Zelle leer/unlesbar war.</summary>
    public string? StartDate { get; set; }
    public string? EndDate { get; set; }
    public string? Location { get; set; }
    public string? TimeControl { get; set; }
    public string? Director { get; set; }
    public string? Organizer { get; set; }
    public string? ChiefArbiter { get; set; }
    public int? Rounds { get; set; }
    public int? PlayerCount { get; set; }
    /// <summary>Rohtext der Spalte, z.B. "3 Hours 36 Min." - fuer Diagnose behalten.</summary>
    public string? LastUpdateText { get; set; }
    /// <summary>
    /// Aus dem relativen Alter gebildeter Zeitpunkt. Naeherung: chess-results rundet die Angabe
    /// grob (Minutenaufloesung erst unterhalb einer Stunde), also nie auf Gleichheit vergleichen.
    /// </summary>
    public DateTime? LastUpdatedApproxUtc { get; set; }

    public static DirectoryTournamentResponse FromParsed(ParsedDirectoryTournament p, DateTime nowUtc) => new()
    {
        ChessResultsId = p.ChessResultsId,
        Name = p.Name,
        Federation = p.Federation,
        State = p.State,
        StartDate = p.StartDate?.ToString("yyyy-MM-dd"),
        EndDate = p.EndDate?.ToString("yyyy-MM-dd"),
        Location = p.LocationText,
        TimeControl = p.TimeControlText,
        Director = p.Director,
        Organizer = p.Organizer,
        ChiefArbiter = p.ChiefArbiter,
        Rounds = p.Rounds,
        PlayerCount = p.PlayerCount,
        LastUpdateText = p.LastUpdateText,
        LastUpdatedApproxUtc = p.LastUpdateAge is { } age ? nowUtc - age : null,
    };
}

/// <summary>Punkte, Platz, Performance-Rating und Elo-Aenderung in EINEM Turnier.</summary>
public class PlayerCardResponse
{
    public string? Name { get; set; }
    public string? Federation { get; set; }
    public string? Club { get; set; }
    public string? IdentNumber { get; set; }
    public string? FideId { get; set; }
    public int? StartingRank { get; set; }
    public int? RatingNational { get; set; }
    public int? RatingInternational { get; set; }
    public int? PerformanceRating { get; set; }
    public int? Rank { get; set; }
    public int? YearOfBirth { get; set; }
    public decimal? Points { get; set; }
    public decimal? RatingChange { get; set; }

    /// <summary>
    /// Tatsaechlich gespielte Partien — NICHT die Rundenzahl des Turniers: in einer Liga wird ein
    /// Spieler nur an einem Teil der Termine aufgestellt.
    /// </summary>
    public int? GamesPlayed { get; set; }

    /// <summary>
    /// Nach welcher Regel <see cref="GamesPlayed"/> zaehlt: 2 = ohne spielfreie Runden und kampflose Partien.
    /// RookHub holt eine Karte erst dann endgueltig neu, wenn der Crawler diese Regel schon kennt.
    /// </summary>
    public int GamesRule { get; set; } = 2;

    /// <summary>Die gespielten Partien einzeln (Runde, Gegner, Farbe und Punkte des Spielers). <c>null</c> = keine Partien-Tabelle.
    /// Das Datum steht nicht auf der Karte, sondern im Rundenplan (<c>/rounds</c>).</summary>
    public List<ParsedCardGame>? Games { get; set; }

    /// <summary>false = das Turnier wurde noch nicht gespielt (kein Fehler).</summary>
    public bool HasResult { get; set; }

    public static PlayerCardResponse FromParsed(ParsedPlayerCard c) => new()
    {
        GamesPlayed = c.GamesPlayed,
        Games = c.Games,
        Name = c.Name,
        Federation = c.Federation,
        Club = c.Club,
        IdentNumber = c.IdentNumber,
        FideId = c.FideId,
        StartingRank = c.StartingRank,
        RatingNational = c.RatingNational,
        RatingInternational = c.RatingInternational,
        PerformanceRating = c.PerformanceRating,
        Rank = c.Rank,
        YearOfBirth = c.YearOfBirth,
        Points = c.Points,
        RatingChange = c.RatingChange,
        HasResult = c.HasResult,
    };
}

/// <summary>Eine Runde mit ihrem Termin.</summary>
public class RoundDateResponse
{
    public int Round { get; set; }
    /// <summary>ISO-Datum (yyyy-MM-dd).</summary>
    public string Date { get; set; } = "";
    public string? Time { get; set; }

    public static RoundDateResponse FromParsed(ParsedRoundDate r) => new()
    {
        Round = r.Number,
        Date = r.Date.ToString("yyyy-MM-dd"),
        Time = r.TimeText,
    };
}

/// <summary>
/// Kopfdaten eines Turniers ohne Import — vor allem die BEDENKZEIT, die die Spielersuche nicht
/// mitliefert. Der Text bleibt roh: welche Klasse daraus wird (Blitz/Schnell/Turnier), entscheidet
/// der Aufrufer.
/// </summary>
public class TournamentInfoResponse
{
    public string TournamentId { get; set; } = "";
    public string? Name { get; set; }
    public string? DateText { get; set; }
    public string? Location { get; set; }
    public string? TimeControl { get; set; }
    /// <summary>Die von chess-results selbst genannte Klasse („Standard"/„Rapid"/„Blitz").</summary>
    public string? TimeControlKind { get; set; }
    public int? TotalRounds { get; set; }

    public static TournamentInfoResponse FromParsed(ParsedTournamentInfo i) => new()
    {
        TournamentId = i.ChessResultsId,
        Name = i.Name,
        DateText = i.DateText,
        Location = i.Location,
        TimeControl = i.TimeControl,
        TimeControlKind = i.TimeControlKind,
        TotalRounds = i.TotalRounds,
    };
}
