using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ChessResultsCrawler.Migrations
{
    /// <summary>
    /// Legt die Tabelle fuer den letzten Stand je Schachbund-Region an. Idempotent, weil MariaDB DDL sofort festschreibt:
    /// bricht der Start zwischen Anlegen und Vermerk ab, laeuft die Migration noch einmal.
    /// </summary>
    public partial class SchachbundRegionStates : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                CREATE TABLE IF NOT EXISTS `SchachbundRegionStates` (
                    `Region` varchar(100) CHARACTER SET utf8mb4 NOT NULL,
                    `EventsJson` longtext CHARACTER SET utf8mb4 NULL,
                    `UnreadableSince` datetime(6) NULL,
                    CONSTRAINT `PK_SchachbundRegionStates` PRIMARY KEY (`Region`)
                ) CHARACTER SET=utf8mb4;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DROP TABLE IF EXISTS `SchachbundRegionStates`;");
        }
    }
}
