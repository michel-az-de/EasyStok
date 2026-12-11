using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace EasyStock.Infra.Postgre.Migrations
{
    /// <summary>
    /// #3727: o papel de leitura do MCP <c>baba_ro</c> passa a ver o espelho do aparelho (sem as colunas de segredo) e as vagas.
    /// GRANT por coluna, nunca por tabela. Sem mudança de modelo; só concede se o papel existir, e sem privilégio de dono
    /// só emite WARNING. O mesmo bloco vive em <c>scripts/mcp/baba_ro.sql</c> (o REVOKE ALL dele apagaria o grant).
    /// </summary>
    public partial class ConcederLeituraBabaRoMedicao : Migration
    {
        public static readonly IReadOnlyDictionary<string, string[]> Colunas = new Dictionary<string, string[]>
        {
            ["mobile_devices"] =
            [
                "Id", "empresa_id", "loja_id", "label", "is_canary", "paired_at", "last_seen_at", "revoked", "revoked_at",
                "created_at", "updated_at", "app_version", "bundle_version", "cache_version", "queue_size", "pull_cursor",
                "last_pull_at", "last_push_at", "last_push_tamanho", "last_push_atraso_ms", "last_push_reenviadas",
                "conferencia", "conferencia_em",
            ],
            ["vaga_ocupada"] = ["Id", "JanelaEntregaId", "DataEntrega", "PedidoId", "OcupadoEm", "LiberadoEm", "MotivoLiberacao"],
            ["__EFMigrationsHistory"] = ["MigrationId", "ProductVersion"],
        };

        public static readonly string UpSql = Bloco(
            "GRANT", "TO", "conceder a leitura por coluna");

        public static readonly string DownSql = Bloco(
            "REVOKE", "FROM", "revogar a leitura por coluna");

        private static string Bloco(string verbo, string preposicao, string acao)
        {
            var comandos = string.Join("\n    ", Colunas.Select(t =>
                $"{verbo} SELECT ({string.Join(", ", t.Value.Select(c => $"\"{c}\""))}) ON public.\"{t.Key}\" {preposicao} baba_ro;"));
            return $"""
                DO $baba$
                BEGIN
                  IF NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'baba_ro') THEN RETURN; END IF;
                  BEGIN
                    {comandos}
                  EXCEPTION WHEN insufficient_privilege THEN
                    RAISE WARNING 'baba_ro: sem privilegio para {acao} (#3727): %', SQLERRM;
                  END;
                END $baba$;
                """;
        }

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql(UpSql);

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql(DownSql);
    }
}
