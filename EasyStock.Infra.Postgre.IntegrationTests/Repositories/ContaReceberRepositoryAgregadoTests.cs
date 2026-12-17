using EasyStock.Domain.Entities;
using EasyStock.Domain.Entities.Financeiro;
using EasyStock.Domain.Enums.Financeiro;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;

namespace EasyStock.Infra.Postgre.IntegrationTests.Repositories;

/// <summary>
/// #1774, lado a receber: o recebimento novo entra como inserção, e a conciliação do Pix enxerga a conta com TODAS
/// as parcelas (lendo só a parcela do txid, a conta de três parcelas virava "Paga" com duas pendentes).
/// </summary>
[Collection("PostgreSqlTestCollection")]
public sealed class ContaReceberRepositoryAgregadoTests(PostgreSqlDatabaseFixture fixture)
{
    private static async Task<(Guid EmpresaId, Guid ContaId, Guid PrimeiraParcelaId)> SemearAsync(PostgreSqlDatabaseFixture fixture)
    {
        await using var db = fixture.CreateDbContext();
        var empresaId = Guid.NewGuid();
        db.SetMobileTenantContext(empresaId);
        db.Empresas.Add(new Empresa
        {
            Id = empresaId, Nome = "Emp", Documento = empresaId.ToString("N")[..14],
            CriadoEm = DateTime.UtcNow, AlteradoEm = DateTime.UtcNow
        });
        var categoria = CategoriaFinanceira.Criar(empresaId, "Rec", TipoCategoriaFinanceira.Receita);
        db.CategoriasFinanceiras.Add(categoria);
        var conta = ContaReceber.Criar(empresaId, null, categoria.Id, "Encomenda fiada", DateTime.UtcNow.Date);
        conta.AdicionarParcela(1, 40m, DateTime.UtcNow.Date.AddDays(5));
        conta.AdicionarParcela(2, 40m, DateTime.UtcNow.Date.AddDays(35));
        conta.Emitir();
        db.ContasReceber.Add(conta);
        await db.SaveChangesAsync();
        return (empresaId, conta.Id, conta.Parcelas.Single(p => p.Numero == 1).Id);
    }

    [SkippableFact]
    public async Task Recebimento_novo_em_parcela_ja_gravada_e_inserido()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL unavailable");
        var (empresaId, _, parcelaId) = await SemearAsync(fixture);

        await using (var db = fixture.CreateDbContext())
        {
            db.SetMobileTenantContext(empresaId);
            var repo = new Infra.Postgre.Repositories.ContaReceberRepository(db);
            var parcela = await repo.GetParcelaWithContaAsync(empresaId, parcelaId);
            parcela!.RegistrarPagamento(
                PagamentoParcela.CriarConfirmado(empresaId, TipoLadoFinanceiro.Receber, 15m, "Pix", DateTime.UtcNow), DateTime.UtcNow);
            parcela.ContaReceber!.AtualizarStatusPorParcelas();

            await repo.UpdateAsync(parcela.ContaReceber);
            await db.SaveChangesAsync();
        }

        await using var leitura = fixture.CreateDbContext();
        leitura.SetMobileTenantContext(empresaId);
        var gravada = await leitura.ParcelasReceber.Include(p => p.Pagamentos).SingleAsync(p => p.Id == parcelaId);
        gravada.Pagamentos.Should().ContainSingle(p => p.Valor == 15m);
    }

    [SkippableFact]
    public async Task Leitura_pelo_txid_do_Pix_traz_a_conta_com_todas_as_parcelas()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL unavailable");
        var (empresaId, _, parcelaId) = await SemearAsync(fixture);
        var txid = "txid" + Guid.NewGuid().ToString("N")[..22];

        await using (var db = fixture.CreateDbContext())
        {
            db.SetMobileTenantContext(empresaId);
            var parcela = await db.ParcelasReceber.SingleAsync(p => p.Id == parcelaId);
            parcela.AssociarPix(txid, "copia-e-cola", "qr", DateTime.UtcNow.AddHours(1));
            await db.SaveChangesAsync();
        }

        await using var leitura = fixture.CreateDbContext();
        var repoLeitura = new Infra.Postgre.Repositories.ContaReceberRepository(leitura);
        using (leitura.UseRowLevelSecurityBypass())
        {
            var lida = await repoLeitura.GetParcelaByEfiTxidAsync(txid);

            lida.Should().NotBeNull();
            lida!.ContaReceber!.Parcelas.Should().HaveCount(2, "o status da conta é decidido olhando todas as parcelas");
        }
    }

    [SkippableFact]
    public async Task ExisteEventoAposMarco_acha_so_o_aviso_posterior_ao_ultimo_marco_do_mesmo_tipo_conta_e_empresa()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL unavailable");
        var (empresaId, contaId, _) = await SemearAsync(fixture);
        const string aviso = "Entraram R$ 40,00 a mais, somando a conta e o pedido: confira.";
        const string marco = "Excedente devolvido.";
        async Task Gravar(TipoEventoContaFinanceira tipo, string texto)
        {
            await using var db = fixture.CreateDbContext();
            db.SetMobileTenantContext(empresaId);
            await new Infra.Postgre.Repositories.ContaReceberRepository(db).AddEventoAsync(
                ContaFinanceiraEvento.ParaContaReceber(empresaId, contaId, tipo, texto));
            await db.SaveChangesAsync();
            await Task.Delay(20);
        }
        async Task<bool> Existe(string trecho, Guid? empresa = null, Guid? conta = null, TipoEventoContaFinanceira tipo = TipoEventoContaFinanceira.ParcelaAjustada)
        {
            await using var leitura = fixture.CreateDbContext();
            leitura.SetMobileTenantContext(empresa ?? empresaId);
            return await new Infra.Postgre.Repositories.ContaReceberRepository(leitura)
                .ExisteEventoAposMarcoAsync(empresa ?? empresaId, conta ?? contaId, tipo, trecho, marco);
        }

        (await Existe(aviso)).Should().BeFalse();
        await Gravar(TipoEventoContaFinanceira.ParcelaAjustada, aviso);
        (await Existe(aviso)).Should().BeTrue();
        (await Existe("R$ 50,00")).Should().BeFalse();
        (await Existe(aviso, tipo: TipoEventoContaFinanceira.Reaberta)).Should().BeFalse();
        (await Existe(aviso, conta: Guid.NewGuid())).Should().BeFalse();
        (await Existe(aviso, empresa: Guid.NewGuid())).Should().BeFalse();

        await Gravar(TipoEventoContaFinanceira.ParcelaAjustada, marco);
        (await Existe(aviso)).Should().BeFalse();
        await Gravar(TipoEventoContaFinanceira.Reaberta, marco); // marco de outro tipo nao conta nem apaga
        await Gravar(TipoEventoContaFinanceira.ParcelaAjustada, "Conta encerrada. " + aviso);
        (await Existe(aviso)).Should().BeTrue();
    }
}
