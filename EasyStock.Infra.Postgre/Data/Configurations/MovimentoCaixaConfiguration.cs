namespace EasyStock.Infra.Postgre.Data.Configurations
{
    public class MovimentoCaixaConfiguration : IEntityTypeConfiguration<MovimentoCaixa>
    {
        public void Configure(EntityTypeBuilder<MovimentoCaixa> b)
        {
            b.ToTable("movimentos_caixa");
            b.HasKey(x => x.Id);
            b.Property(x => x.Tipo).IsRequired().HasMaxLength(20);
            b.Property(x => x.Valor).HasColumnType("numeric(14,2)");
            b.Property(x => x.Descricao).HasColumnType("text");
            b.Property(x => x.Metodo).HasMaxLength(20);
            b.Property(x => x.Categoria).HasMaxLength(60);
            b.Property(x => x.Referencia).HasMaxLength(120);
            b.Property(x => x.RegistradoPorNome).HasMaxLength(120);
            b.Property(x => x.Origem).HasMaxLength(20);
            b.Property(x => x.EstornadoPorNome).HasMaxLength(120);
            b.Property(x => x.MotivoEstorno).HasColumnType("text");

            b.HasOne(x => x.Empresa).WithMany().HasForeignKey(x => x.EmpresaId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne(x => x.Loja).WithMany().HasForeignKey(x => x.LojaId).OnDelete(DeleteBehavior.SetNull);

            // O unico parcial nao serve a busca por empresa (so cobre referencia do aparelho): mantem o indice da FK.
            b.HasIndex(x => x.EmpresaId);
            // #3764 (banco-modelo-3): o lancamento do aparelho ("mobile:<id>") entra uma vez por empresa. Parcial: so a
            // referencia do aparelho (as digitadas repetem) e so o movimento ativo (o estornado libera a referencia).
            b.HasIndex(x => new { x.EmpresaId, x.Referencia })
                .IsUnique()
                .HasDatabaseName("ix_movimentos_caixa_referencia_mobile_unica")
                .HasFilter("\"Referencia\" LIKE 'mobile:%' AND \"EstornadoEm\" IS NULL");

            // Ignore prop derivada
            b.Ignore(x => x.Ativo);
            b.Ignore(x => x.SinalNoCaixa);
        }
    }

    public class FechamentoCaixaConfiguration : IEntityTypeConfiguration<FechamentoCaixa>
    {
        public void Configure(EntityTypeBuilder<FechamentoCaixa> b)
        {
            b.ToTable("fechamentos_caixa");
            b.HasKey(x => x.Id);
            b.Property(x => x.SaldoInicial).HasColumnType("numeric(14,2)");
            b.Property(x => x.TotalVendas).HasColumnType("numeric(14,2)");
            b.Property(x => x.TotalPagamentosPedidos).HasColumnType("numeric(14,2)");
            b.Property(x => x.TotalEntradasExtras).HasColumnType("numeric(14,2)");
            b.Property(x => x.TotalSaidasExtras).HasColumnType("numeric(14,2)");
            b.Property(x => x.SaldoFinal).HasColumnType("numeric(14,2)");
            b.Property(x => x.FechadoPorNome).HasMaxLength(120);
            b.Property(x => x.Observacoes).HasColumnType("text");
            b.Property(x => x.ValorContado).HasColumnType("numeric(14,2)");
            b.Property(x => x.DinheiroEsperado).HasColumnType("numeric(14,2)");
            b.Property(x => x.DinheiroEntrouDepois).HasColumnType("numeric(14,2)");

            b.HasOne(x => x.Empresa).WithMany().HasForeignKey(x => x.EmpresaId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne(x => x.Loja).WithMany().HasForeignKey(x => x.LojaId).OnDelete(DeleteBehavior.SetNull);

            b.HasIndex(x => new { x.EmpresaId, x.LojaId, x.Data }).IsUnique();
        }
    }
}
