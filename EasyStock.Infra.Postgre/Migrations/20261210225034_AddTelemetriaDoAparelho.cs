using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace EasyStock.Infra.Postgre.Migrations
{
    /// <inheritdoc />
    public partial class AddTelemetriaDoAparelho : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "app_version",
                table: "mobile_devices",
                type: "character varying(32)",
                maxLength: 32,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "bundle_version",
                table: "mobile_devices",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "cache_version",
                table: "mobile_devices",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "conferencia",
                table: "mobile_devices",
                type: "jsonb",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "conferencia_em",
                table: "mobile_devices",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "last_pull_at",
                table: "mobile_devices",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "last_push_at",
                table: "mobile_devices",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "last_push_atraso_ms",
                table: "mobile_devices",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "last_push_reenviadas",
                table: "mobile_devices",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "last_push_tamanho",
                table: "mobile_devices",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "pull_cursor",
                table: "mobile_devices",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "queue_size",
                table: "mobile_devices",
                type: "integer",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "app_version",
                table: "mobile_devices");

            migrationBuilder.DropColumn(
                name: "bundle_version",
                table: "mobile_devices");

            migrationBuilder.DropColumn(
                name: "cache_version",
                table: "mobile_devices");

            migrationBuilder.DropColumn(
                name: "conferencia",
                table: "mobile_devices");

            migrationBuilder.DropColumn(
                name: "conferencia_em",
                table: "mobile_devices");

            migrationBuilder.DropColumn(
                name: "last_pull_at",
                table: "mobile_devices");

            migrationBuilder.DropColumn(
                name: "last_push_at",
                table: "mobile_devices");

            migrationBuilder.DropColumn(
                name: "last_push_atraso_ms",
                table: "mobile_devices");

            migrationBuilder.DropColumn(
                name: "last_push_reenviadas",
                table: "mobile_devices");

            migrationBuilder.DropColumn(
                name: "last_push_tamanho",
                table: "mobile_devices");

            migrationBuilder.DropColumn(
                name: "pull_cursor",
                table: "mobile_devices");

            migrationBuilder.DropColumn(
                name: "queue_size",
                table: "mobile_devices");
        }
    }
}
