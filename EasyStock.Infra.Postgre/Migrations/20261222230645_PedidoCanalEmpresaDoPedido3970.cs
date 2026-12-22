using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace EasyStock.Infra.Postgre.Migrations
{
    /// <inheritdoc />
    public partial class PedidoCanalEmpresaDoPedido3970 : Migration
    {
        /// <summary>
        /// C1-4 e D-1: "ifood" passa a ser só da integração. O que já foi lançado à mão com ele (qualquer caixa) vira
        /// "ifood-manual"; pedido que tem pedido_canal é da integração e fica. A F1.5 ainda não grava, então hoje tudo é manual.
        /// </summary>
        public const string SqlBackfillCanalManual = """
            UPDATE pedidos SET "Canal" = 'ifood-manual'
            WHERE lower(trim("Canal")) = 'ifood'
              AND NOT EXISTS (SELECT 1 FROM pedido_canal c WHERE c.pedido_id = pedidos."Id");
            UPDATE mobile_orders SET channel = 'ifood-manual' WHERE lower(trim(channel)) = 'ifood';
            """;

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_pedido_canal_pedidos_pedido_id",
                table: "pedido_canal");

            migrationBuilder.DropForeignKey(
                name: "FK_pedido_canal_acoes_pedido_canal_pedido_canal_id",
                table: "pedido_canal_acoes");

            migrationBuilder.DropIndex(
                name: "ix_pedido_canal_acoes_pedido_canal_id",
                table: "pedido_canal_acoes");

            migrationBuilder.DropIndex(
                name: "ix_pedido_canal_pedido_id",
                table: "pedido_canal");

            migrationBuilder.AddUniqueConstraint(
                name: "ak_pedidos_id_empresa_id",
                table: "pedidos",
                columns: new[] { "Id", "EmpresaId" });

            migrationBuilder.AddUniqueConstraint(
                name: "ak_pedido_canal_id_empresa_id",
                table: "pedido_canal",
                columns: new[] { "id", "empresa_id" });

            migrationBuilder.CreateIndex(
                name: "ix_pedido_canal_acoes_pedido_canal_id_empresa_id",
                table: "pedido_canal_acoes",
                columns: new[] { "pedido_canal_id", "empresa_id" });

            migrationBuilder.CreateIndex(
                name: "ix_pedido_canal_pedido_id",
                table: "pedido_canal",
                columns: new[] { "pedido_id", "empresa_id" },
                unique: true);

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

            migrationBuilder.Sql(SqlBackfillCanalManual);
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
                name: "ak_pedidos_id_empresa_id",
                table: "pedidos");

            migrationBuilder.DropIndex(
                name: "ix_pedido_canal_acoes_pedido_canal_id_empresa_id",
                table: "pedido_canal_acoes");

            migrationBuilder.DropUniqueConstraint(
                name: "ak_pedido_canal_id_empresa_id",
                table: "pedido_canal");

            migrationBuilder.DropIndex(
                name: "ix_pedido_canal_pedido_id",
                table: "pedido_canal");

            migrationBuilder.CreateIndex(
                name: "ix_pedido_canal_acoes_pedido_canal_id",
                table: "pedido_canal_acoes",
                column: "pedido_canal_id");

            migrationBuilder.CreateIndex(
                name: "ix_pedido_canal_pedido_id",
                table: "pedido_canal",
                column: "pedido_id",
                unique: true);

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
