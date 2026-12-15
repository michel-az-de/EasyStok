using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace EasyStock.Infra.Postgre.Migrations
{
    /// <inheritdoc />
    public partial class StatusLevadoAoErp3798 : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "status_levado_ao_erp",
                table: "mobile_orders",
                type: "character varying(16)",
                maxLength: 16,
                nullable: true);

            // #3798: o pedido que ja chegou ao ERP comeca com o status atual como "ja levado", para o proximo reenvio
            // igual do aparelho nao repetir status, pagamento, venda e baixa. mobile_orders tem RLS forcada.
            migrationBuilder.Sql("""
DO $status$
DECLARE
    bypass_anterior text := coalesce(current_setting('app.bypass_rls', true), '');
BEGIN
    PERFORM set_config('app.bypass_rls', 'true', true);
    UPDATE mobile_orders SET status_levado_ao_erp = "Status" WHERE erp_pedido_id IS NOT NULL AND status_levado_ao_erp IS NULL;
    PERFORM set_config('app.bypass_rls', bypass_anterior, true);
END
$status$;
""");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "status_levado_ao_erp",
                table: "mobile_orders");
        }
    }
}
