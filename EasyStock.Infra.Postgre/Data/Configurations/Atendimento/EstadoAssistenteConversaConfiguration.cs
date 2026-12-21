using EasyStock.Domain.Entities.Atendimento;

namespace EasyStock.Infra.Postgre.Data.Configurations.Atendimento;

/// <summary>
/// EF mapping de <c>atendimento_assistente_estado</c> (#3900): uma linha por conversa. RLS forçado por
/// <c>empresa_id</c> (ADR-0010) na migração; o filtro global de tenant vem do <c>EmpresaId</c>.
/// </summary>
public class EstadoAssistenteConversaConfiguration : IEntityTypeConfiguration<EstadoAssistenteConversa>
{
    public void Configure(EntityTypeBuilder<EstadoAssistenteConversa> b)
    {
        b.ToTable("atendimento_assistente_estado");
        b.HasKey(e => e.ConversaId);

        b.Property(e => e.ConversaId).HasColumnName("conversa_id").ValueGeneratedNever();
        b.Property(e => e.EmpresaId).HasColumnName("empresa_id").IsRequired();
        b.Property(e => e.Desligada).HasColumnName("desligada").IsRequired();
        // Ficha de concorrência: mensagem nova reagenda o turno enquanto outro ainda roda; quem gravar por último com a
        // data antiga perde, em vez de apagar o agendamento novo.
        b.Property(e => e.TurnoDevidoEm).HasColumnName("turno_devido_em").IsConcurrencyToken();
        b.Property(e => e.RespostasSeguidas).HasColumnName("respostas_seguidas").IsRequired();
        b.Property(e => e.HumanoChamadoEm).HasColumnName("humano_chamado_em");
        b.Property(e => e.RascunhoTexto).HasColumnName("rascunho_texto");
        b.Property(e => e.RascunhoEm).HasColumnName("rascunho_em");
        b.Property(e => e.PropostasJson).HasColumnName("propostas_json").HasColumnType("jsonb").IsRequired();
        b.Property(e => e.CriadoEm).HasColumnName("criado_em").IsRequired();
        b.Property(e => e.AlteradoEm).HasColumnName("alterado_em").IsRequired();

        // O worker varre só quem tem turno marcado.
        b.HasIndex(e => e.TurnoDevidoEm)
            .HasFilter("turno_devido_em IS NOT NULL")
            .HasDatabaseName("ix_atendimento_assistente_estado_turno_devido");

        b.HasOne<Conversa>()
            .WithMany()
            .HasForeignKey(e => e.ConversaId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
