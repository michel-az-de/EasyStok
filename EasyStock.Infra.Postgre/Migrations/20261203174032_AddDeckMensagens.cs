using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace EasyStock.Infra.Postgre.Migrations
{
    /// <inheritdoc />
    public partial class AddDeckMensagens : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "deck_mensagens",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    EmpresaId = table.Column<Guid>(type: "uuid", nullable: false),
                    Origem = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                    Titulo = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    Texto = table.Column<string>(type: "character varying(280)", maxLength: 280, nullable: false),
                    Nivel = table.Column<int>(type: "integer", nullable: false),
                    Opcoes = table.Column<string[]>(type: "text[]", nullable: false),
                    ChaveIdempotencia = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    Estado = table.Column<int>(type: "integer", nullable: false),
                    CriadaEm = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    ExpiraEm = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    EntregueEm = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    RespondidaEm = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    OpcaoEscolhida = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_deck_mensagens", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_deck_mensagens_empresa_chave",
                table: "deck_mensagens",
                columns: new[] { "EmpresaId", "ChaveIdempotencia" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_deck_mensagens_empresa_estado_criada",
                table: "deck_mensagens",
                columns: new[] { "EmpresaId", "Estado", "CriadaEm" });

            // ADR-0010: isolamento por tenant, no mesmo formato de AddRlsTabelasRestantes.
            migrationBuilder.Sql("SET LOCAL lock_timeout = '5s';");
            migrationBuilder.Sql("""
ALTER TABLE deck_mensagens ENABLE ROW LEVEL SECURITY;
ALTER TABLE deck_mensagens FORCE ROW LEVEL SECURITY;
DROP POLICY IF EXISTS tenant_isolation ON deck_mensagens;
CREATE POLICY tenant_isolation ON deck_mensagens
    USING (
        current_setting('app.bypass_rls', true) = 'true'
        OR "EmpresaId" = NULLIF(current_setting('app.empresa_id', true), '')::uuid
    )
    WITH CHECK (
        current_setting('app.bypass_rls', true) = 'true'
        OR "EmpresaId" = NULLIF(current_setting('app.empresa_id', true), '')::uuid
    );
""");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("SET LOCAL lock_timeout = '5s';");
            migrationBuilder.Sql("""
DROP POLICY IF EXISTS tenant_isolation ON deck_mensagens;
ALTER TABLE deck_mensagens NO FORCE ROW LEVEL SECURITY;
ALTER TABLE deck_mensagens DISABLE ROW LEVEL SECURITY;
""");

            migrationBuilder.DropTable(
                name: "deck_mensagens");
        }
    }
}
