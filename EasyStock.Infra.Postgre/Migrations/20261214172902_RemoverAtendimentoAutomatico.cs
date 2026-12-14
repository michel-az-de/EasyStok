using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace EasyStock.Infra.Postgre.Migrations
{
    /// <summary>
    /// Tira o atendimento automatico do modelo sem apagar nada do banco: tabelas, colunas, FKs,
    /// indices, policies e dados ficam. Colunas NOT NULL que o modelo nao grava mais ganham um padrao
    /// neutro: o INSERT novo passa e a versao anterior, se voltar ao ar, ainda le a linha.
    /// Conversas no estado Automatica (1) passam para Assumida (2).
    /// </summary>
    public partial class RemoverAtendimentoAutomatico : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("UPDATE atendimento_conversas SET \"Situacao\" = 2 WHERE \"Situacao\" = 1;");

            foreach (var (tabela, coluna, padrao) in new[]
            {
                ("configuracoes_atendimento", "Ativo", "false"),
                ("configuracoes_atendimento", "FraseEspera", "''"),
                ("configuracoes_atendimento", "MensagemEncaminhamento", "''"),
                ("configuracoes_atendimento", "MensagemEscalada", "''"),
                ("configuracoes_atendimento", "NivelSugestao", "0"),
                ("configuracoes_atendimento", "SaudacaoPrimeiroContato", "''"),
                ("configuracoes_atendimento", "SaudacaoRetorno", "''"),
                ("configuracoes_atendimento", "Tom", "''"),
                ("expedientes_loja", "MensagemForaDoHorario", "''"),
            })
            {
                migrationBuilder.Sql($"ALTER TABLE {tabela} ALTER COLUMN \"{coluna}\" SET DEFAULT {padrao};");
            }
        }

        // Sem reverter: o UPDATE nao e reversivel e o padrao das colunas nao atrapalha a versao anterior.
        protected override void Down(MigrationBuilder migrationBuilder)
        {
        }
    }
}
