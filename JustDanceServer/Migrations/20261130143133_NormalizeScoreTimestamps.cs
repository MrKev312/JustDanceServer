using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace JustDanceServer.Migrations
{
    /// <inheritdoc />
    public partial class NormalizeScoreTimestamps : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Raw score upserts used to bind ISO 8601 strings ("2026-08-13T13:12:32.2326785Z").
            // Rewrite them to EF Core's SQLite format ("2026-08-13 13:12:32.2326785") so the
            // leaderboard index sorts consistently and EF reads them back as UTC, not local time.
            foreach (string table in new[] { "MapScores", "PlaylistScores" })
            {
                migrationBuilder.Sql($"""
                    UPDATE "{table}"
                    SET "UpdatedAt" = rtrim(rtrim(replace(rtrim("UpdatedAt", 'Z'), 'T', ' '), '0'), '.')
                    WHERE "UpdatedAt" LIKE '____-__-__T%Z';
                    """);
            }
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Both formats are readable; the normalized values are kept.
        }
    }
}
