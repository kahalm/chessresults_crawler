using System.Net;
using ChessResultsCrawler.Data;
using ChessResultsCrawler.Models;
using ChessResultsCrawler.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace ChessResultsCrawler.Tests.Services;

/// <summary>5xx von chess-results: der Auftrag scheitert, wird aber nach Minuten neu eingereiht (Fund 30.12.2026,
/// drei Turniere blieben nach einer kurzen 503-Phase liegen).</summary>
public class CrawlRetryServiceTests : IDisposable
{
    private const string Id = "990001";
    private readonly BackgroundTaskQueue _queue = new(1);
    private readonly ServiceProvider _provider;
    private readonly CrawlRetryService _retry;
    private HttpStatusCode _status = HttpStatusCode.ServiceUnavailable;

    public CrawlRetryServiceTests()
    {
        var dbName = Guid.NewGuid().ToString();
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Gluetun:ApiUrl"] = "http://localhost:8000",
            ["Crawler:RetryDelayMs"] = "0",
            ["Crawler:MinDelayMs"] = "0",
            ["Crawler:CrawlMaxAttempts"] = "1",
            ["Crawler:RotateAfterRequests"] = "1000000",
        }).Build();
        var services = new ServiceCollection();
        services.AddDbContext<AppDbContext>(o => o.UseInMemoryDatabase(dbName)
            .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning)));
        services.AddSingleton<IBackgroundTaskQueue>(_queue);
        services.AddSingleton(sp => new CrawlRetryService(sp.GetRequiredService<IServiceScopeFactory>(), _queue,
            NullLogger<CrawlRetryService>.Instance));
        services.AddScoped(sp => new CrawlerService(new HttpClient(new StatusHandler(() => _status)), new HtmlParserService(),
            sp.GetRequiredService<AppDbContext>(), NullLogger<CrawlerService>.Instance, config, TestVpnGate.Unused()));
        _provider = services.BuildServiceProvider();
        _retry = _provider.GetRequiredService<CrawlRetryService>();
    }

    public void Dispose() => _provider.Dispose();

    private sealed class StatusHandler(Func<HttpStatusCode> status) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(new HttpResponseMessage(status())
            {
                Content = new StringContent("<html><body><h2>Testturnier</h2></body></html>"),
                RequestMessage = request,
            });
    }

    private static DateTime AfterDelay(int index) => DateTime.UtcNow + CrawlRetryService.Delays[index] + TimeSpan.FromSeconds(5);

    private async Task<int> AddJobAsync(CrawlJobStatus status = CrawlJobStatus.Queued,
        CrawlJobType type = CrawlJobType.PlayersOnly, DateTime? completedAt = null)
    {
        using var scope = _provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var job = new CrawlJob { ChessResultsId = Id, JobType = type, Status = status, CompletedAt = completedAt };
        db.CrawlJobs.Add(job);
        await db.SaveChangesAsync();
        return job.Id;
    }

    private async Task<List<CrawlJob>> JobsAsync()
    {
        using var scope = _provider.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<AppDbContext>().CrawlJobs.OrderBy(j => j.Id).ToListAsync();
    }

    private async Task RunAsync(Func<IServiceProvider, CancellationToken, Task> item)
    {
        using var scope = _provider.CreateScope();
        await item(scope.ServiceProvider, CancellationToken.None);
    }

    private async Task RunQueuedAsync() => await RunAsync(await _queue.DequeueAsync(CancellationToken.None));

    [Fact]
    public async Task WorkItem_ServiceUnavailable_RetriedOnlyAfterDelay_ThenSucceeds()
    {
        await RunAsync(CrawlRetryService.WorkItem(await AddJobAsync()));

        Assert.Equal(CrawlJobStatus.Failed, Assert.Single(await JobsAsync()).Status);
        Assert.Equal(0, await _retry.RunDueAsync(DateTime.UtcNow.AddMinutes(4)));

        _status = HttpStatusCode.OK;
        Assert.Equal(1, await _retry.RunDueAsync(AfterDelay(0)));
        await RunQueuedAsync();

        var jobs = await JobsAsync();
        Assert.Equal([CrawlJobStatus.Failed, CrawlJobStatus.Completed], jobs.Select(j => j.Status));
        Assert.Equal(CrawlJobType.PlayersOnly, jobs[1].JobType);
        Assert.Equal(0, await _retry.RunDueAsync(DateTime.UtcNow.AddDays(1)));
    }

    [Fact]
    public async Task WorkItem_PersistentServerError_GivesUpAfterThreeRuns()
    {
        await RunAsync(CrawlRetryService.WorkItem(await AddJobAsync()));
        Assert.Equal(1, await _retry.RunDueAsync(AfterDelay(0)));
        await RunQueuedAsync();
        Assert.Equal(0, await _retry.RunDueAsync(AfterDelay(0)));   // der dritte Anlauf wartet laenger
        Assert.Equal(1, await _retry.RunDueAsync(AfterDelay(1)));
        await RunQueuedAsync();

        Assert.Equal(0, await _retry.RunDueAsync(DateTime.UtcNow.AddDays(1)));
        Assert.Equal(3, (await JobsAsync()).Count(j => j.Status == CrawlJobStatus.Failed));
    }

    [Fact]
    public async Task WorkItem_NotFound_IsNotRetried()
    {
        _status = HttpStatusCode.NotFound;
        await RunAsync(CrawlRetryService.WorkItem(await AddJobAsync()));

        Assert.Equal(CrawlJobStatus.Failed, Assert.Single(await JobsAsync()).Status);
        Assert.Equal(0, await _retry.RunDueAsync(DateTime.UtcNow.AddDays(1)));
    }

    [Theory]
    [InlineData(CrawlJobStatus.Queued, CrawlJobType.PairingsOnly, 0)]   // schon wieder eingereiht
    [InlineData(CrawlJobStatus.Completed, CrawlJobType.Full, 0)]        // inzwischen gelungen
    [InlineData(CrawlJobStatus.Completed, CrawlJobType.PairingsOnly, 1)] // Teil-Abruf ersetzt den Spieler-Abruf nicht
    public async Task RunDue_OtherJobInBetween_StartsOnlyWhenStillNeeded(CrawlJobStatus status, CrawlJobType type, int expected)
    {
        await RunAsync(CrawlRetryService.WorkItem(await AddJobAsync()));
        await AddJobAsync(status, type, status == CrawlJobStatus.Completed ? DateTime.UtcNow.AddMinutes(1) : null);

        Assert.Equal(expected, await _retry.RunDueAsync(AfterDelay(0)));
    }

    [Fact]
    public async Task RunDue_QueueFull_LeavesNoActiveJobBehind()
    {
        await RunAsync(CrawlRetryService.WorkItem(await AddJobAsync()));
        Assert.True(_queue.TryEnqueue((_, _) => Task.CompletedTask));

        Assert.Equal(0, await _retry.RunDueAsync(AfterDelay(0)));

        // Ein liegengebliebenes „Queued" sperrte das Turnier bis zum Neustart (409).
        Assert.All(await JobsAsync(), j => Assert.Equal(CrawlJobStatus.Failed, j.Status));
    }
}
