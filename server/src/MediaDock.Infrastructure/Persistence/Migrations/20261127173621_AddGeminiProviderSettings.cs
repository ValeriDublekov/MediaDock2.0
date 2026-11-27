using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MediaDock.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddGeminiProviderSettings : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "gemini_api_key_protected",
                table: "settings",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "gemini_input_tokens_per_minute",
                table: "settings",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "gemini_requests_per_day",
                table: "settings",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "gemini_requests_per_minute",
                table: "settings",
                type: "integer",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "gemini_api_key_protected",
                table: "settings");

            migrationBuilder.DropColumn(
                name: "gemini_input_tokens_per_minute",
                table: "settings");

            migrationBuilder.DropColumn(
                name: "gemini_requests_per_day",
                table: "settings");

            migrationBuilder.DropColumn(
                name: "gemini_requests_per_minute",
                table: "settings");
        }
    }
}
