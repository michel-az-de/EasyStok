using EasyStock.Domain.Integration;

namespace EasyStock.Infra.Postgre.Data.Configurations;

/// <summary>
/// EF mapping de <c>conexao_integracao</c> (F1.1, #3857). RLS forçado por <c>EmpresaId</c> (ADR-0010) e índice único
/// GLOBAL por provedor e identificador nas linhas não desconectadas: o RLS esconde a linha alheia, então só o índice
/// detecta o merchant que já é de outra empresa.
/// </summary>
public class ConexaoIntegracaoConfiguration : IEntityTypeConfiguration<ConexaoIntegracao>
{
    public const string IndiceIdentificadorAtivo = "ix_conexao_integracao_provedor_identificador_ativa";

    public void Configure(EntityTypeBuilder<ConexaoIntegracao> b)
    {
        b.ToTable("conexao_integracao");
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
        b.Property(c => c.FalhasSeguidas).HasColumnName("falhas_seguidas").IsRequired();
        b.Property(c => c.CriadaEm).HasColumnName("criada_em").IsRequired();
        b.Property(c => c.AlteradaEm).HasColumnName("alterada_em").IsRequired();

        // Uma linha por empresa e provedor: reconectar reaproveita a linha.
        b.HasIndex(c => new { c.EmpresaId, c.Provedor })
            .IsUnique()
            .HasDatabaseName("ix_conexao_integracao_empresa_provedor");

        // 3 = ModoConexaoIntegracao.Desconectado: desligar libera o identificador.
        b.HasIndex(c => new { c.Provedor, c.IdentificadorExterno })
            .HasFilter("modo <> 3")
            .IsUnique()
            .HasDatabaseName(IndiceIdentificadorAtivo);
    }
}
