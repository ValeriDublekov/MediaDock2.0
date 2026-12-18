using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MediaDock.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AllowUnknownAwardCeremonyYear : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_award_editions_years",
                table: "award_editions");

            migrationBuilder.AlterColumn<int>(
                name: "ceremony_year",
                table: "award_editions",
                type: "integer",
                nullable: true,
                oldClrType: typeof(int),
                oldType: "integer");

            migrationBuilder.AddCheckConstraint(
                name: "ck_award_editions_years",
                table: "award_editions",
                sql: "(ceremony_year IS NULL OR ceremony_year > 0) AND (ceremony_number IS NULL OR ceremony_number > 0) AND (film_year IS NULL OR film_year > 0)");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DO $$ BEGIN
                    IF EXISTS (SELECT 1 FROM award_editions WHERE ceremony_year IS NULL) THEN
                        RAISE EXCEPTION 'Cannot require ceremony year while award editions have unknown years.';
                    END IF;
                END $$;
                """);

            migrationBuilder.DropCheckConstraint(
                name: "ck_award_editions_years",
                table: "award_editions");

            migrationBuilder.AlterColumn<int>(
                name: "ceremony_year",
                table: "award_editions",
                type: "integer",
                nullable: false,
                oldClrType: typeof(int),
                oldType: "integer",
                oldNullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "ck_award_editions_years",
                table: "award_editions",
                sql: "ceremony_year > 0 AND (ceremony_number IS NULL OR ceremony_number > 0) AND (film_year IS NULL OR film_year > 0)");
        }
    }
}
