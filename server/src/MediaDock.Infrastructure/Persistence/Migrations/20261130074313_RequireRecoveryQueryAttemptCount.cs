using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MediaDock.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class RequireRecoveryQueryAttemptCount : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_recovery_novel_queries_completion",
                table: "recovery_novel_queries");

            migrationBuilder.AddCheckConstraint(
                name: "ck_recovery_novel_queries_completion",
                table: "recovery_novel_queries",
                sql: "(outcome = 'unknown' AND completed_at IS NULL AND http_attempts IS NULL AND result_imdb_id IS NULL) OR (outcome <> 'unknown' AND completed_at IS NOT NULL AND http_attempts IS NOT NULL AND http_attempts BETWEEN 0 AND 6 AND ((outcome = 'found' AND result_imdb_id IS NOT NULL) OR (outcome <> 'found' AND result_imdb_id IS NULL)))");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_recovery_novel_queries_completion",
                table: "recovery_novel_queries");

            migrationBuilder.AddCheckConstraint(
                name: "ck_recovery_novel_queries_completion",
                table: "recovery_novel_queries",
                sql: "(outcome = 'unknown' AND completed_at IS NULL AND http_attempts IS NULL AND result_imdb_id IS NULL) OR (outcome <> 'unknown' AND completed_at IS NOT NULL AND http_attempts BETWEEN 0 AND 6 AND ((outcome = 'found' AND result_imdb_id IS NOT NULL) OR (outcome <> 'found' AND result_imdb_id IS NULL)))");
        }
    }
}
