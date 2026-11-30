using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MediaDock.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddRecoveryQueryOutcomes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "completed_at",
                table: "recovery_novel_queries",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "http_attempts",
                table: "recovery_novel_queries",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "outcome",
                table: "recovery_novel_queries",
                type: "character varying(16)",
                maxLength: 16,
                nullable: false,
                defaultValue: "unknown");

            migrationBuilder.AddColumn<string>(
                name: "result_imdb_id",
                table: "recovery_novel_queries",
                type: "character varying(32)",
                maxLength: 32,
                nullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "ck_recovery_novel_queries_completion",
                table: "recovery_novel_queries",
                sql: "(outcome = 'unknown' AND completed_at IS NULL AND http_attempts IS NULL AND result_imdb_id IS NULL) OR (outcome <> 'unknown' AND completed_at IS NOT NULL AND http_attempts BETWEEN 0 AND 6 AND ((outcome = 'found' AND result_imdb_id IS NOT NULL) OR (outcome <> 'found' AND result_imdb_id IS NULL)))");

            migrationBuilder.AddCheckConstraint(
                name: "ck_recovery_novel_queries_outcome",
                table: "recovery_novel_queries",
                sql: "outcome IN ('unknown', 'found', 'not_found', 'failed')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_recovery_novel_queries_completion",
                table: "recovery_novel_queries");

            migrationBuilder.DropCheckConstraint(
                name: "ck_recovery_novel_queries_outcome",
                table: "recovery_novel_queries");

            migrationBuilder.DropColumn(
                name: "completed_at",
                table: "recovery_novel_queries");

            migrationBuilder.DropColumn(
                name: "http_attempts",
                table: "recovery_novel_queries");

            migrationBuilder.DropColumn(
                name: "outcome",
                table: "recovery_novel_queries");

            migrationBuilder.DropColumn(
                name: "result_imdb_id",
                table: "recovery_novel_queries");
        }
    }
}
