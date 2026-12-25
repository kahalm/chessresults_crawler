using ChessResultsCrawler.Models;
using Microsoft.EntityFrameworkCore;

namespace ChessResultsCrawler.Data;

public class AppDbContext : DbContext
{
    public AppDbContext(DbContextOptions<AppDbContext> options) : base(options) { }

    public DbSet<Tournament> Tournaments => Set<Tournament>();
    public DbSet<Team> Teams => Set<Team>();
    public DbSet<Player> Players => Set<Player>();
    public DbSet<Round> Rounds => Set<Round>();
    public DbSet<TeamPairing> TeamPairings => Set<TeamPairing>();
    public DbSet<Pairing> Pairings => Set<Pairing>();
    public DbSet<PlayerResult> PlayerResults => Set<PlayerResult>();
    public DbSet<CrawlJob> CrawlJobs => Set<CrawlJob>();
    public DbSet<PlayerClub> PlayerClubs => Set<PlayerClub>();
    public DbSet<SchachbundRegionState> SchachbundRegionStates => Set<SchachbundRegionState>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Tournament>(e =>
        {
            e.HasIndex(t => t.ChessResultsId).IsUnique();
            e.Property(t => t.ChessResultsId).HasMaxLength(20);
            e.Property(t => t.Name).HasMaxLength(500);
            e.Property(t => t.BaseUrl).HasMaxLength(500);
            e.Property(t => t.SNode).HasMaxLength(10);
            e.Property(t => t.Location).HasMaxLength(500);
            e.Property(t => t.DateText).HasMaxLength(100);
        });

        modelBuilder.Entity<Team>(e =>
        {
            e.HasIndex(t => new { t.TournamentId, t.Snr }).IsUnique();
            e.Property(t => t.Name).HasMaxLength(500);
            e.HasOne(t => t.Tournament)
                .WithMany(t => t.Teams)
                .HasForeignKey(t => t.TournamentId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<PlayerClub>(e =>
        {
            e.HasIndex(c => c.FideId).IsUnique();
            e.Property(c => c.FideId).HasMaxLength(20);
            e.Property(c => c.Club).HasMaxLength(300);
            e.Property(c => c.SourceTournamentId).HasMaxLength(20);
            e.Property(c => c.SourceTournamentName).HasMaxLength(500);
            e.Property(c => c.SourceEndDate).HasMaxLength(20);
        });

        modelBuilder.Entity<SchachbundRegionState>(e =>
        {
            e.HasKey(s => s.Region);
            e.Property(s => s.Region).HasMaxLength(100);
        });

        modelBuilder.Entity<Player>(e =>
        {
            e.HasIndex(p => new { p.TournamentId, p.Snr }).IsUnique();
            // Vereinsabgleich über Turniere hinweg (ClubService): derselbe Spieler anderswo mit Verein.
            e.HasIndex(p => p.FideId);
            e.Property(p => p.Name).HasMaxLength(500);
            e.Property(p => p.Title).HasMaxLength(10);
            e.Property(p => p.FideId).HasMaxLength(20);
            e.Property(p => p.Country).HasMaxLength(10);
            e.HasOne(p => p.Tournament)
                .WithMany(t => t.Players)
                .HasForeignKey(p => p.TournamentId)
                .OnDelete(DeleteBehavior.Cascade);
            e.HasOne(p => p.Team)
                .WithMany(t => t.Players)
                .HasForeignKey(p => p.TeamId)
                .OnDelete(DeleteBehavior.SetNull);
        });

        modelBuilder.Entity<Round>(e =>
        {
            e.HasIndex(r => new { r.TournamentId, r.RoundNumber }).IsUnique();
            e.HasOne(r => r.Tournament)
                .WithMany(t => t.Rounds)
                .HasForeignKey(r => r.TournamentId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<TeamPairing>(e =>
        {
            e.HasIndex(tp => new { tp.RoundId, tp.MatchNumber }).IsUnique();
            e.Property(tp => tp.HomeScore).HasColumnType("decimal(4,1)");
            e.Property(tp => tp.AwayScore).HasColumnType("decimal(4,1)");
            e.HasOne(tp => tp.Round)
                .WithMany(r => r.TeamPairings)
                .HasForeignKey(tp => tp.RoundId)
                .OnDelete(DeleteBehavior.Cascade);
            e.HasOne(tp => tp.HomeTeam)
                .WithMany(t => t.HomePairings)
                .HasForeignKey(tp => tp.HomeTeamId)
                .OnDelete(DeleteBehavior.Restrict);
            e.HasOne(tp => tp.AwayTeam)
                .WithMany(t => t.AwayPairings)
                .HasForeignKey(tp => tp.AwayTeamId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<Pairing>(e =>
        {
            e.HasIndex(p => new { p.RoundId, p.BoardNumber }).IsUnique();
            e.Property(p => p.Result).HasMaxLength(10);
            e.HasOne(p => p.Round)
                .WithMany(r => r.Pairings)
                .HasForeignKey(p => p.RoundId)
                .OnDelete(DeleteBehavior.Cascade);
            e.HasOne(p => p.WhitePlayer)
                .WithMany()
                .HasForeignKey(p => p.WhitePlayerId)
                .OnDelete(DeleteBehavior.SetNull);
            e.HasOne(p => p.BlackPlayer)
                .WithMany()
                .HasForeignKey(p => p.BlackPlayerId)
                .OnDelete(DeleteBehavior.SetNull);
        });

        modelBuilder.Entity<PlayerResult>(e =>
        {
            e.HasIndex(pr => new { pr.RoundId, pr.PlayerId }).IsUnique();
            e.Property(pr => pr.Result).HasMaxLength(10);
            e.Property(pr => pr.OpponentName).HasMaxLength(500);
            e.Property(pr => pr.Points).HasMaxLength(10);
            e.HasOne(pr => pr.Round)
                .WithMany(r => r.PlayerResults)
                .HasForeignKey(pr => pr.RoundId)
                .OnDelete(DeleteBehavior.Cascade);
            e.HasOne(pr => pr.Player)
                .WithMany(p => p.Results)
                .HasForeignKey(pr => pr.PlayerId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<CrawlJob>(e =>
        {
            e.Property(cj => cj.ChessResultsId).HasMaxLength(20);
            e.Property(cj => cj.ErrorMessage).HasMaxLength(2000);
            e.HasOne(cj => cj.Tournament)
                .WithMany(t => t.CrawlJobs)
                .HasForeignKey(cj => cj.TournamentId)
                .OnDelete(DeleteBehavior.SetNull);

            // M-13: hoechstens EIN aktiver (Queued/Running) Crawl-Job pro Tournament.
            // MariaDB kennt keine gefilterten Indizes -> STORED computed column, die nur
            // fuer aktive Jobs die ChessResultsId enthaelt (sonst NULL), mit Unique-Index
            // (mehrere NULLs sind erlaubt, abgeschlossene Jobs kollidieren also nicht).
            e.Property<string?>("ActiveKey")
                .HasMaxLength(20)
                .HasComputedColumnSql("CASE WHEN `Status` IN (0,1) THEN `ChessResultsId` ELSE NULL END", stored: true);
            e.HasIndex("ActiveKey").IsUnique();
        });
    }
}
