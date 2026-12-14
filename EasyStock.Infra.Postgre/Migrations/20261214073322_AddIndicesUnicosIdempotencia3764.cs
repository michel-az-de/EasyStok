using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace EasyStock.Infra.Postgre.Migrations
{
    /// <inheritdoc />
    public partial class AddIndicesUnicosIdempotencia3764 : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateIndex(
                name: "ix_pedido_pagamentos_pedido_referencia_unica",
                table: "pedido_pagamentos",
                columns: new[] { "PedidoId", "Referencia" },
                unique: true,
                filter: "\"Referencia\" IS NOT NULL AND \"Referencia\" <> ''");

            migrationBuilder.CreateIndex(
                name: "ix_pedido_estornos_online_pendente_unico",
                table: "pedido_estornos_online",
                columns: new[] { "EmpresaId", "PagamentoId" },
                unique: true,
                filter: "\"Situacao\" = 'pendente'");

            migrationBuilder.CreateIndex(
                name: "ix_movimentos_caixa_referencia_mobile_unica",
                table: "movimentos_caixa",
                columns: new[] { "EmpresaId", "Referencia" },
                unique: true,
                filter: "\"Referencia\" LIKE 'mobile:%' AND \"EstornadoEm\" IS NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_pedido_pagamentos_pedido_referencia_unica",
                table: "pedido_pagamentos");

            migrationBuilder.DropIndex(
                name: "ix_pedido_estornos_online_pendente_unico",
                table: "pedido_estornos_online");

            migrationBuilder.DropIndex(
                name: "ix_movimentos_caixa_referencia_mobile_unica",
                table: "movimentos_caixa");
        }
    }
}
