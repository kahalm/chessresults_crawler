using System.Text.Json;
using ChessResultsCrawler.Data;
using ChessResultsCrawler.Models;
using Microsoft.EntityFrameworkCore;

namespace ChessResultsCrawler.Services;

/// <summary>
/// Der zuletzt gelesene Stand jeder Region der Schachbund-Turnierdatenbank. Er liegt in der Datenbank: ein Neustart
/// verliert weder den Stand noch die laufende Frist.
///
/// <para>RookHub haelt ein Turnier, das zwei Naechte in der Antwort fehlt, fuer zurueckgezogen. Eine Region, deren
/// Seite gerade nicht lesbar ist, darf deshalb nicht einfach fehlen: bis zu <see cref="KeepFor"/> lang steht ihr
/// letzter Stand in der Antwort. Danach gilt die Region als weggefallen.</para>
/// </summary>
public class SchachbundRegionMemory(
    IServiceScopeFactory scopes, ILogger<SchachbundRegionMemory> log, TimeProvider? time = null)
{
    /// <summary>So lange zaehlt eine unlesbare Region als Ausfall und nicht als weggefallen.</summary>
    internal static readonly TimeSpan KeepFor = TimeSpan.FromDays(14);

    /// <summary>
    /// Dieselbe Frist fuer eine Region, die noch nie gelesen wurde. Kuerzer, weil bis dahin der ganze Durchgang
    /// scheitert und auch die lesbaren Regionen nichts Neues liefern.
    /// </summary>
    internal static readonly TimeSpan WaitForUnknown = TimeSpan.FromDays(3);

    private readonly TimeProvider _time = time ?? TimeProvider.System;

    /// <summary>Merkt den Stand einer gelesenen Region.</summary>
    public Task RememberAsync(string region, IReadOnlyList<ParsedSchachbundEvent> rows, CancellationToken ct) =>
        UpdateAsync(region, state =>
        {
            state.EventsJson = JsonSerializer.Serialize(rows);
            state.UnreadableSince = null;
        }, ct);

    /// <summary>Ob der gemerkte Stand Termine enthaelt, die am <paramref name="from"/> noch laufen oder spaeter beginnen.</summary>
    public async Task<bool> HasEventsAsync(string region, DateOnly from, CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var state = await db.SchachbundRegionStates.AsNoTracking().FirstOrDefaultAsync(s => s.Region == region, ct);
        return RowsOf(state)?.Any(row => row.EndDate >= from) == true;
    }

    /// <summary>
    /// Vermerkt einen gescheiterten Abruf. <c>Rows</c> ist der letzte Stand oder <c>null</c>, wenn die Region nie
    /// gelesen wurde; <c>Gone</c>, wenn sie laenger als <see cref="KeepFor"/> (ohne Stand:
    /// <see cref="WaitForUnknown"/>) unlesbar ist.
    /// </summary>
    public async Task<(IReadOnlyList<ParsedSchachbundEvent>? Rows, bool Gone)> UnreadableAsync(
        string region, CancellationToken ct)
    {
        var now = _time.GetUtcNow().UtcDateTime;
        var state = await UpdateAsync(region, s => s.UnreadableSince ??= now, ct);
        var rows = RowsOf(state);
        return (rows, now - state.UnreadableSince > (rows is null ? WaitForUnknown : KeepFor));
    }

    private static List<ParsedSchachbundEvent>? RowsOf(SchachbundRegionState? state) =>
        state?.EventsJson is { } json ? JsonSerializer.Deserialize<List<ParsedSchachbundEvent>>(json) : null;

    private async Task<SchachbundRegionState> UpdateAsync(
        string region, Action<SchachbundRegionState> change, CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var state = await db.SchachbundRegionStates.FirstOrDefaultAsync(s => s.Region == region, ct);
        if (state is null) db.SchachbundRegionStates.Add(state = new SchachbundRegionState { Region = region });
        change(state);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex)
        {
            // Etwa zwei Durchgaenge zugleich, die dieselbe Region neu anlegen. Der laufende Durchgang braucht nur
            // den Stand im Speicher; der naechste schreibt wieder.
            log.LogWarning(ex, "schachbund: Stand der Region {Region} nicht gespeichert", region);
        }
        return state;
    }
}
