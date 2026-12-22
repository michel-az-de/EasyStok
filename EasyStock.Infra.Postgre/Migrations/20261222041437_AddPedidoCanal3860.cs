using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace EasyStock.Infra.Postgre.Migrations
{
    /// <inheritdoc />
    public partial class AddPedidoCanal3860 : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Antes de qualquer DDL: o ALTER em pedido_itens e as FKs não esperam lock de ninguém por mais de 5 s.
            migrationBuilder.Sql("SET LOCAL lock_timeout = '5s';");

            migrationBuilder.AddColumn<bool>(
                name: "EhDeCanal",
                table: "pedido_itens",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateTable(
                name: "pedido_canal",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    empresa_id = table.Column<Guid>(type: "uuid", nullable: false),
                    pedido_id = table.Column<Guid>(type: "uuid", nullable: false),
                    canal = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    id_externo = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    display_id = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    eh_teste = table.Column<bool>(type: "boolean", nullable: false),
                    quem_entrega = table.Column<int>(type: "integer", nullable: true),
                    prazo_aceite_em = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    aceito_em = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    subsidio_canal = table.Column<decimal>(type: "numeric(14,2)", nullable: false),
                    taxas_canal = table.Column<decimal>(type: "numeric(14,2)", nullable: false),
                    troco = table.Column<decimal>(type: "numeric(14,2)", nullable: true),
                    codigo_coleta = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    documento_nota = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: true),
                    json_bruto = table.Column<string>(type: "text", nullable: true),
                    criado_em = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_pedido_canal", x => x.id);
                    table.ForeignKey(
                        name: "FK_pedido_canal_pedidos_pedido_id",
                        column: x => x.pedido_id,
                        principalTable: "pedidos",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "pedido_item_complementos",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    empresa_id = table.Column<Guid>(type: "uuid", nullable: false),
                    pedido_item_id = table.Column<Guid>(type: "uuid", nullable: false),
                    nome = table.Column<string>(type: "character varying(150)", maxLength: 150, nullable: false),
                    grupo = table.Column<string>(type: "character varying(150)", maxLength: 150, nullable: true),
                    quantidade = table.Column<decimal>(type: "numeric(14,3)", nullable: false),
                    preco_unitario = table.Column<decimal>(type: "numeric(14,2)", nullable: false),
                    codigo_externo = table.Column<string>(type: "character varying(150)", maxLength: 150, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_pedido_item_complementos", x => x.id);
                    table.ForeignKey(
                        name: "FK_pedido_item_complementos_pedido_itens_pedido_item_id",
                        column: x => x.pedido_item_id,
                        principalTable: "pedido_itens",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "pedido_canal_acoes",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    empresa_id = table.Column<Guid>(type: "uuid", nullable: false),
                    pedido_canal_id = table.Column<Guid>(type: "uuid", nullable: false),
                    acao = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    resultado = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    criada_em = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_pedido_canal_acoes", x => x.id);
                    table.ForeignKey(
                        name: "FK_pedido_canal_acoes_pedido_canal_pedido_canal_id",
                        column: x => x.pedido_canal_id,
                        principalTable: "pedido_canal",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_pedido_canal_criado_em_com_dado_pessoal",
                table: "pedido_canal",
                column: "criado_em",
                filter: "documento_nota IS NOT NULL OR json_bruto IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_pedido_canal_empresa_canal_id_externo",
                table: "pedido_canal",
                columns: new[] { "empresa_id", "canal", "id_externo" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_pedido_canal_pedido_id",
                table: "pedido_canal",
                column: "pedido_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_pedido_canal_acoes_pedido_canal_id",
                table: "pedido_canal_acoes",
                column: "pedido_canal_id");

            migrationBuilder.CreateIndex(
                name: "ix_pedido_item_complementos_pedido_item_id",
                table: "pedido_item_complementos",
                column: "pedido_item_id");

            // ADR-0010: isolamento por tenant, no formato da AddConexaoIntegracao3857. As tres tabelas tem empresa_id proprio.
            migrationBuilder.Sql("""
ALTER TABLE pedido_canal ENABLE ROW LEVEL SECURITY;
ALTER TABLE pedido_canal FORCE ROW LEVEL SECURITY;
DROP POLICY IF EXISTS tenant_isolation ON pedido_canal;
CREATE POLICY tenant_isolation ON pedido_canal
    USING (
        current_setting('app.bypass_rls', true) = 'true'
        OR empresa_id = NULLIF(current_setting('app.empresa_id', true), '')::uuid
    )
    WITH CHECK (
        current_setting('app.bypass_rls', true) = 'true'
        OR empresa_id = NULLIF(current_setting('app.empresa_id', true), '')::uuid
    );
""");
            migrationBuilder.Sql("""
ALTER TABLE pedido_item_complementos ENABLE ROW LEVEL SECURITY;
ALTER TABLE pedido_item_complementos FORCE ROW LEVEL SECURITY;
DROP POLICY IF EXISTS tenant_isolation ON pedido_item_complementos;
CREATE POLICY tenant_isolation ON pedido_item_complementos
    USING (
        current_setting('app.bypass_rls', true) = 'true'
        OR empresa_id = NULLIF(current_setting('app.empresa_id', true), '')::uuid
    )
    WITH CHECK (
        current_setting('app.bypass_rls', true) = 'true'
        OR empresa_id = NULLIF(current_setting('app.empresa_id', true), '')::uuid
    );
""");
            migrationBuilder.Sql("""
ALTER TABLE pedido_canal_acoes ENABLE ROW LEVEL SECURITY;
ALTER TABLE pedido_canal_acoes FORCE ROW LEVEL SECURITY;
DROP POLICY IF EXISTS tenant_isolation ON pedido_canal_acoes;
CREATE POLICY tenant_isolation ON pedido_canal_acoes
    USING (
        current_setting('app.bypass_rls', true) = 'true'
        OR empresa_id = NULLIF(current_setting('app.empresa_id', true), '')::uuid
    )
    WITH CHECK (
        current_setting('app.bypass_rls', true) = 'true'
        OR empresa_id = NULLIF(current_setting('app.empresa_id', true), '')::uuid
    );
""");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
DROP POLICY IF EXISTS tenant_isolation ON pedido_canal_acoes;
DROP POLICY IF EXISTS tenant_isolation ON pedido_item_complementos;
DROP POLICY IF EXISTS tenant_isolation ON pedido_canal;
""");

            migrationBuilder.DropTable(
                name: "pedido_canal_acoes");

            migrationBuilder.DropTable(
                name: "pedido_item_complementos");

            migrationBuilder.DropTable(
                name: "pedido_canal");

            migrationBuilder.DropColumn(
                name: "EhDeCanal",
                table: "pedido_itens");
        }
    }
}
