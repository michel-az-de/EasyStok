using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace EasyStock.Infra.Postgre.Migrations
{
    /// <summary>
    /// Tira o atendimento automatico do modelo sem apagar nada do banco: tabelas, colunas, FKs,
    /// indices, policies e dados ficam. Colunas NOT NULL que o modelo nao grava mais viram nullable
    /// para o INSERT novo nao falhar. Conversas no estado Automatica (1) passam para Assumida (2).
    /// </summary>
    public partial class RemoverAtendimentoAutomatico : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("UPDATE atendimento_conversas SET \"Situacao\" = 2 WHERE \"Situacao\" = 1;");

            foreach (var coluna in new[]
            {
                "Ativo", "FraseEspera", "MensagemEncaminhamento", "MensagemEscalada",
                "NivelSugestao", "SaudacaoPrimeiroContato", "SaudacaoRetorno", "Tom",
            })
            {
                migrationBuilder.Sql($"ALTER TABLE configuracoes_atendimento ALTER COLUMN \"{coluna}\" DROP NOT NULL;");
            }
        }

        // Sem reverter: o UPDATE nao e reversivel e SET NOT NULL falharia com os nulos gravados depois.
        protected override void Down(MigrationBuilder migrationBuilder)
        {
        }
    }
}
