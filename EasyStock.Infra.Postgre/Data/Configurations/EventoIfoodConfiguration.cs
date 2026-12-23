using EasyStock.Domain.Integration;

namespace EasyStock.Infra.Postgre.Data.Configurations;

/// <summary>
/// EF mapping de <c>ifood_eventos</c> (RLS forçado por <c>empresa_id</c>, ADR-0010) e de <c>ifood_eventos_sem_vinculo</c>
/// (plataforma, sem <c>empresa_id</c> e sem RLS por desenho; declarada em <c>CoberturaRlsTests</c>) (F1.3, #3859).
/// A gravação é por <c>INSERT ... ON CONFLICT DO NOTHING</c> no poller: o índice único é o que garante o "uma vez".
/// </summary>
public class EventoIfoodConfiguration : IEntityTypeConfiguration<EventoIfood>, IEntityTypeConfiguration<EventoIfoodSemVinculo>
{
    public const string IndiceEventoId = "ix_ifood_eventos_evento_id";

    public void Configure(EntityTypeBuilder<EventoIfood> b)
    {
        b.ToTable("ifood_eventos");
        b.HasKey(e => e.Id);
        b.Property(e => e.Id).HasColumnName("id");
        b.Property(e => e.EmpresaId).HasColumnName("empresa_id").IsRequired();
        b.Property(e => e.EventoId).HasColumnName("evento_id").HasMaxLength(64).IsRequired();
        b.Property(e => e.MerchantId).HasColumnName("merchant_id").HasMaxLength(64).IsRequired();
        b.Property(e => e.Codigo).HasColumnName("codigo").HasMaxLength(16).IsRequired();
        b.Property(e => e.OrderId).HasColumnName("order_id").HasMaxLength(64).IsRequired();
        b.Property(e => e.CriadoNoIfood).HasColumnName("criado_no_ifood").IsRequired();
        b.Property(e => e.RecebidoEm).HasColumnName("recebido_em").IsRequired();
        b.Property(e => e.Situacao).HasColumnName("situacao").HasConversion<int>().IsRequired();
        b.Property(e => e.ProcessadoEm).HasColumnName("processado_em");
        b.Property(e => e.Tentativas).HasColumnName("tentativas").IsRequired();
        b.Property(e => e.UltimoErro).HasColumnName("ultimo_erro").HasMaxLength(EventoIfood.ErroMaximo);

        // Global: o id do evento é do iFood e único; a empresa dona vem do vínculo da loja.
        b.HasIndex(e => e.EventoId).IsUnique().HasDatabaseName(IndiceEventoId);
        b.HasIndex(e => new { e.EmpresaId, e.Situacao, e.CriadoNoIfood }).HasDatabaseName("ix_ifood_eventos_empresa_situacao_criado");
    }

    public void Configure(EntityTypeBuilder<EventoIfoodSemVinculo> b)
    {
        b.ToTable("ifood_eventos_sem_vinculo");
        b.HasKey(e => e.Id);
        b.Property(e => e.Id).HasColumnName("id");
        b.Property(e => e.EventoId).HasColumnName("evento_id").HasMaxLength(64).IsRequired();
        b.Property(e => e.MerchantId).HasColumnName("merchant_id").HasMaxLength(64).IsRequired();
        b.Property(e => e.Codigo).HasColumnName("codigo").HasMaxLength(16).IsRequired();
        b.Property(e => e.OrderId).HasColumnName("order_id").HasMaxLength(64).IsRequired();
        b.Property(e => e.CriadoNoIfood).HasColumnName("criado_no_ifood").IsRequired();
        b.Property(e => e.RecebidoEm).HasColumnName("recebido_em").IsRequired();
        b.HasIndex(e => e.EventoId).IsUnique().HasDatabaseName("ix_ifood_eventos_sem_vinculo_evento_id");
    }
}
