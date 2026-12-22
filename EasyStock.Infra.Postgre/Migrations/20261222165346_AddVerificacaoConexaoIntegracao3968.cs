using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace EasyStock.Infra.Postgre.Migrations
{
    /// <inheritdoc />
    public partial class AddVerificacaoConexaoIntegracao3968 : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_conexao_integracao_provedor_identificador_ativa",
                table: "conexao_integracao");

            migrationBuilder.AddColumn<DateTime>(
                name: "verificada_em",
                table: "conexao_integracao",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_conexao_integracao_provedor_identificador_ativa",
                table: "conexao_integracao",
                columns: new[] { "provedor", "identificador_externo" },
                unique: true,
                filter: "modo <> 3 AND verificada_em IS NOT NULL");

            migrationBuilder.AddCheckConstraint(
                name: "ck_conexao_integracao_modo",
                table: "conexao_integracao",
                sql: "modo IN (1, 2, 3)");

            migrationBuilder.AddCheckConstraint(
                name: "ck_conexao_integracao_saude",
                table: "conexao_integracao",
                sql: "saude IN (0, 1, 2, 3)");

            // Órfãs de empresa já excluída impediriam a FK; o bypass vale só nesta transação (a tabela tem RLS forçado).
            migrationBuilder.Sql(@"
SELECT set_config('app.bypass_rls', 'true', true);
DELETE FROM conexao_integracao WHERE empresa_id NOT IN (SELECT ""Id"" FROM empresas);
SELECT set_config('app.bypass_rls', 'false', true);");

            migrationBuilder.AddForeignKey(
                name: "FK_conexao_integracao_empresas_empresa_id",
                table: "conexao_integracao",
                column: "empresa_id",
                principalTable: "empresas",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_conexao_integracao_empresas_empresa_id",
                table: "conexao_integracao");

            migrationBuilder.DropIndex(
                name: "ix_conexao_integracao_provedor_identificador_ativa",
                table: "conexao_integracao");

            migrationBuilder.DropCheckConstraint(
                name: "ck_conexao_integracao_modo",
                table: "conexao_integracao");

            migrationBuilder.DropCheckConstraint(
                name: "ck_conexao_integracao_saude",
                table: "conexao_integracao");

            migrationBuilder.DropColumn(
                name: "verificada_em",
                table: "conexao_integracao");

            migrationBuilder.CreateIndex(
                name: "ix_conexao_integracao_provedor_identificador_ativa",
                table: "conexao_integracao",
                columns: new[] { "provedor", "identificador_externo" },
                unique: true,
                filter: "modo <> 3");
        }
    }
}
