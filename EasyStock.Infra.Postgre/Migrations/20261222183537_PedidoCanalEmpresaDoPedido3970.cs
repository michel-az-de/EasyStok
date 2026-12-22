using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace EasyStock.Infra.Postgre.Migrations
{
    /// <inheritdoc />
    public partial class PedidoCanalEmpresaDoPedido3970 : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_pedido_canal_pedidos_pedido_id",
                table: "pedido_canal");

            migrationBuilder.DropForeignKey(
                name: "FK_pedido_canal_acoes_pedido_canal_pedido_canal_id",
                table: "pedido_canal_acoes");

            migrationBuilder.AddUniqueConstraint(
                name: "AK_pedidos_Id_EmpresaId",
                table: "pedidos",
                columns: new[] { "Id", "EmpresaId" });

            migrationBuilder.AddUniqueConstraint(
                name: "AK_pedido_canal_id_empresa_id",
                table: "pedido_canal",
                columns: new[] { "id", "empresa_id" });

            migrationBuilder.CreateIndex(
                name: "IX_pedido_canal_acoes_pedido_canal_id_empresa_id",
                table: "pedido_canal_acoes",
                columns: new[] { "pedido_canal_id", "empresa_id" });

            migrationBuilder.CreateIndex(
                name: "IX_pedido_canal_pedido_id_empresa_id",
                table: "pedido_canal",
                columns: new[] { "pedido_id", "empresa_id" });

            migrationBuilder.AddForeignKey(
                name: "FK_pedido_canal_pedidos_pedido_id_empresa_id",
                table: "pedido_canal",
                columns: new[] { "pedido_id", "empresa_id" },
                principalTable: "pedidos",
                principalColumns: new[] { "Id", "EmpresaId" },
                onDelete: ReferentialAction.Cascade);

            migrationBuilder.AddForeignKey(
                name: "FK_pedido_canal_acoes_pedido_canal_pedido_canal_id_empresa_id",
                table: "pedido_canal_acoes",
                columns: new[] { "pedido_canal_id", "empresa_id" },
                principalTable: "pedido_canal",
                principalColumns: new[] { "id", "empresa_id" },
                onDelete: ReferentialAction.Cascade);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_pedido_canal_pedidos_pedido_id_empresa_id",
                table: "pedido_canal");

            migrationBuilder.DropForeignKey(
                name: "FK_pedido_canal_acoes_pedido_canal_pedido_canal_id_empresa_id",
                table: "pedido_canal_acoes");

            migrationBuilder.DropUniqueConstraint(
                name: "AK_pedidos_Id_EmpresaId",
                table: "pedidos");

            migrationBuilder.DropIndex(
                name: "IX_pedido_canal_acoes_pedido_canal_id_empresa_id",
                table: "pedido_canal_acoes");

            migrationBuilder.DropUniqueConstraint(
                name: "AK_pedido_canal_id_empresa_id",
                table: "pedido_canal");

            migrationBuilder.DropIndex(
                name: "IX_pedido_canal_pedido_id_empresa_id",
                table: "pedido_canal");

            migrationBuilder.AddForeignKey(
                name: "FK_pedido_canal_pedidos_pedido_id",
                table: "pedido_canal",
                column: "pedido_id",
                principalTable: "pedidos",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);

            migrationBuilder.AddForeignKey(
                name: "FK_pedido_canal_acoes_pedido_canal_pedido_canal_id",
                table: "pedido_canal_acoes",
                column: "pedido_canal_id",
                principalTable: "pedido_canal",
                principalColumn: "id",
                onDelete: ReferentialAction.Cascade);
        }
    }
}
