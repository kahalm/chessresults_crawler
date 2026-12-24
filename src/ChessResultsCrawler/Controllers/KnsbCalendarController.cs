using ChessResultsCrawler.DTOs;
using ChessResultsCrawler.Services;
using Microsoft.AspNetCore.Mvc;

namespace ChessResultsCrawler.Controllers;

/// <summary>
/// Der Terminkalender des niederlaendischen Verbands (KNSB, schaakkalender.nl). Zustandslos wie die
/// uebrigen Routen.
///
/// <para>Rund 200 kuenftige Eintraege gegen 12 auf chess-results. Enddatum und Ort werden noch nicht
/// uebernommen, siehe <see cref="KnsbCalendarService"/>. Ein Durchgang ist EIN Abruf.</para>
/// </summary>
[ApiController]
[Route("api/knsb-calendar")]
public class KnsbCalendarController : ControllerBase
{
    private readonly KnsbCalendarService _knsb;

    public KnsbCalendarController(KnsbCalendarService knsb)
    {
        _knsb = knsb;
    }

    /// <summary>Turniere, die am <paramref name="from"/> (Vorgabe: heute) noch laufen oder spaeter beginnen.</summary>
    [HttpGet]
    public async Task<ActionResult<List<KnsbEventResponse>>> Calendar(
        [FromQuery] DateOnly? from = null, CancellationToken ct = default)
    {
        var start = from ?? DateOnly.FromDateTime(DateTime.UtcNow);
        // Eine Sperrseite statt JSON (SourceResponseException) wird zentral in der
        // UpstreamErrorMiddleware zur 502 mit Auszug — wie bei jeder anderen JSON-Quelle.
        var events = await _knsb.FetchAsync(start, ct);
        return Ok(events.Select(KnsbEventResponse.FromParsed).ToList());
    }
}
