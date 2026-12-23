using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace EasyStock.Infra.Postgre.Migrations
{
    /// <inheritdoc />
    public partial class SomaPagamentosAoFechamento21094045 : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // #4045: o fechamento importado de 21/09/2026 saiu zerado, segundos antes dos dois pagamentos do dia (R$ 66 e
            // R$ 38); o FechadoEm vai para depois do segundo, para o dia listar as duas linhas. Dado de um tenant so,
            // guardado pelo Id e pelos totais antigos. fechamentos_caixa tem RLS forcada.
            migrationBuilder.Sql("""
DO $fechamento$
DECLARE
    bypass_anterior text := coalesce(current_setting('app.bypass_rls', true), '');
BEGIN
    PERFORM set_config('app.bypass_rls', 'true', true);
    UPDATE fechamentos_caixa SET "TotalPagamentosPedidos" = 104.00, "SaldoFinal" = 104.00,
        "FechadoEm" = '2026-09-22 00:43:52+00'
     WHERE "Id" = 'cd304ae1-f3c7-597c-9032-d1b82e327bb2' AND "TotalPagamentosPedidos" = 0 AND "SaldoFinal" = 0;
    IF NOT FOUND THEN
        RAISE WARNING 'fechamento de 21/09 (#4045): nenhuma linha com os valores antigos, nada alterado';
    END IF;
    PERFORM set_config('app.bypass_rls', bypass_anterior, true);
END
$fechamento$;
""");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
DO $fechamento$
DECLARE
    bypass_anterior text := coalesce(current_setting('app.bypass_rls', true), '');
BEGIN
    PERFORM set_config('app.bypass_rls', 'true', true);
    UPDATE fechamentos_caixa SET "TotalPagamentosPedidos" = 0, "SaldoFinal" = 0,
        "FechadoEm" = '2026-09-22 00:42:55.641+00'
     WHERE "Id" = 'cd304ae1-f3c7-597c-9032-d1b82e327bb2' AND "TotalPagamentosPedidos" = 104.00 AND "SaldoFinal" = 104.00;
    PERFORM set_config('app.bypass_rls', bypass_anterior, true);
END
$fechamento$;
""");
        }
    }
}
