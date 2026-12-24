using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace EasyStock.Infra.Postgre.Migrations
{
    /// <inheritdoc />
    public partial class SilenciarAlertasEstoqueCasaDaBaba4046 : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // #4046: o estoque da loja da Casa da Baba nao e operado e os alertas sobre ele sao falsos. Nao ha tela
            // para desligar. Sem linha vale ConfiguracaoLoja.CriarPadrao (tudo ligado), entao a linha e criada com os
            // mesmos valores dele. O bypass e para o RLS de lojas, que a policy de configuracoes_loja consulta.
            migrationBuilder.Sql("""
DO $alertas$
DECLARE
    bypass_anterior text := coalesce(current_setting('app.bypass_rls', true), '');
    loja uuid := '40bdd35b-48ef-4536-acce-ceb38419a37c';
BEGIN
    PERFORM set_config('app.bypass_rls', 'true', true);
    UPDATE configuracoes_loja
    SET "NotificarEstoqueCritico" = false, "NotificarReposicao" = false, "NotificarParado" = false, "AlteradoEm" = now()
    WHERE "LojaId" = loja AND ("NotificarEstoqueCritico" OR "NotificarReposicao" OR "NotificarParado");
    INSERT INTO configuracoes_loja (
        "Id", "LojaId", "DiasAlertaValidade", "DiasAlertaParado", "QuantidadeMinimaPadrao", "QuantidadeCriticaPadrao",
        "DiasCoberturaAlvo", "LeadTimePadraoDias", "NotificarEstoqueCritico", "NotificarValidade", "NotificarParado",
        "NotificarReposicao", "FifoAtivo", "KdsHabilitado", "Moeda", "Timezone", "GerarContaReceberAutomaticaDePedido",
        "GerarContaPagarAutomaticaDePedidoFornecedor", "StatusPedidoQueGeraContaReceber", "ImpressaoVersao",
        "CriadoEm", "AlteradoEm")
    SELECT gen_random_uuid(), l."Id", 15, 30, 5, 2,
        7, 7, false, true, false,
        false, true, false, 'BRL', 'America/Sao_Paulo', false,
        false, 'entregue', 0,
        now(), now()
    FROM lojas l
    WHERE l."Id" = loja AND NOT EXISTS (SELECT 1 FROM configuracoes_loja c WHERE c."LojaId" = l."Id");
    PERFORM set_config('app.bypass_rls', bypass_anterior, true);
END
$alertas$;
""");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
DO $alertas_down$
DECLARE
    bypass_anterior text := coalesce(current_setting('app.bypass_rls', true), '');
BEGIN
    PERFORM set_config('app.bypass_rls', 'true', true);
    UPDATE configuracoes_loja
    SET "NotificarEstoqueCritico" = true, "NotificarReposicao" = true, "NotificarParado" = true, "AlteradoEm" = now()
    WHERE "LojaId" = '40bdd35b-48ef-4536-acce-ceb38419a37c';
    PERFORM set_config('app.bypass_rls', bypass_anterior, true);
END
$alertas_down$;
""");
        }
    }
}
