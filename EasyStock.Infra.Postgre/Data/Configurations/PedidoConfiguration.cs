using EasyStock.Domain.Sales;
using EasyStock.Domain.ValueObjects;

namespace EasyStock.Infra.Postgre.Data.Configurations
{
    public class PedidoConfiguration : IEntityTypeConfiguration<Pedido>
    {
        public void Configure(EntityTypeBuilder<Pedido> b)
        {
            b.ToTable("pedidos");
            b.HasKey(p => p.Id);

            // Optimistic concurrency via xmin (sem migration nova).
            b.Property<uint>("xmin")
                .HasColumnName("xmin")
                .IsRowVersion();

            b.Property(p => p.ClienteNome).HasMaxLength(150);
            b.Property(p => p.ClienteApt).HasMaxLength(32);
            b.Property(p => p.ClienteTelefone).HasMaxLength(32);
            b.Property(p => p.EnderecoEntrega).HasColumnType("text");
            b.Property(p => p.BairroEntrega).HasMaxLength(150);
            b.Property(p => p.CepEntrega).HasMaxLength(8);
            // Status: 32 chars cobrem todos os enum values (maior atual = "aguardando_aprovacao_baba" = 25).
            // Aumento de 20 → 32 acompanha migration aditiva de TASK-EZ-APROVAR-001.
            b.Property(p => p.Status).IsRequired().HasMaxLength(32);

            // Total: Dinheiro VO persistido como decimal numeric(14,2).
            // Schema do DB inalterado — só o tipo no Domain virou tipado.
            // Materializa via Dinheiro.FromDecimal (lança em valor negativo,
            // sinalizando dado corrompido em vez de carregar silenciosamente).
            b.Property(p => p.Total)
                .HasConversion(
                    v => v.Valor,
                    v => Dinheiro.FromDecimal(v))
                .HasColumnType("numeric(14,2)");

            // #3545: desconto de primeiro pedido, fixo em reais; a chave é o hash do telefone (uma vez por número).
            b.Property(p => p.Desconto).HasColumnType("numeric(14,2)").IsRequired().HasDefaultValue(0m);
            b.Property(p => p.DescontoPrimeiroPedidoChave).HasMaxLength(64);

            b.Property(p => p.Observacoes).HasColumnType("text");
            b.Property(p => p.Origem).HasMaxLength(20);
            b.Property(p => p.Canal).HasMaxLength(20);
            b.HasAlternateKey(p => new { p.Id, p.EmpresaId }).HasName("ak_pedidos_id_empresa_id"); // #3970: alvo da FK composta de pedido_canal
            b.Property(p => p.Modalidade).HasDefaultValue(ModalidadeDoPedido.Entrega); // #3466: default no banco, linha antiga lê Entrega
            b.OwnsOne(p => p.OrigemAnuncio, OrigemAnuncioMapeamento.Mapear); // #2928
            b.Property(p => p.MobileOrderId).HasMaxLength(64);
            b.Property(p => p.AvaliacaoSolicitadaEm)
                .HasColumnName("avaliacao_solicitada_em")
                .IsRequired(false);

            b.Property(p => p.QuitadoHistoricoEm)
                .HasColumnName("quitado_historico_em")
                .IsRequired(false);

            // ── Resolução Storefront (TASK-EZ-APROVAR-001) ─────────────
            b.Property(p => p.AprovadoEm)
                .HasColumnName("aprovado_em")
                .IsRequired(false);
            b.Property(p => p.AprovadoPorUsuarioId)
                .HasColumnName("aprovado_por_usuario_id")
                .IsRequired(false);
            b.Property(p => p.RecusadoEm)
                .HasColumnName("recusado_em")
                .IsRequired(false);
            b.Property(p => p.RecusadoPorUsuarioId)
                .HasColumnName("recusado_por_usuario_id")
                .IsRequired(false);
            b.Property(p => p.MotivoRecusa)
                .HasColumnName("motivo_recusa")
                .HasMaxLength(40)
                .IsRequired(false);
            b.Property(p => p.MensagemRecusaCliente)
                .HasColumnName("mensagem_recusa_cliente")
                .HasMaxLength(280)
                .IsRequired(false);
            // S12 (#1119): aprovação manual só na exceção (ex.: fora de área).
            b.Property(p => p.RequerAprovacao)
                .HasColumnName("requer_aprovacao")
                .HasDefaultValue(false)
                .IsRequired();
            b.Property(p => p.MotivoRequerAprovacao)
                .HasColumnName("motivo_requer_aprovacao")
                .HasMaxLength(Pedido.MotivoRequerAprovacaoMaxLength)
                .IsRequired(false);

            // S21: início previsto do preparo e trava do aviso de atraso.
            b.Property(p => p.InicioPrevistoEm)
                .HasColumnName("inicio_previsto_em")
                .IsRequired(false);
            b.Property(p => p.AtrasoNotificadoEm)
                .HasColumnName("atraso_notificado_em")
                .IsRequired(false);
            // #2096: confirmação da encomenda pelo cliente.
            b.Property(p => p.ConfirmadoPeloClienteEm)
                .HasColumnName("confirmado_pelo_cliente_em")
                .IsRequired(false);
            // Varredura do PedidoAtrasoJob a cada 60 s: só os aguardando ainda não avisados.
            b.HasIndex(p => p.InicioPrevistoEm)
                .HasDatabaseName("ix_pedidos_atraso_pendente")
                .HasFilter("\"Status\" = 'aguardando' AND atraso_notificado_em IS NULL AND inicio_previsto_em IS NOT NULL");

            // S53: número do dia de produção, único por empresa e dia.
            b.Property(p => p.NumeroDoDia)
                .HasColumnName("numero_do_dia")
                .IsRequired(false);
            b.Property(p => p.DataNumero)
                .HasColumnName("data_numero")
                .IsRequired(false);
            // O índice abaixo é filtrado e não serve às consultas por empresa: o da FK fica explícito, senão o EF o
            // derruba achando que o composto o cobre.
            b.HasIndex(p => p.EmpresaId).HasDatabaseName("IX_pedidos_EmpresaId");
            b.HasIndex(p => new { p.EmpresaId, p.DataNumero, p.NumeroDoDia })
                .HasDatabaseName("ux_pedidos_empresa_numero_do_dia")
                .IsUnique()
                .HasFilter("numero_do_dia IS NOT NULL");
            // #3545: uma vez por número: pedido cancelado devolve o benefício (Status gravado por StatusPedidoMapper).
            b.HasIndex(p => new { p.EmpresaId, p.DescontoPrimeiroPedidoChave })
                .HasDatabaseName("ux_pedidos_empresa_desconto_primeiro_pedido")
                .IsUnique()
                .HasFilter("\"DescontoPrimeiroPedidoChave\" IS NOT NULL AND \"Status\" <> 'cancelado'");
            // #1725-10: a lista do console (KdsPedidoQueries) e a de pedidos com status filtram por empresa e status e
            // ordenam pela criação; sem este índice o Postgres lê todos os pedidos da empresa a cada atualização.
            b.HasIndex(p => new { p.EmpresaId, p.Status, p.CriadoEm })
                .HasDatabaseName("ix_pedidos_empresa_status_criado_em");

            b.HasOne(p => p.Empresa)
                .WithMany()
                .HasForeignKey(p => p.EmpresaId)
                .OnDelete(DeleteBehavior.Restrict);

            b.HasOne(p => p.Cliente)
                .WithMany()
                .HasForeignKey(p => p.ClienteId)
                .OnDelete(DeleteBehavior.SetNull);

            b.HasOne(p => p.Loja)
                .WithMany()
                .HasForeignKey(p => p.LojaId)
                .OnDelete(DeleteBehavior.SetNull);

            b.HasOne(p => p.Venda)
                .WithMany()
                .HasForeignKey(p => p.VendaId)
                .OnDelete(DeleteBehavior.SetNull);

            b.HasMany(p => p.Itens)
                .WithOne(i => i.Pedido)
                .HasForeignKey(i => i.PedidoId)
                .OnDelete(DeleteBehavior.Cascade);

            // #3764: o banco barra DELETE de pedido com evento ou pagamento (FK Restrict/NO ACTION). Pagamentos usa ClientCascade:
            // o EF ainda apaga o pagamento tirado da colecao (desfazer pagamento); com Restrict ele lancaria "association severed".
            b.HasMany(p => p.Eventos)
                .WithOne(e => e.Pedido)
                .HasForeignKey(e => e.PedidoId)
                .OnDelete(DeleteBehavior.Restrict);

            b.HasMany(p => p.Pagamentos)
                .WithOne(pg => pg.Pedido)
                .HasForeignKey(pg => pg.PedidoId)
                .OnDelete(DeleteBehavior.ClientCascade);
        }
    }

    public class PedidoItemConfiguration : IEntityTypeConfiguration<PedidoItem>
    {
        public void Configure(EntityTypeBuilder<PedidoItem> b)
        {
            b.ToTable("pedido_itens");
            b.HasKey(x => x.Id);
            b.Property(x => x.Nome).IsRequired().HasMaxLength(150);
            b.Property(x => x.Emoji).HasMaxLength(16);
            b.Property(x => x.Unidade).HasMaxLength(32);
            b.Property(x => x.Quantidade).HasColumnType("numeric(14,3)");
            b.Property(x => x.PrecoUnitario).HasColumnType("numeric(14,2)");
            b.Property(x => x.Subtotal).HasColumnType("numeric(14,2)");
            b.Property(x => x.Observacao).HasColumnType("text");

            // Rastreabilidade storefront (ADR-0035): snapshot, sem FK p/ refs storefront.
            // Os Guid? (CardapioItemId, CardapioItemVariacaoId, ProdutoVariacaoId) são colunas
            // escalares (sem navegação → sem relacionamento EF). Só os snapshots de texto têm tamanho.
            b.Property(x => x.VariacaoRotuloSnapshot).HasMaxLength(60);
            b.Property(x => x.SkuSnapshot).HasMaxLength(100);
            b.Property(x => x.LinhaSnapshot).HasMaxLength(30);
            b.Property(x => x.ConservacaoSnapshot).HasMaxLength(20); // S53
            b.Property(x => x.EhDeCanal).HasDefaultValue(false); // F1.4 (#3860): item existente lê false

            b.HasOne(x => x.Produto)
                .WithMany()
                .HasForeignKey(x => x.ProdutoId)
                .OnDelete(DeleteBehavior.SetNull);
        }
    }

    public class PedidoEventoConfiguration : IEntityTypeConfiguration<PedidoEvento>
    {
        public void Configure(EntityTypeBuilder<PedidoEvento> b)
        {
            b.ToTable("pedido_eventos");
            b.HasKey(x => x.Id);
            b.Property(x => x.Tipo).IsRequired().HasMaxLength(40);
            // 32 = mesmo limite da coluna Status do pedido: 'aguardando_aprovacao_baba' tem 25
            // chars e estourava o varchar(20) em TODO aprovar/recusar (22001, pego via #822).
            b.Property(x => x.StatusAntigo).HasMaxLength(32);
            b.Property(x => x.StatusNovo).HasMaxLength(32);
            b.Property(x => x.Detalhes).HasColumnType("text");
            b.Property(x => x.UsuarioNome).HasMaxLength(120);
            b.Property(x => x.Origem).HasMaxLength(20);
        }
    }

    public class PedidoPagamentoConfiguration : IEntityTypeConfiguration<PedidoPagamento>
    {
        public void Configure(EntityTypeBuilder<PedidoPagamento> b)
        {
            b.ToTable("pedido_pagamentos");
            b.HasKey(x => x.Id);
            b.Property(x => x.Metodo).IsRequired().HasMaxLength(20);
            b.Property(x => x.Valor).HasColumnType("numeric(14,2)");
            b.Property(x => x.Referencia).HasMaxLength(120);
            b.Property(x => x.Observacao).HasColumnType("text");
            b.Property(x => x.RegistradoPorNome).HasMaxLength(120);
            // O unico parcial nao serve a busca por pedido (so cobre linhas com referencia): mantem o indice da FK.
            b.HasIndex(x => x.PedidoId);
            // #3764 (banco-modelo-1): o mesmo recebimento (id do provedor) entra uma vez por pedido. Parcial: sem
            // referencia (dinheiro, parcial) repete.
            b.HasIndex(x => new { x.PedidoId, x.Referencia })
                .IsUnique()
                .HasDatabaseName("ix_pedido_pagamentos_pedido_referencia_unica")
                .HasFilter("\"Referencia\" IS NOT NULL AND \"Referencia\" <> ''");
        }
    }
}
