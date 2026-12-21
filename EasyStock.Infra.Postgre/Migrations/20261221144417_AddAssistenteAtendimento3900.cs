using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace EasyStock.Infra.Postgre.Migrations
{
    /// <inheritdoc />
    public partial class AddAssistenteAtendimento3900 : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<TimeOnly>(
                name: "HumanoAte",
                table: "configuracoes_atendimento",
                type: "time without time zone",
                nullable: false,
                defaultValue: new TimeOnly(19, 0, 0));

            migrationBuilder.AddColumn<TimeOnly>(
                name: "HumanoDas",
                table: "configuracoes_atendimento",
                type: "time without time zone",
                nullable: false,
                defaultValue: new TimeOnly(8, 0, 0));

            migrationBuilder.AddColumn<string>(
                name: "PersonaAssistente",
                table: "configuracoes_atendimento",
                type: "character varying(40)",
                maxLength: 40,
                nullable: false,
                defaultValue: "Baba");

            migrationBuilder.CreateTable(
                name: "atendimento_assistente_estado",
                columns: table => new
                {
                    conversa_id = table.Column<Guid>(type: "uuid", nullable: false),
                    empresa_id = table.Column<Guid>(type: "uuid", nullable: false),
                    desligada = table.Column<bool>(type: "boolean", nullable: false),
                    turno_devido_em = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    respostas_seguidas = table.Column<int>(type: "integer", nullable: false),
                    humano_chamado_em = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    rascunho_texto = table.Column<string>(type: "text", nullable: true),
                    rascunho_em = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    propostas_json = table.Column<string>(type: "jsonb", nullable: false),
                    criado_em = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    alterado_em = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_atendimento_assistente_estado", x => x.conversa_id);
                    table.ForeignKey(
                        name: "FK_atendimento_assistente_estado_atendimento_conversas_convers~",
                        column: x => x.conversa_id,
                        principalTable: "atendimento_conversas",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_atendimento_assistente_estado_turno_devido",
                table: "atendimento_assistente_estado",
                column: "turno_devido_em",
                filter: "turno_devido_em IS NOT NULL");

            // ADR-0010: isolamento por tenant, no formato da AddConexaoIntegracao3857.
            migrationBuilder.Sql("SET LOCAL lock_timeout = '5s';");
            migrationBuilder.Sql("""
ALTER TABLE atendimento_assistente_estado ENABLE ROW LEVEL SECURITY;
ALTER TABLE atendimento_assistente_estado FORCE ROW LEVEL SECURITY;
DROP POLICY IF EXISTS tenant_isolation ON atendimento_assistente_estado;
CREATE POLICY tenant_isolation ON atendimento_assistente_estado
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
DROP POLICY IF EXISTS tenant_isolation ON atendimento_assistente_estado;
""");

            migrationBuilder.DropTable(
                name: "atendimento_assistente_estado");

            migrationBuilder.DropColumn(
                name: "HumanoAte",
                table: "configuracoes_atendimento");

            migrationBuilder.DropColumn(
                name: "HumanoDas",
                table: "configuracoes_atendimento");

            migrationBuilder.DropColumn(
                name: "PersonaAssistente",
                table: "configuracoes_atendimento");
        }
    }
}
