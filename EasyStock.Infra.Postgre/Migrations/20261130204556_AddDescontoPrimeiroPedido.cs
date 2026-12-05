using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace EasyStock.Infra.Postgre.Migrations
{
    /// <inheritdoc />
    public partial class AddDescontoPrimeiroPedido : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateOnly>(
                name: "DescontoPrimeiroPedidoAte",
                table: "storefront",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "DescontoPrimeiroPedidoPercentual",
                table: "storefront",
                type: "numeric(5,2)",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "Desconto",
                table: "pedidos",
                type: "numeric(14,2)",
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<string>(
                name: "DescontoPrimeiroPedidoChave",
                table: "pedidos",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ux_pedidos_empresa_desconto_primeiro_pedido",
                table: "pedidos",
                columns: new[] { "EmpresaId", "DescontoPrimeiroPedidoChave" },
                unique: true,
                filter: "\"DescontoPrimeiroPedidoChave\" IS NOT NULL AND \"Status\" <> 'cancelado'");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ux_pedidos_empresa_desconto_primeiro_pedido",
                table: "pedidos");

            migrationBuilder.DropColumn(
                name: "DescontoPrimeiroPedidoAte",
                table: "storefront");

            migrationBuilder.DropColumn(
                name: "DescontoPrimeiroPedidoPercentual",
                table: "storefront");

            migrationBuilder.DropColumn(
                name: "Desconto",
                table: "pedidos");

            migrationBuilder.DropColumn(
                name: "DescontoPrimeiroPedidoChave",
                table: "pedidos");
        }
    }
}
