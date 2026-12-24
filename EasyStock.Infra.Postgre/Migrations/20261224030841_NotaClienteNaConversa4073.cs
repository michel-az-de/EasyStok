using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace EasyStock.Infra.Postgre.Migrations
{
    /// <inheritdoc />
    public partial class NotaClienteNaConversa4073 : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Lock exclusivo na tabela: melhor falhar o deploy do que enfileirar o app atrás dele.
            migrationBuilder.Sql("SET LOCAL lock_timeout = '5s';");
            migrationBuilder.AlterColumn<Guid>(
                name: "ClienteId",
                table: "cliente_notas",
                type: "uuid",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uuid");

            migrationBuilder.AddColumn<Guid>(
                name: "ConversaId",
                table: "cliente_notas",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_cliente_notas_ConversaId",
                table: "cliente_notas",
                column: "ConversaId");

            migrationBuilder.CreateIndex(
                name: "IX_cliente_notas_EmpresaId_ConversaId",
                table: "cliente_notas",
                columns: new[] { "EmpresaId", "ConversaId" });

            migrationBuilder.AddCheckConstraint(
                name: "ck_cliente_notas_dono",
                table: "cliente_notas",
                sql: "\"ClienteId\" IS NOT NULL OR \"ConversaId\" IS NOT NULL");

            migrationBuilder.AddForeignKey(
                name: "FK_cliente_notas_atendimento_conversas_ConversaId",
                table: "cliente_notas",
                column: "ConversaId",
                principalTable: "atendimento_conversas",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            // #4073: a nota escrita na conversa segue o vinculo dela. O trigger cobre todo caminho que grava
            // ClienteId (cadastro, vinculo, identificacao automatica); desvincular tira a nota da ficha.
            migrationBuilder.Sql("""
CREATE FUNCTION fn_cliente_notas_seguem_conversa() RETURNS trigger LANGUAGE plpgsql AS $notas$
BEGIN
    UPDATE cliente_notas SET "ClienteId" = NEW."ClienteId"
    WHERE "EmpresaId" = NEW."EmpresaId" AND "ConversaId" = NEW."Id";
    RETURN NULL;
END
$notas$;
CREATE TRIGGER tg_cliente_notas_seguem_conversa AFTER UPDATE OF "ClienteId" ON atendimento_conversas
FOR EACH ROW WHEN (OLD."ClienteId" IS DISTINCT FROM NEW."ClienteId")
EXECUTE FUNCTION fn_cliente_notas_seguem_conversa();
""");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Lock exclusivo na tabela: melhor falhar o deploy do que enfileirar o app atrás dele.
            migrationBuilder.Sql("SET LOCAL lock_timeout = '5s';");
            // #4073: a coluna volta a ser obrigatoria, entao o Down APAGA as notas que ainda nao tem cliente
            // (perda definitiva). As que ja passaram para um cliente ficam na ficha, sem a ligacao com a conversa.
            migrationBuilder.Sql("""
DROP TRIGGER tg_cliente_notas_seguem_conversa ON atendimento_conversas;
DROP FUNCTION fn_cliente_notas_seguem_conversa();
DO $notas_down$
DECLARE
    bypass_anterior text := coalesce(current_setting('app.bypass_rls', true), '');
BEGIN
    PERFORM set_config('app.bypass_rls', 'true', true);
    DELETE FROM cliente_notas WHERE "ClienteId" IS NULL;
    PERFORM set_config('app.bypass_rls', bypass_anterior, true);
END
$notas_down$;
""");

            migrationBuilder.DropForeignKey(
                name: "FK_cliente_notas_atendimento_conversas_ConversaId",
                table: "cliente_notas");

            migrationBuilder.DropIndex(
                name: "IX_cliente_notas_ConversaId",
                table: "cliente_notas");

            migrationBuilder.DropIndex(
                name: "IX_cliente_notas_EmpresaId_ConversaId",
                table: "cliente_notas");

            migrationBuilder.DropCheckConstraint(
                name: "ck_cliente_notas_dono",
                table: "cliente_notas");

            migrationBuilder.DropColumn(
                name: "ConversaId",
                table: "cliente_notas");

            migrationBuilder.AlterColumn<Guid>(
                name: "ClienteId",
                table: "cliente_notas",
                type: "uuid",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"),
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldNullable: true);
        }
    }
}
