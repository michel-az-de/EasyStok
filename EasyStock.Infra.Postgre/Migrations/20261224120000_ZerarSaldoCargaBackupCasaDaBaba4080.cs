using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace EasyStock.Infra.Postgre.Migrations
{
    /// <inheritdoc />
    public partial class ZerarSaldoCargaBackupCasaDaBaba4080 : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // #4080: o saldo da carga do backup do app (cadastro antigo) e zerado por uma saida de ajuste por item,
            // e o item fica como ItemEstoque.AplicarAjusteContagem o deixaria ao contar 0. A movimentacao
            // 'migracao:4080' marca o item ja zerado. FOR UPDATE: uma venda em paralelo nao muda o saldo lido.
            migrationBuilder.Sql("""
DO $zerar$
DECLARE
    bypass_anterior text := coalesce(current_setting('app.bypass_rls', true), '');
    hoje date := (now() AT TIME ZONE 'America/Sao_Paulo')::date;
BEGIN
    PERFORM set_config('app.bypass_rls', 'true', true);
    WITH alvo AS (
        SELECT i."Id", i."EmpresaId", i."ProdutoId", i."ProdutoVariacaoId", i."QuantidadeAtual", i."CustoUnitario"
        FROM itens_estoque i
        JOIN lojas l ON l."EmpresaId" = i."EmpresaId" AND l."Id" = '40bdd35b-48ef-4536-acce-ceb38419a37c'
        WHERE i."QuantidadeAtual" > 0
          AND EXISTS (SELECT 1 FROM movimentacoes_estoque c
                      WHERE c."ItemEstoqueId" = i."Id" AND c."EmpresaId" = i."EmpresaId"
                        AND c."DocumentoReferencia" = 'backup-app-20261117' AND c."Tipo" = 'Entrada' AND c."Natureza" = 'Ajuste')
          AND NOT EXISTS (SELECT 1 FROM movimentacoes_estoque z
                          WHERE z."ItemEstoqueId" = i."Id" AND z."DocumentoReferencia" = 'migracao:4080')
        FOR UPDATE OF i
    ), saida AS (
        INSERT INTO movimentacoes_estoque (
            "Id", "EmpresaId", "ItemEstoqueId", "ProdutoId", "ProdutoVariacaoId", "VendaId", "Tipo", "Natureza",
            "Quantidade", "ValorUnitario", "ValorTotal", "DataMovimentacao", "Descricao", "DocumentoReferencia", "CriadoEm")
        SELECT gen_random_uuid(), "EmpresaId", "Id", "ProdutoId", "ProdutoVariacaoId", NULL, 'Saida', 'Ajuste',
            "QuantidadeAtual", "CustoUnitario", round("QuantidadeAtual" * "CustoUnitario", 2), now(),
            'Saldo do cadastro antigo zerado (#4080)', 'migracao:4080', now()
        FROM alvo
        RETURNING "ItemEstoqueId"
    )
    UPDATE itens_estoque i
    SET "QuantidadeAtual" = 0,
        "QuantidadeDescoberta" = 0,
        "UltimaMovimentacaoEm" = now(),
        "AlteradoEm" = now(),
        "DiasSemMovimentacao" = 0,
        "PrevisaoZeramentoDias" = CASE WHEN i."VelocidadeSaidaDiaria" > 0 THEN 0 END,
        "Status" = CASE
            WHEN (i."ValidadeEm" AT TIME ZONE 'UTC')::date < hoje THEN 'Vencido'
            WHEN i."Status" IN ('Bloqueado', 'Descartado') THEN i."Status"
            ELSE 'Esgotado'
        END
    FROM saida
    WHERE i."Id" = saida."ItemEstoqueId";
    PERFORM set_config('app.bypass_rls', bypass_anterior, true);
END
$zerar$;
""");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Devolve so o item que continua zerado e intocado depois do marcador; o resto mantem o marcador.
            // Intocado = sem movimentacao posterior e com a data que o Up gravou: contar 0 num item zerado
            // nao gera movimentacao, so muda UltimaMovimentacaoEm. Nao restaura QuantidadeDescoberta, que o Up zera.
            // Status e dias seguem ItemEstoque.RecalcularIndicadores (30 = OperacionalDefaults.DiasAlertaParado).
            migrationBuilder.Sql("""
DO $zerar_down$
DECLARE
    bypass_anterior text := coalesce(current_setting('app.bypass_rls', true), '');
    hoje date := (now() AT TIME ZONE 'America/Sao_Paulo')::date;
    marcador record;
BEGIN
    PERFORM set_config('app.bypass_rls', 'true', true);
    FOR marcador IN
        SELECT "Id", "ItemEstoqueId", "Quantidade", "DataMovimentacao", "CriadoEm"
        FROM movimentacoes_estoque WHERE "DocumentoReferencia" = 'migracao:4080'
    LOOP
        UPDATE itens_estoque i
        SET "QuantidadeAtual" = marcador."Quantidade",
            "UltimaMovimentacaoEm" = anterior.em,
            "AlteradoEm" = now(),
            "DiasSemMovimentacao" = anterior.dias,
            "PrevisaoZeramentoDias" = CASE WHEN i."VelocidadeSaidaDiaria" > 0
                THEN floor(marcador."Quantidade" / i."VelocidadeSaidaDiaria")::int END,
            "Status" = CASE
                WHEN (i."ValidadeEm" AT TIME ZONE 'UTC')::date < hoje THEN 'Vencido'
                WHEN i."Status" IN ('Bloqueado', 'Descartado') THEN i."Status"
                WHEN marcador."Quantidade" <= i."QuantidadeCritica" THEN 'Critical'
                WHEN marcador."Quantidade" < i."QuantidadeMinima" THEN 'Warn'
                WHEN anterior.dias >= 30 THEN 'Slow'
                ELSE 'Ok'
            END
        FROM (
            SELECT max(m."DataMovimentacao") AS em,
                   greatest(0, hoje - (max(m."DataMovimentacao") AT TIME ZONE 'America/Sao_Paulo')::date) AS dias
            FROM movimentacoes_estoque m
            WHERE m."ItemEstoqueId" = marcador."ItemEstoqueId" AND m."Id" <> marcador."Id"
        ) anterior
        WHERE i."Id" = marcador."ItemEstoqueId" AND i."QuantidadeAtual" = 0
          AND i."UltimaMovimentacaoEm" = marcador."DataMovimentacao"
          AND NOT EXISTS (SELECT 1 FROM movimentacoes_estoque p
                          WHERE p."ItemEstoqueId" = i."Id" AND p."Id" <> marcador."Id"
                            AND (p."CriadoEm" > marcador."CriadoEm" OR p."DataMovimentacao" > marcador."DataMovimentacao"));
        IF FOUND THEN
            DELETE FROM movimentacoes_estoque WHERE "Id" = marcador."Id";
        ELSE
            RAISE NOTICE '#4080: item % mexido depois da migracao, saldo nao devolvido', marcador."ItemEstoqueId";
        END IF;
    END LOOP;
    PERFORM set_config('app.bypass_rls', bypass_anterior, true);
END
$zerar_down$;
""");
        }
    }
}
