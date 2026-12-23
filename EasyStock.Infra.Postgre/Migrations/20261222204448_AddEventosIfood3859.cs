using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace EasyStock.Infra.Postgre.Migrations
{
    /// <inheritdoc />
    public partial class AddEventosIfood3859 : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ifood_eventos",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    empresa_id = table.Column<Guid>(type: "uuid", nullable: false),
                    evento_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    merchant_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    codigo = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    order_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    criado_no_ifood = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    recebido_em = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    situacao = table.Column<int>(type: "integer", nullable: false),
                    processado_em = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    tentativas = table.Column<int>(type: "integer", nullable: false),
                    ultimo_erro = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ifood_eventos", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "ifood_eventos_sem_vinculo",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    evento_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    merchant_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    codigo = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    order_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    criado_no_ifood = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    recebido_em = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ifood_eventos_sem_vinculo", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_ifood_eventos_empresa_situacao_criado",
                table: "ifood_eventos",
                columns: new[] { "empresa_id", "situacao", "criado_no_ifood" });

            migrationBuilder.CreateIndex(
                name: "ix_ifood_eventos_evento_id",
                table: "ifood_eventos",
                column: "evento_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_ifood_eventos_sem_vinculo_evento_id",
                table: "ifood_eventos_sem_vinculo",
                column: "evento_id",
                unique: true);

            // ADR-0010: isolamento por tenant em ifood_eventos. ifood_eventos_sem_vinculo e de plataforma (sem empresa_id): sem RLS.
            migrationBuilder.Sql("""
ALTER TABLE ifood_eventos ENABLE ROW LEVEL SECURITY;
ALTER TABLE ifood_eventos FORCE ROW LEVEL SECURITY;
DROP POLICY IF EXISTS tenant_isolation ON ifood_eventos;
CREATE POLICY tenant_isolation ON ifood_eventos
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
            migrationBuilder.Sql("DROP POLICY IF EXISTS tenant_isolation ON ifood_eventos;");

            migrationBuilder.DropTable(
                name: "ifood_eventos");

            migrationBuilder.DropTable(
                name: "ifood_eventos_sem_vinculo");
        }
    }
}
