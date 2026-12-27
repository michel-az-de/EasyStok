using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace EasyStock.Infra.Postgre.Migrations
{
    /// <summary>
    /// #4096: as notas sem cliente das outras conversas do mesmo contato (canal e id externo) acompanham o vínculo,
    /// também quando a conversa já nasce com cadastro. Não entram na ficha se o contato tem outro cadastro, ou se o
    /// vínculo é automático e a equipe já tirou este cadastro dali. No desvínculo, o que veio delas volta.
    /// </summary>
    public partial class NotaDaConversaAnterior4096 : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder) =>
            migrationBuilder.Sql("""
                SET LOCAL lock_timeout = '5s';

                CREATE OR REPLACE FUNCTION fn_cliente_notas_seguem_conversa() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                    UPDATE cliente_notas SET "ClienteId" = NEW."ClienteId"
                    WHERE "EmpresaId" = NEW."EmpresaId" AND "ConversaId" = NEW."Id";

                    -- OLD só existe no UPDATE: os dois IF não podem virar um.
                    IF TG_OP = 'UPDATE' THEN
                        IF OLD."ClienteId" IS NOT NULL THEN
                            UPDATE cliente_notas n SET "ClienteId" = NULL
                            FROM atendimento_conversas c
                            WHERE n."EmpresaId" = NEW."EmpresaId" AND n."ClienteId" = OLD."ClienteId" AND c."Id" = n."ConversaId"
                              AND c."Canal" = NEW."Canal" AND c."ContatoIdExterno" = NEW."ContatoIdExterno"
                              AND c."ClienteId" IS NULL AND c."Id" <> NEW."Id";
                        END IF;
                    END IF;

                    IF NEW."ClienteId" IS NOT NULL THEN
                        UPDATE cliente_notas n SET "ClienteId" = NEW."ClienteId"
                        FROM atendimento_conversas c
                        WHERE n."EmpresaId" = NEW."EmpresaId" AND n."ClienteId" IS NULL AND c."Id" = n."ConversaId"
                          AND c."Canal" = NEW."Canal" AND c."ContatoIdExterno" = NEW."ContatoIdExterno"
                          AND c."ClienteAnteriorId" IS DISTINCT FROM NEW."ClienteId"
                          AND NOT EXISTS (
                              SELECT 1 FROM atendimento_conversas o
                              WHERE o."EmpresaId" = NEW."EmpresaId" AND o."Canal" = NEW."Canal"
                                AND o."ContatoIdExterno" = NEW."ContatoIdExterno"
                                AND (o."ClienteId" <> NEW."ClienteId"
                                     OR (TG_OP = 'INSERT' AND o."ClienteAnteriorId" = NEW."ClienteId")));
                    END IF;
                    RETURN NULL;
                END
                $$;

                CREATE TRIGGER tg_cliente_notas_seguem_conversa_nova
                AFTER INSERT ON atendimento_conversas
                FOR EACH ROW WHEN (NEW."ClienteId" IS NOT NULL)
                EXECUTE FUNCTION fn_cliente_notas_seguem_conversa();
                """);

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder) =>
            migrationBuilder.Sql("""
                DROP TRIGGER IF EXISTS tg_cliente_notas_seguem_conversa_nova ON atendimento_conversas;
                CREATE OR REPLACE FUNCTION fn_cliente_notas_seguem_conversa() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                    UPDATE cliente_notas SET "ClienteId" = NEW."ClienteId"
                    WHERE "EmpresaId" = NEW."EmpresaId" AND "ConversaId" = NEW."Id";
                    RETURN NULL;
                END
                $$;
                """);
    }
}
