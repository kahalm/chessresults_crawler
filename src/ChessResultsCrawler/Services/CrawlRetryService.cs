using System.Collections.Concurrent;
using ChessResultsCrawler.Data;
using ChessResultsCrawler.Models;
using Microsoft.EntityFrameworkCore;

namespace ChessResultsCrawler.Services;

/// <summary>
/// Zweiter und dritter Anlauf fuer Crawls, die an einer 5xx-Antwort von chess-results scheiterten (30.12.2026:
/// kurze 503-Phase, drei Turniere blieben liegen, weil die Abruf-Versuche nur rund 20 s ueberbruecken).
///
/// <para>Der gescheiterte Auftrag bleibt auf <see cref="CrawlJobStatus.Failed"/>, und nach der Wartezeit entsteht
/// ein NEUER. So blockiert das Warten weder den einen Worker noch ueber den ActiveKey einen Abruf von Hand.
/// Vorgemerkt wird nur im Speicher: ein Neustart verwirft die Vormerkungen.</para>
/// </summary>
public class CrawlRetryService : BackgroundService
{
    /// <summary>Wartezeit vor dem 2. und 3. Anlauf; danach ist Schluss, damit ein Turnier, dessen Seite dauerhaft
    /// 500 liefert, nicht endlos laeuft.</summary>
    internal static readonly TimeSpan[] Delays = { TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(15) };

    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(30);

    private sealed record Pending(CrawlJobType JobType, int Attempt, DateTime FailedAt, DateTime DueAt);

    /// <summary>Hoechstens eine Vormerkung je Turnier (Schluessel: chess-results-Nummer).</summary>
    private readonly ConcurrentDictionary<string, Pending> _pending = new();
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IBackgroundTaskQueue _queue;
    private readonly ILogger<CrawlRetryService> _logger;

    public CrawlRetryService(IServiceScopeFactory scopeFactory, IBackgroundTaskQueue queue, ILogger<CrawlRetryService> logger)
    {
        _scopeFactory = scopeFactory;
        _queue = queue;
        _logger = logger;
    }

    /// <summary>Der Warteschlangen-Eintrag fuer einen Auftrag; <paramref name="attempt"/> zaehlt ab 1.</summary>
    public static Func<IServiceProvider, CancellationToken, Task> WorkItem(int jobId, int attempt = 1) => async (sp, ct) =>
    {
        var db = sp.GetRequiredService<AppDbContext>();
        var job = await db.CrawlJobs.FindAsync(jobId);
        if (job is null) return;

        var done = await sp.GetRequiredService<CrawlerService>().ExecuteCrawlAsync(job, ct);
        if (done.FailedOnServerError)
            sp.GetRequiredService<CrawlRetryService>().OnServerError(done, attempt, DateTime.UtcNow);
    };

    /// <summary>Merkt den naechsten Anlauf vor oder gibt nach dem letzten auf.</summary>
    internal void OnServerError(CrawlJob job, int attempt, DateTime utcNow)
    {
        if (attempt > Delays.Length)
        {
            _logger.LogError("Crawl failed for {ChessResultsId}: Serverfehler auch im {Attempt}. Anlauf ({Error})",
                job.ChessResultsId, attempt, job.ErrorMessage);
            return;
        }

        var delay = Delays[attempt - 1];
        if (_pending.TryAdd(job.ChessResultsId, new Pending(job.JobType, attempt + 1, utcNow, utcNow + delay)))
            _logger.LogInformation("Crawl {ChessResultsId}: Anlauf {Attempt}/{Max} in {DelayMinutes} min",
                job.ChessResultsId, attempt + 1, Delays.Length + 1, delay.TotalMinutes);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(PollInterval);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
                await RunDueAsync(DateTime.UtcNow, stoppingToken);
        }
        catch (OperationCanceledException) { /* Shutdown */ }
    }

    /// <summary>Reiht alle faelligen Anlaeufe ein und gibt ihre Zahl zurueck.</summary>
    internal async Task<int> RunDueAsync(DateTime utcNow, CancellationToken ct = default)
    {
        var started = 0;
        foreach (var (id, entry) in _pending.Where(p => p.Value.DueAt <= utcNow).OrderBy(p => p.Value.DueAt).ToList())
        {
            _pending.TryRemove(id, out _);
            try
            {
                if (await StartAsync(id, entry, ct)) started++;
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                // Eine Ausnahme aus ExecuteAsync wuerde den ganzen Host beenden.
                _logger.LogError(ex, "Crawl {ChessResultsId}: erneuter Anlauf nicht eingereiht", id);
            }
        }
        return started;
    }

    private async Task<bool> StartAsync(string chessResultsId, Pending entry, CancellationToken ct)
    {
        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        // Inzwischen eingereiht oder gelungen (von Hand, durch RookHub): nicht noch einmal holen.
        // Ein Teil-Abruf ersetzt den vollen nicht.
        var superseded = await db.CrawlJobs.AnyAsync(j => j.ChessResultsId == chessResultsId
            && (j.Status == CrawlJobStatus.Queued || j.Status == CrawlJobStatus.Running
                || (j.Status == CrawlJobStatus.Completed && j.CompletedAt >= entry.FailedAt
                    && (j.JobType == entry.JobType || j.JobType == CrawlJobType.Full))), ct);
        if (superseded) return false;

        var job = new CrawlJob { ChessResultsId = chessResultsId, JobType = entry.JobType };
        db.CrawlJobs.Add(job);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex)
        {
            // Regelfall: ein Auftrag kam zwischen Pruefung und Insert dazwischen (Unique-Index ActiveKey).
            _logger.LogWarning(ex, "Crawl {ChessResultsId}: erneuter Anlauf nicht angelegt", chessResultsId);
            return false;
        }

        if (_queue.TryEnqueue(WorkItem(job.Id, entry.Attempt))) return true;

        job.Status = CrawlJobStatus.Failed;
        job.ErrorMessage = "Queue full — job rejected before start.";
        job.CompletedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(CancellationToken.None);
        _logger.LogWarning("Crawl {ChessResultsId}: erneuter Anlauf verworfen, Warteschlange voll", chessResultsId);
        return false;
    }
}
