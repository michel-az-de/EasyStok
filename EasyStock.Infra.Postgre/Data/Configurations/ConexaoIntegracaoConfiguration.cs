using EasyStock.Domain.Integration;

namespace EasyStock.Infra.Postgre.Data.Configurations;

/// <summary>
/// EF mapping de <c>conexao_integracao</c> (F1.1, #3857). RLS forçado por <c>EmpresaId</c> (ADR-0010) e índice único
/// GLOBAL por provedor e identificador nas linhas não desconectadas e já verificadas no provedor (B-2): o RLS esconde a
/// linha alheia, então só o índice detecta o merchant que já é de outra empresa. Conexão nunca verificada não prende nada.
/// </summary>
public class ConexaoIntegracaoConfiguration : IEntityTypeConfiguration<ConexaoIntegracao>
{
    public const string IndiceIdentificadorAtivo = "ix_conexao_integracao_provedor_identificador_ativa";

    public void Configure(EntityTypeBuilder<ConexaoIntegracao> b)
    {
        b.ToTable("conexao_integracao", t =>
        {
            // Faixa dos enums na própria tabela (B-12): valor fora dela sumiria do polling e do índice sem erro.
            t.HasCheckConstraint("ck_conexao_integracao_modo", FaixaDe<ModoConexaoIntegracao>("modo"));
            t.HasCheckConstraint("ck_conexao_integracao_saude", FaixaDe<SaudeConexaoIntegracao>("saude"));
        });
        b.HasKey(c => c.Id);

        b.Property(c => c.Id).HasColumnName("id");
        b.Property(c => c.Revisao).HasColumnName("xmin").HasColumnType("xid")
            .ValueGeneratedOnAddOrUpdate().IsConcurrencyToken();
        b.Property(c => c.EmpresaId).HasColumnName("empresa_id").IsRequired();
        b.Property(c => c.Provedor).HasColumnName("provedor").HasMaxLength(ConexaoIntegracao.ProvedorMaximo).IsRequired();
        b.Property(c => c.IdentificadorExterno).HasColumnName("identificador_externo")
            .HasMaxLength(ConexaoIntegracao.IdentificadorMaximo).IsRequired();
        b.Property(c => c.Modo).HasColumnName("modo").HasConversion<int>().IsRequired();
        b.Property(c => c.Saude).HasColumnName("saude").HasConversion<int>().IsRequired();
        b.Property(c => c.UltimoTesteEm).HasColumnName("ultimo_teste_em");
        b.Property(c => c.VerificadaEm).HasColumnName("verificada_em");
        b.Property(c => c.FalhasSeguidas).HasColumnName("falhas_seguidas").IsRequired();
        b.Property(c => c.CriadaEm).HasColumnName("criada_em").IsRequired();
        b.Property(c => c.AlteradaEm).HasColumnName("alterada_em").IsRequired();

        // Uma linha por empresa e provedor: reconectar reaproveita a linha.
        b.HasIndex(c => new { c.EmpresaId, c.Provedor })
            .IsUnique()
            .HasDatabaseName("ix_conexao_integracao_empresa_provedor");

        // Desligar libera o identificador; só a conexão verificada alguma vez o prende, e a saúde atual não solta o dono.
        b.HasIndex(c => new { c.Provedor, c.IdentificadorExterno })
            .HasFilter(FiltroDoIndiceAtivo)
            .IsUnique()
            .HasDatabaseName(IndiceIdentificadorAtivo);

        // Linha órfã de empresa excluída não segura o merchant (B-12).
        b.HasOne<Empresa>().WithMany().HasForeignKey(c => c.EmpresaId).OnDelete(DeleteBehavior.Cascade);
    }

    public static readonly string FiltroDoIndiceAtivo = $"modo <> {(int)ModoConexaoIntegracao.Desconectado} AND verificada_em IS NOT NULL";

    private static string FaixaDe<T>(string coluna) where T : struct, Enum =>
        $"{coluna} IN ({string.Join(", ", Enum.GetValues<T>().Select(v => Convert.ToInt32(v)))})";
}
