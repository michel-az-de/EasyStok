using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace EasyStock.Infra.Postgre.Migrations
{
    /// <inheritdoc />
    public partial class VendaOrigemReentrega3794 : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "VendaOrigemId",
                table: "vendas",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_vendas_VendaOrigemId",
                table: "vendas",
                column: "VendaOrigemId");

            migrationBuilder.AddForeignKey(
                name: "FK_vendas_vendas_VendaOrigemId",
                table: "vendas",
                column: "VendaOrigemId",
                principalTable: "vendas",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_vendas_vendas_VendaOrigemId",
                table: "vendas");

            migrationBuilder.DropIndex(
                name: "IX_vendas_VendaOrigemId",
                table: "vendas");

            migrationBuilder.DropColumn(
                name: "VendaOrigemId",
                table: "vendas");
        }
    }
}
