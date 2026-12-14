using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace EasyStock.Infra.Postgre.Migrations
{
    /// <inheritdoc />
    public partial class AddUnicidadeVariacaoRestrictPedidoRlsVaga3764 : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_pedido_eventos_pedidos_PedidoId",
                table: "pedido_eventos");

            migrationBuilder.DropForeignKey(
                name: "FK_pedido_pagamentos_pedidos_PedidoId",
                table: "pedido_pagamentos");

            migrationBuilder.DropIndex(
                name: "ux_mov_estoque_referencia",
                table: "movimentacoes_estoque");

            migrationBuilder.CreateIndex(
                name: "ux_mov_estoque_referencia",
                table: "movimentacoes_estoque",
                columns: new[] { "EmpresaId", "ProdutoId", "Natureza", "DocumentoReferencia" },
                unique: true,
                filter: "\"DocumentoReferencia\" IS NOT NULL AND \"Natureza\" = 'Compra' AND \"ProdutoVariacaoId\" IS NULL");

            migrationBuilder.CreateIndex(
                name: "ux_mov_estoque_referencia_variacao",
                table: "movimentacoes_estoque",
                columns: new[] { "EmpresaId", "ProdutoId", "ProdutoVariacaoId", "Natureza", "DocumentoReferencia" },
                unique: true,
                filter: "\"DocumentoReferencia\" IS NOT NULL AND \"Natureza\" = 'Compra' AND \"ProdutoVariacaoId\" IS NOT NULL");

            migrationBuilder.AddForeignKey(
                name: "FK_pedido_eventos_pedidos_PedidoId",
                table: "pedido_eventos",
                column: "PedidoId",
                principalTable: "pedidos",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_pedido_pagamentos_pedidos_PedidoId",
                table: "pedido_pagamentos",
                column: "PedidoId",
                principalTable: "pedidos",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            // #3764 (banco-modelo-7): vaga_ocupada nao tem EmpresaId; a empresa vem do pedido (mae obrigatoria, PedidoId),
            // no molde de RlsTabelasFilhasBabaRo. Sem coluna nova e sem backfill.
            migrationBuilder.Sql("""
                ALTER TABLE vaga_ocupada ENABLE ROW LEVEL SECURITY;
                ALTER TABLE vaga_ocupada FORCE ROW LEVEL SECURITY;
                DROP POLICY IF EXISTS tenant_isolation ON vaga_ocupada;
                CREATE POLICY tenant_isolation ON vaga_ocupada
                  USING (current_setting('app.bypass_rls', true) = 'true'
                    OR EXISTS (SELECT 1 FROM pedidos p WHERE p."Id" = vaga_ocupada."PedidoId"
                      AND p."EmpresaId" = NULLIF(current_setting('app.empresa_id', true), '')::uuid))
                  WITH CHECK (current_setting('app.bypass_rls', true) = 'true'
                    OR EXISTS (SELECT 1 FROM pedidos p WHERE p."Id" = vaga_ocupada."PedidoId"
                      AND p."EmpresaId" = NULLIF(current_setting('app.empresa_id', true), '')::uuid));
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DROP POLICY IF EXISTS tenant_isolation ON vaga_ocupada;
                ALTER TABLE vaga_ocupada NO FORCE ROW LEVEL SECURITY;
                ALTER TABLE vaga_ocupada DISABLE ROW LEVEL SECURITY;
                """);

            migrationBuilder.DropForeignKey(
                name: "FK_pedido_eventos_pedidos_PedidoId",
                table: "pedido_eventos");

            migrationBuilder.DropForeignKey(
                name: "FK_pedido_pagamentos_pedidos_PedidoId",
                table: "pedido_pagamentos");

            migrationBuilder.DropIndex(
                name: "ux_mov_estoque_referencia",
                table: "movimentacoes_estoque");

            migrationBuilder.DropIndex(
                name: "ux_mov_estoque_referencia_variacao",
                table: "movimentacoes_estoque");

            migrationBuilder.CreateIndex(
                name: "ux_mov_estoque_referencia",
                table: "movimentacoes_estoque",
                columns: new[] { "EmpresaId", "ProdutoId", "Natureza", "DocumentoReferencia" },
                unique: true,
                filter: "\"DocumentoReferencia\" IS NOT NULL AND \"Natureza\" = 'Compra'");

            migrationBuilder.AddForeignKey(
                name: "FK_pedido_eventos_pedidos_PedidoId",
                table: "pedido_eventos",
                column: "PedidoId",
                principalTable: "pedidos",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);

            migrationBuilder.AddForeignKey(
                name: "FK_pedido_pagamentos_pedidos_PedidoId",
                table: "pedido_pagamentos",
                column: "PedidoId",
                principalTable: "pedidos",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);
        }
    }
}
