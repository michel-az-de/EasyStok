using EasyStock.Domain.Integration;

namespace EasyStock.Infra.Postgre.Data.Configurations;

/// <summary>
/// EF mapping de <c>pedido_canal</c>, <c>pedido_item_complementos</c> e <c>pedido_canal_acoes</c> (F1.4, #3860). As três
/// têm <c>empresa_id</c> e RLS forçado (ADR-0010). Colunas em snake_case, como <c>conexao_integracao</c>.
/// </summary>
public class PedidoCanalConfiguration : IEntityTypeConfiguration<PedidoCanal>
{
    public const string IndiceIdExterno = "ix_pedido_canal_empresa_canal_id_externo";
    public const string IndicePedido = "ix_pedido_canal_pedido_id";

    public void Configure(EntityTypeBuilder<PedidoCanal> b)
    {
        b.ToTable("pedido_canal");
        b.HasKey(c => c.Id);

        b.Property(c => c.Id).HasColumnName("id");
        b.Property(c => c.Revisao).HasColumnName("xmin").HasColumnType("xid")
            .ValueGeneratedOnAddOrUpdate().IsConcurrencyToken();
        b.Property(c => c.EmpresaId).HasColumnName("empresa_id").IsRequired();
        b.Property(c => c.PedidoId).HasColumnName("pedido_id").IsRequired();
        b.Property(c => c.Canal).HasColumnName("canal").HasMaxLength(PedidoCanal.CanalMaximo).IsRequired();
        b.Property(c => c.IdExterno).HasColumnName("id_externo").HasMaxLength(PedidoCanal.IdExternoMaximo).IsRequired();
        b.Property(c => c.DisplayId).HasColumnName("display_id").HasMaxLength(PedidoCanal.DisplayIdMaximo);
        b.Property(c => c.EhTeste).HasColumnName("eh_teste").IsRequired();
        b.Property(c => c.QuemEntrega).HasColumnName("quem_entrega").HasConversion<int?>();
        b.Property(c => c.PrazoAceiteEm).HasColumnName("prazo_aceite_em");
        b.Property(c => c.AceitoEm).HasColumnName("aceito_em");
        b.Property(c => c.SubsidioCanal).HasColumnName("subsidio_canal").HasColumnType("numeric(14,2)").IsRequired();
        b.Property(c => c.TaxasCanal).HasColumnName("taxas_canal").HasColumnType("numeric(14,2)").IsRequired();
        b.Property(c => c.Troco).HasColumnName("troco").HasColumnType("numeric(14,2)");
        b.Property(c => c.CodigoColeta).HasColumnName("codigo_coleta").HasMaxLength(PedidoCanal.CodigoColetaMaximo);
        b.Property(c => c.DocumentoNota).HasColumnName("documento_nota").HasMaxLength(PedidoCanal.DocumentoMaximo);
        b.Property(c => c.JsonBruto).HasColumnName("json_bruto").HasColumnType("text");
        b.Property(c => c.CriadoEm).HasColumnName("criado_em").IsRequired();

        // Sem navegação: o pedido não ganha referência ao canal (a spec é tabela 1:1 ao lado, não coluna no pedido). O 1:1 é o
        // índice único abaixo: com WithOne o EF trataria o segundo PedidoCanal do mesmo pedido, no mesmo contexto, como troca
        // do dependente e apagaria a linha original em vez de deixar o banco recusar.
        // #3970 (C1-6): FK composta (pedido, empresa) contra a chave alternativa (Id, EmpresaId) de pedidos. A policy só olha o
        // empresa_id da própria linha; sem isto uma linha de uma empresa podia apontar para o pedido de outra.
        b.HasOne<Pedido>().WithMany().HasForeignKey(c => new { c.PedidoId, c.EmpresaId })
            .HasPrincipalKey(p => new { p.Id, p.EmpresaId }).OnDelete(DeleteBehavior.Cascade);

        // Único em (pedido, empresa): é o 1:1 e também o índice de apoio da FK composta (sem índice repetido). Como a empresa é
        // função do pedido, equivale a único só por pedido.
        b.HasIndex(c => new { c.PedidoId, c.EmpresaId }).IsUnique().HasDatabaseName(IndicePedido);
        b.HasAlternateKey(c => new { c.Id, c.EmpresaId }).HasName("ak_pedido_canal_id_empresa_id");
        b.HasIndex(c => new { c.EmpresaId, c.Canal, c.IdExterno }).IsUnique().HasDatabaseName(IndiceIdExterno);
        // O expurgo de 1 ano (D20) varre só o que ainda guarda documento ou bruto.
        b.HasIndex(c => c.CriadoEm).HasDatabaseName("ix_pedido_canal_criado_em_com_dado_pessoal")
            .HasFilter("documento_nota IS NOT NULL OR json_bruto IS NOT NULL");
    }
}

public class PedidoItemComplementoConfiguration : IEntityTypeConfiguration<PedidoItemComplemento>
{
    public void Configure(EntityTypeBuilder<PedidoItemComplemento> b)
    {
        b.ToTable("pedido_item_complementos");
        b.HasKey(c => c.Id);

        b.Property(c => c.Id).HasColumnName("id");
        b.Property(c => c.EmpresaId).HasColumnName("empresa_id").IsRequired();
        b.Property(c => c.PedidoItemId).HasColumnName("pedido_item_id").IsRequired();
        b.Property(c => c.Nome).HasColumnName("nome").HasMaxLength(PedidoItemComplemento.NomeMaximo).IsRequired();
        b.Property(c => c.Grupo).HasColumnName("grupo").HasMaxLength(PedidoItemComplemento.NomeMaximo);
        b.Property(c => c.Quantidade).HasColumnName("quantidade").HasColumnType("numeric(14,3)").IsRequired();
        b.Property(c => c.PrecoUnitario).HasColumnName("preco_unitario").HasColumnType("numeric(14,2)").IsRequired();
        b.Property(c => c.CodigoExterno).HasColumnName("codigo_externo").HasMaxLength(PedidoItemComplemento.CodigoExternoMaximo);

        b.HasOne<PedidoItem>().WithMany().HasForeignKey(c => c.PedidoItemId).OnDelete(DeleteBehavior.Cascade);
        b.HasIndex(c => c.PedidoItemId).HasDatabaseName("ix_pedido_item_complementos_pedido_item_id");
    }
}

public class PedidoCanalAcaoConfiguration : IEntityTypeConfiguration<PedidoCanalAcao>
{
    public void Configure(EntityTypeBuilder<PedidoCanalAcao> b)
    {
        b.ToTable("pedido_canal_acoes");
        b.HasKey(c => c.Id);

        b.Property(c => c.Id).HasColumnName("id");
        b.Property(c => c.EmpresaId).HasColumnName("empresa_id").IsRequired();
        b.Property(c => c.PedidoCanalId).HasColumnName("pedido_canal_id").IsRequired();
        b.Property(c => c.Acao).HasColumnName("acao").HasMaxLength(PedidoCanalAcao.AcaoMaxima).IsRequired();
        b.Property(c => c.Resultado).HasColumnName("resultado").HasMaxLength(PedidoCanalAcao.ResultadoMaximo).IsRequired();
        b.Property(c => c.CriadaEm).HasColumnName("criada_em").IsRequired();

        // #3970 (C1-6): a ação é da mesma empresa do pedido de canal.
        b.HasOne<PedidoCanal>().WithMany().HasForeignKey(c => new { c.PedidoCanalId, c.EmpresaId })
            .HasPrincipalKey(p => new { p.Id, p.EmpresaId }).OnDelete(DeleteBehavior.Cascade);
        b.HasIndex(c => new { c.PedidoCanalId, c.EmpresaId }).HasDatabaseName("ix_pedido_canal_acoes_pedido_canal_id_empresa_id");
    }
}
