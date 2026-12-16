using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace EasyStock.Infra.Postgre.Migrations
{
    /// <inheritdoc />
    public partial class AddConexaoIntegracao3857 : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "conexao_integracao",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    empresa_id = table.Column<Guid>(type: "uuid", nullable: false),
                    provedor = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    identificador_externo = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    modo = table.Column<int>(type: "integer", nullable: false),
                    saude = table.Column<int>(type: "integer", nullable: false),
                    ultimo_teste_em = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    falhas_seguidas = table.Column<int>(type: "integer", nullable: false),
                    criada_em = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    alterada_em = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_conexao_integracao", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_conexao_integracao_empresa_provedor",
                table: "conexao_integracao",
                columns: new[] { "empresa_id", "provedor" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_conexao_integracao_provedor_identificador_ativa",
                table: "conexao_integracao",
                columns: new[] { "provedor", "identificador_externo" },
                unique: true,
                filter: "modo <> 3");

            // ADR-0010: isolamento por tenant, no formato da AddDeckMensagens. O RLS esconde a linha alheia, entao o
            // merchant que ja e de outra empresa so e detectado pelo indice unico acima (violacao 23505).
            migrationBuilder.Sql("SET LOCAL lock_timeout = '5s';");
            migrationBuilder.Sql("""
ALTER TABLE conexao_integracao ENABLE ROW LEVEL SECURITY;
ALTER TABLE conexao_integracao FORCE ROW LEVEL SECURITY;
DROP POLICY IF EXISTS tenant_isolation ON conexao_integracao;
CREATE POLICY tenant_isolation ON conexao_integracao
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
DROP POLICY IF EXISTS tenant_isolation ON conexao_integracao;
""");

            migrationBuilder.DropTable(
                name: "conexao_integracao");
        }
    }
}
