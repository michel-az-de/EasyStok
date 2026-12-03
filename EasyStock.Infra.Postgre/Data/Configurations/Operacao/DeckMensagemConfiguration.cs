using EasyStock.Domain.Entities.Operacao;

namespace EasyStock.Infra.Postgre.Data.Configurations.Operacao;

/// <summary>Mensagens do deck (#3612). Com <c>EmpresaId</c>: filtro global e RLS (ADR-0010).</summary>
public class DeckMensagemConfiguration : IEntityTypeConfiguration<DeckMensagem>
{
    public void Configure(EntityTypeBuilder<DeckMensagem> b)
    {
        b.ToTable("deck_mensagens");
        b.HasKey(m => m.Id);

        b.Property(m => m.EmpresaId).IsRequired();
        b.Property(m => m.Origem).HasMaxLength(DeckMensagem.OrigemMaximo).IsRequired();
        b.Property(m => m.Titulo).HasMaxLength(DeckMensagem.TituloMaximo).IsRequired();
        b.Property(m => m.Texto).HasMaxLength(DeckMensagem.TextoMaximo).IsRequired();
        b.Property(m => m.Nivel).HasConversion<int>().IsRequired();
        b.Property(m => m.Opcoes).IsRequired();
        b.Property(m => m.ChaveIdempotencia).HasMaxLength(DeckMensagem.ChaveMaximo);
        b.Property(m => m.Estado).HasConversion<int>().IsRequired();
        b.Property(m => m.CriadaEm).IsRequired();
        b.Property(m => m.ExpiraEm).IsRequired();
        b.Property(m => m.OpcaoEscolhida).HasMaxLength(DeckMensagem.OpcaoMaximo);

        // Idempotência por empresa; NULL não colide no índice único do Postgres.
        b.HasIndex(m => new { m.EmpresaId, m.ChaveIdempotencia }).IsUnique()
            .HasDatabaseName("ix_deck_mensagens_empresa_chave");

        // Lista do deck e contagem de abertas: por empresa, estado e ordem de chegada.
        b.HasIndex(m => new { m.EmpresaId, m.Estado, m.CriadaEm })
            .HasDatabaseName("ix_deck_mensagens_empresa_estado_criada");
    }
}
