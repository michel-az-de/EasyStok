using System.Text.Json;
using EasyStock.Api.Mobile.DTOs;
using EasyStock.Api.Mobile.Services;
using EasyStock.Api.Mobile.Services.Linkers;
using EasyStock.Api.Services.Operacao;
using EasyStock.Application.Common;
using EasyStock.Application.DependencyInjection;
using EasyStock.Application.Events.Pedidos;
using EasyStock.Application.Ports.Output;
using EasyStock.Application.Ports.Output.Lookup;
using EasyStock.Application.UseCases.AdicionarItemPedido;
using EasyStock.Application.UseCases.AtualizarStatusPedido;
using EasyStock.Application.UseCases.CancelarPedido;
using EasyStock.Application.UseCases.Caixa;
using EasyStock.Application.UseCases.ObterCaixaDia;
using EasyStock.Application.UseCases.RegistrarEntradaEstoque;
using EasyStock.Domain.Entities;
using EasyStock.Domain.Entities.Mobile;
using EasyStock.Domain.Enums;
using EasyStock.Domain.ValueObjects;
using EasyStock.Infra.Postgre.Data;
using EasyStock.Infra.Postgre.DependencyInjection;
using FluentAssertions;
using FluentAssertions.Execution;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NSubstitute;

namespace EasyStock.Infra.Postgre.IntegrationTests.Workflows;

/// <summary>
/// #1571: o pedido que nasce no PWA vira Pedido do ERP, e aí dois caminhos baixam a mesma venda. O
/// aparelho baixa com o id do pedido de lá no documento; a esteira do ERP (console, KDS), com
/// <c>{pedido}:{item}</c>. Uma idempotência não enxergava a outra: avançar dos dois lados baixava duas
/// vezes, e cancelar de um lado não devolvia a baixa do outro. Contra Postgres real, com o envio
/// (<see cref="SyncMutationDispatcher"/>), o vínculo (<see cref="OrderLinker"/>) e os casos de uso do
/// console resolvidos pelo DI.
/// </summary>
public partial class PedidoDoPwaNoConsoleIntegrationTests(PostgreSqlDatabaseFixture fixture)
    : IClassFixture<PostgreSqlDatabaseFixture>
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private const string PedidoNoAparelho = "o-1";
    private const string Lasanha = "Lasanha";
    private const string Pizza = "Pizza";
    private long _relogioDoAparelho = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    [SkippableFact]
    public async Task ConsoleAvancaPrimeiro_OAparelhoNaoBaixaDeNovo_ECancelarPeloAparelhoDevolveUmaVez()
    {
        var (s, provider) = await ComecarAsync();
        await using var _ = provider;
        await AparelhoManda(provider, s, "aguardando");

        await ConsoleAvanca(provider, s, "preparando");
        await ConsoleAvanca(provider, s, "pronto");
        (await Saldo(s)).Should().Be(8m, "a esteira do ERP baixou as 2 porções");

        // O aparelho não ficou sabendo e o operador dá o pedido como pronto lá também.
        await AparelhoManda(provider, s, "pronto");
        (await Saldo(s)).Should().Be(8m, "a mesma venda não sai duas vezes");
        (await SaidasDeVendaAbertas(s)).Should().Be(1);

        await AparelhoManda(provider, s, "cancelado");
        (await StatusNoErp(s)).Should().Be("cancelado");
        (await Saldo(s)).Should().Be(10m, "o cancelamento do aparelho devolve o que a esteira baixou");

        await AparelhoManda(provider, s, "cancelado");
        (await Saldo(s)).Should().Be(10m, "uma vez só");
    }

    [SkippableFact]
    public async Task EntregueOfflineDepoisDoFechamento_RecebimentoEntraNoDiaDoRegistro()
    {
        // #2030: entregue no aparelho ontem, sem rede, e sincronizado hoje com o caixa de ontem fechado no console.
        // Na hora do aparelho o recebimento cairia no dia fechado: o retrato não o contou e ele não poderia ser desfeito.
        var (s, provider) = await ComecarAsync();
        await using var _ = provider;
        var ontem = DateTime.UtcNow.AddDays(-1);
        _relogioDoAparelho = new DateTimeOffset(ontem).ToUnixTimeMilliseconds();
        await AparelhoManda(provider, s, "pronto");
        await using (var db = fixture.CreateDbContext())
        {
            db.SetMobileTenantContext(s.EmpresaId);
            db.Add(FechamentoCaixa.Criar(s.EmpresaId, HorarioBrasil.DataOperacional(ontem), 0, 0, 0, 0, 0, lojaId: null));
            await db.SaveChangesAsync();
        }
        var antes = DateTime.UtcNow;

        await AparelhoManda(provider, s, "entregue");

        var pedidoId = await PedidoDoErp(s);
        await using var leitura = fixture.CreateDbContext();
        leitura.SetMobileTenantContext(s.EmpresaId);
        var pagoEm = await leitura.Set<PedidoPagamento>().Where(p => p.PedidoId == pedidoId).Select(p => p.PagoEm).SingleAsync();
        pagoEm.Should().BeOnOrAfter(antes);
    }

    [SkippableFact]
    public async Task AparelhoEntregaOPedidoQueNasceuNele_PublicaAEntregaUmaVez()
    {
        // #3075: o espelho grava o status por fora da esteira. Sem o evento, o cliente não recebe o agradecimento
        // nem o pedido de avaliação.
        var (s, provider) = await ComecarAsync();
        await using var _ = provider;
        await AparelhoManda(provider, s, "aguardando");
        await AparelhoManda(provider, s, "pronto");
        var antes = DateTime.UtcNow;

        await AparelhoManda(provider, s, "entregue");
        await AparelhoManda(provider, s, "entregue");

        var pedidoId = await PedidoDoErp(s);
        var entrega = (await MudancasDeStatusPublicadas(s, pedidoId)).Should().ContainSingle("o reenvio do aparelho não avisa de novo").Subject;
        entrega.Should().BeEquivalentTo(new { PedidoId = pedidoId, s.EmpresaId, StatusAntigo = "pronto", StatusNovo = "entregue", Origem = "mobile" });
        entrega.OcorridoEm.Should().BeOnOrAfter(antes, "a avaliação conta 30 min da chegada ao servidor");
    }

    [SkippableFact]
    public async Task AparelhoAvancaSemEntregar_NaoPublicaNada()
    {
        var (s, provider) = await ComecarAsync();
        await using var _ = provider;

        await AparelhoManda(provider, s, "aguardando");
        await AparelhoManda(provider, s, "preparando");
        await AparelhoManda(provider, s, "pronto");

        (await MudancasDeStatusPublicadas(s, await PedidoDoErp(s))).Should().BeEmpty("só a entrega avisa o cliente");
    }

    [SkippableFact]
    public async Task EntregueOfflineHaDias_NaoPublicaAEntrega()
    {
        // Entregue no aparelho sem rede e sincronizado dias depois: o cliente não recebe agradecimento fora de hora.
        var (s, provider) = await ComecarAsync();
        await using var _ = provider;
        _relogioDoAparelho = new DateTimeOffset(DateTime.UtcNow.AddDays(-3)).ToUnixTimeMilliseconds();

        await AparelhoManda(provider, s, "pronto");
        await AparelhoManda(provider, s, "entregue");

        (await StatusNoErp(s)).Should().Be("entregue");
        (await MudancasDeStatusPublicadas(s, await PedidoDoErp(s))).Should().BeEmpty();
    }

    [SkippableFact]
    public async Task PedidoQueChegaJaEntregueHaDias_NaoPublicaAEntrega()
    {
        // Lançado e entregue sem rede: o primeiro envio já traz "entregue" e o vínculo cria o pedido na hora.
        var (s, provider) = await ComecarAsync();
        await using var _ = provider;
        _relogioDoAparelho = new DateTimeOffset(DateTime.UtcNow.AddDays(-3)).ToUnixTimeMilliseconds();

        await AparelhoManda(provider, s, "entregue");

        (await StatusNoErp(s)).Should().Be("entregue");
        (await MudancasDeStatusPublicadas(s, await PedidoDoErp(s))).Should().BeEmpty();
    }

    [SkippableFact]
    public async Task PedidoCanceladoQueOAparelhoMarcaEntregue_NaoPublicaAEntrega()
    {
        // Cancelado não volta: quem cancelou não recebe agradecimento nem pedido de avaliação.
        var (s, provider) = await ComecarAsync();
        await using var _ = provider;

        await AparelhoManda(provider, s, "cancelado");
        await AparelhoManda(provider, s, "entregue");

        (await MudancasDeStatusPublicadas(s, await PedidoDoErp(s))).Should().BeEmpty();
    }

    private async Task<List<PedidoMudouStatusEvent>> MudancasDeStatusPublicadas(Semente s, Guid pedidoId)
    {
        await using var db = fixture.CreateDbContext();
        db.SetMobileTenantContext(s.EmpresaId);
        var payloads = await db.OutboxEventosIntegracao
            .Where(e => e.EmpresaId == s.EmpresaId && e.TipoEvento == "pedido.mudou_status" && e.AggregateId == pedidoId)
            .Select(e => e.PayloadJson).ToListAsync();
        // Mesma leitura dos consumidores do evento: camelCase.
        var camel = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
        return [.. payloads.Select(p => JsonSerializer.Deserialize<PedidoMudouStatusEvent>(p, camel)!)];
    }

    [SkippableFact]
    public async Task AparelhoBaixaPrimeiro_CancelarPeloConsoleDevolveUmaVez()
    {
        var (s, provider) = await ComecarAsync();
        await using var _ = provider;

        await AparelhoManda(provider, s, "pronto");
        (await Saldo(s)).Should().Be(8m, "o aparelho baixou as 2 porções");
        await ConsoleAvanca(provider, s, "entregue");

        await ConsoleCancela(provider, s);
        (await StatusNoErp(s)).Should().Be("cancelado");
        (await Saldo(s)).Should().Be(10m, "o cancelamento do console devolve o que o aparelho baixou");

        // O aparelho, que ainda tinha o pedido como pronto, cancela depois.
        await AparelhoManda(provider, s, "cancelado");
        (await Saldo(s)).Should().Be(10m, "o que já voltou não volta de novo");
    }

    [SkippableFact]
    public async Task AparelhoBaixou_EOStatusNaoChegouAoErp_ConsoleAvancaSemBaixarDeNovo()
    {
        // O envio do aparelho gravou (e baixou), mas o vínculo que leva o status ao ERP não rodou.
        // O console vê o pedido em "aguardando" e o avança: a esteira tem de enxergar a baixa do aparelho.
        var (s, provider) = await ComecarAsync();
        await using var _ = provider;
        await AparelhoManda(provider, s, "aguardando");
        await AparelhoManda(provider, s, "pronto", comVinculo: false);
        ((await Saldo(s)), (await StatusNoErp(s))).Should().Be((8m, "aguardando"));

        await ConsoleAvanca(provider, s, "preparando");
        await ConsoleAvanca(provider, s, "pronto");

        (await Saldo(s)).Should().Be(8m, "as 2 porções já tinham saído pelo aparelho");
    }

    [SkippableFact]
    public async Task AparelhoBaixou_ConsoleAcrescentaItemDoMesmoProduto_SaiSoOItemNovo()
    {
        // Acrescentar item a um pedido pronto baixa "o que falta". Sem enxergar a baixa do aparelho, a
        // esteira dava as 2 porções do pedido por não baixadas e tirava 3 em vez de 1.
        var (s, provider) = await ComecarAsync();
        await using var _ = provider;
        await AparelhoManda(provider, s, "pronto");
        (await Saldo(s)).Should().Be(8m);

        await ConsoleAcrescentaUmaLasanha(provider, s);
        (await Saldo(s)).Should().Be(7m, "só a porção acrescentada sai");

        await ConsoleCancela(provider, s);
        (await Saldo(s)).Should().Be(10m, "o cancelamento devolve a baixa do aparelho e a da esteira");
    }

    [SkippableFact]
    public async Task ConsoleBaixaECancela_OAparelhoRefaz_ItemAcrescentadoDepoisSaiInteiro()
    {
        // O item antigo fica com documento da esteira (estornado). O item novo não pode ser dado por
        // coberto pela baixa que o aparelho refez: o aparelho não sabe dele.
        var (s, provider) = await ComecarAsync();
        await using var _ = provider;
        await AparelhoManda(provider, s, "aguardando");
        await ConsoleAvanca(provider, s, "preparando");
        await ConsoleAvanca(provider, s, "pronto");
        await ConsoleCancela(provider, s);
        (await Saldo(s)).Should().Be(10m);
        await AparelhoManda(provider, s, "pronto");
        ((await Saldo(s)), (await StatusNoErp(s))).Should().Be((8m, "pronto"));

        await ConsoleAcrescentaUmaLasanha(provider, s);

        (await Saldo(s)).Should().Be(7m, "2 do aparelho e 1 do item que o console acrescentou");
    }

    [SkippableFact]
    public async Task AparelhoAtrasadoLevaOStatusDeVolta_CancelarPeloConsoleAindaDevolve()
    {
        // No pedido do aparelho o toque no aparelho manda. Um aparelho atrasado, que ainda via o pedido em
        // "aguardando", toca "preparando" depois de o console ter dado pronto: a baixa fica e o status regride. O
        // cancelamento devolvia pelo status e deixava a baixa para trás. (#3798: o reenvio sem toque não regride.)
        var (s, provider) = await ComecarAsync();
        await using var _ = provider;
        await AparelhoManda(provider, s, "aguardando");
        await ConsoleAvanca(provider, s, "preparando");
        await ConsoleAvanca(provider, s, "pronto");
        await AparelhoManda(provider, s, "preparando");
        ((await Saldo(s)), (await StatusNoErp(s))).Should().Be((8m, "preparando"));

        await ConsoleCancela(provider, s);

        (await Saldo(s)).Should().Be(10m);
    }

    [SkippableFact]
    public async Task ConsoleCancela_OAparelhoQueNaoSabiaEntrega_OPedidoVoltaAValerEBaixaDeNovo()
    {
        var (s, provider) = await ComecarAsync();
        await using var _ = provider;
        await AparelhoManda(provider, s, "pronto");
        await ConsoleCancela(provider, s);
        (await Saldo(s)).Should().Be(10m);

        // No pedido que nasceu no aparelho o aparelho manda: a entrega aconteceu, então o estoque sai.
        await AparelhoManda(provider, s, "entregue");
        (await StatusNoErp(s)).Should().Be("entregue");
        (await Saldo(s)).Should().Be(8m, "a baixa que o cancelamento devolveu é refeita");

        await AparelhoManda(provider, s, "entregue");
        (await Saldo(s)).Should().Be(8m, "o reenvio não baixa de novo");
    }

    [SkippableTheory]
    [InlineData("Erro de lançamento")]
    [InlineData("Pedido cancelado")] // motivo plausível de alguém digitar; não é o da devolução automática
    public async Task EstornoFeitoAMaoNoErp_NaoVoltaComOReenvioDoPedido(string motivoDigitado)
    {
        var (s, provider) = await ComecarAsync();
        await using var _ = provider;
        await AparelhoManda(provider, s, "pronto");
        await EstornarAMaoAsync(provider, s, motivoDigitado);
        (await Saldo(s)).Should().Be(10m);

        await AparelhoManda(provider, s, "entregue");

        (await Saldo(s)).Should().Be(10m, "o que alguém desfez à mão no ERP não é refeito pelo reenvio do pedido");
    }

    private static Task EstornarAMaoAsync(ServiceProvider provider, Semente s, string motivoDigitado) =>
        Escopo(provider, s.EmpresaId, async sp =>
        {
            // Como o estorno manual de saída grava: o motivo digitado vai na descrição e no motivo.
            var db = sp.GetRequiredService<EasyStockDbContext>();
            var agora = DateTime.UtcNow;
            foreach (var saida in await db.Set<MovimentacaoEstoque>()
                         .Where(m => m.Natureza == NaturezaMovimentacaoEstoque.Venda && m.EstornadaEm == null).ToListAsync())
            {
                (await db.Set<ItemEstoque>().SingleAsync(i => i.Id == saida.ItemEstoqueId)).RestaurarSaidaEstornada(saida.Quantidade, agora);
                saida.MarcarComoEstornada(agora);
                db.Add(MovimentacaoEstoque.CriarEstorno(Guid.NewGuid(), saida, agora, motivoDigitado, agora, motivoDigitado));
            }
            await db.SaveChangesAsync();
        });

    [SkippableFact]
    public async Task PedidoComVariosProdutos_CadaItemDoErpFicaComOSeuProduto_EAEsteiraBaixaOProdutoCerto()
    {
        // O vínculo ligava o produto ao item do ERP por posição, na ordem do id do item, que é
        // sorteado: com mais de um produto o par saía trocado e o console baixava o produto errado.
        var (s, provider) = await ComecarAsync();
        await using var _ = provider;
        var pratos = new (string Nome, int Qtd)[] { ("Nhoque", 1), ("Risoto", 3), ("Escondidinho", 4), ("Strogonoff", 5) };
        foreach (var (nome, _) in pratos) await SemearProdutoAsync(provider, s, nome, estoque: 10m);
        var itens = pratos.Select(p => new OrderItemDto(NoAparelho(p.Nome), p.Nome, null, "un", p.Qtd, 30m)).ToList();

        await AparelhoManda(provider, s, "aguardando", itens);
        await using (var db = fixture.CreateDbContext())
        {
            db.SetMobileTenantContext(s.EmpresaId);
            var doErp = await db.Set<PedidoItem>().Where(i => i.Pedido!.MobileOrderId == PedidoNoAparelho)
                .Select(i => new { i.Nome, i.ProdutoId }).ToListAsync();
            doErp.Should().HaveCount(4).And.OnlyContain(i => i.ProdutoId == s.Produtos[i.Nome], "cada item leva o produto do seu prato");
        }

        await ConsoleAvanca(provider, s, "preparando");
        await ConsoleAvanca(provider, s, "pronto");

        foreach (var (nome, qtd) in pratos)
            (await Saldo(s, nome)).Should().Be(10m - qtd, $"{nome} sai na quantidade dele");
    }

    [SkippableTheory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task PedidoSoCopiaCadastroMobileDaPropriaEmpresa(bool clienteDeOutraEmpresa, bool clienteErpDeOutraEmpresa)
    {
        var (s, provider) = await ComecarAsync();
        await using var _ = provider;
        var empresaCliente = clienteDeOutraEmpresa || clienteErpDeOutraEmpresa ? Guid.NewGuid() : s.EmpresaId;
        var cliente = Cliente.Criar(empresaCliente, "Cliente do cadastro");
        await using (var seed = fixture.CreateDbContext())
        {
            if (clienteDeOutraEmpresa || clienteErpDeOutraEmpresa)
                seed.Add(new Empresa { Id = empresaCliente, Nome = "Outra empresa" });
            seed.Add(cliente);
            seed.Add(new Client
            {
                Id = "c-referencia", EmpresaId = clienteDeOutraEmpresa ? empresaCliente : s.EmpresaId, ErpClienteId = cliente.Id,
                Name = cliente.Nome, Apt = "204", Phone = "5511988887777"
            });
            await seed.SaveChangesAsync();
        }
        await Escopo(provider, s.EmpresaId, async sp =>
        {
            var ts = ++_relogioDoAparelho;
            var pedido = new OrderDto(PedidoNoAparelho, "c-referencia", new ClientSnapshotDto("", null),
                [new OrderItemDto(NoAparelho(Lasanha), Lasanha, null, "un", 1, 30m)],
                null, 30m, "aguardando", ts, ts);
            var mutation = new MutationDto($"m-{Guid.NewGuid():N}", "dev-a", "order.upsert",
                JsonSerializer.SerializeToElement(pedido, Json), ts);
            await sp.GetRequiredService<SyncMutationDispatcher>().ApplyMutationAsync(mutation, "dev-a", "Thati", s.EmpresaId, null);
            await sp.GetRequiredService<EasyStockDbContext>().SaveChangesAsync();
            await sp.GetRequiredService<OrderLinker>().ExecuteAsync([PedidoNoAparelho], s.EmpresaId);
        });

        await using var leitura = fixture.CreateDbContext();
        leitura.SetMobileTenantContext(s.EmpresaId);
        var criado = await leitura.Set<Pedido>().SingleAsync(p => p.MobileOrderId == PedidoNoAparelho);
        criado.ClienteNome.Should().Be(clienteDeOutraEmpresa ? "Avulso" : cliente.Nome);
        criado.ClienteTelefone.Should().Be(clienteDeOutraEmpresa ? null : "5511988887777");
        criado.ClienteApt.Should().Be(clienteDeOutraEmpresa ? null : "204");
        criado.ClienteId.Should().Be(clienteDeOutraEmpresa || clienteErpDeOutraEmpresa ? null : cliente.Id);
    }
    [SkippableTheory]
    [InlineData(true, "aguardando", false, false)]
    [InlineData(false, "aguardando", false, false)]
    [InlineData(true, "entregue", false, false)]
    [InlineData(false, "entregue", false, false)]
    [InlineData(false, "entregue", true, false)]
    [InlineData(false, "entregue", true, true)]
    public async Task PedidoNaoVinculaProdutoDeOutraEmpresa(bool produtoMobileDeOutraEmpresa, string status, bool entregarNoSegundoEnvio, bool estoqueLegado)
    {
        var (s, provider) = await ComecarAsync();
        await using var _ = provider;
        var outraEmpresaId = Guid.NewGuid();
        var categoriaId = Guid.NewGuid();
        var outroProdutoId = Guid.NewGuid();
        await using (var seed = fixture.CreateDbContext())
        {
            seed.Add(new Empresa { Id = outraEmpresaId, Nome = "Outra empresa" });
            seed.Add(new Categoria { Id = categoriaId, EmpresaId = outraEmpresaId, Nome = "Outra categoria" });
            var produtoAlheio = new Produto
            {
                Id = outroProdutoId, EmpresaId = outraEmpresaId, CategoriaId = categoriaId,
                Nome = "Produto alheio", Status = StatusProduto.Ativo
            };
            seed.Add(produtoAlheio);
            if (estoqueLegado)
                seed.Add(ItemEstoque.CriarParaEntrada(
                    id: Guid.NewGuid(), empresaId: s.EmpresaId, produto: produtoAlheio, variacao: null,
                    quantidade: Quantidade.From(5m), custoUnitario: Dinheiro.Zero, precoVendaSugerido: null,
                    dataEntrada: DateTime.UtcNow, codigoInterno: "legado-cruzado", codigoLote: null,
                    codigoMarketplace: null, variacaoDescricao: null, cor: null, tamanho: null,
                    descricaoAnuncio: null, dimensoesReais: null, fornecedorNome: null, validade: null,
                    observacoes: "Referencia cruzada legada do bug", criadoEm: DateTime.UtcNow));
            seed.Add(new Product
            {
                Id = "p-outra-empresa", Name = "Produto alheio", Category = "massa",
                EmpresaId = produtoMobileDeOutraEmpresa ? outraEmpresaId : s.EmpresaId,
                ErpProductId = outroProdutoId
            });
            await seed.SaveChangesAsync();
        }
        List<OrderItemDto> itens = [new("p-outra-empresa", "Produto alheio", null, "un", 2, 30m)];
        if (entregarNoSegundoEnvio)
            await AparelhoManda(provider, s, "aguardando", itens);
        await AparelhoManda(provider, s, status, itens);

        await using var leitura = fixture.CreateDbContext();
        leitura.SetMobileTenantContext(s.EmpresaId);
        var criado = await leitura.Set<Pedido>().Include(p => p.Itens)
            .SingleAsync(p => p.MobileOrderId == PedidoNoAparelho);
        criado.Itens.Should().ContainSingle().Which.ProdutoId.Should().BeNull(
            "a ponte do produto no pedido tambem precisa conferir as duas empresas");
        var estoquesAlheios = await leitura.Set<ItemEstoque>().IgnoreQueryFilters()
            .Where(i => i.ProdutoId == outroProdutoId).ToListAsync();
        if (estoqueLegado)
            estoquesAlheios.Should().ContainSingle().Which.QuantidadeAtual.Value.Should().Be(5m,
                "o sincronizador nao pode baixar estoque legado que aponta para produto de outra empresa");
        else estoquesAlheios.Should().BeEmpty(
            "a entrega tambem nao pode criar estoque da empresa A para produto da empresa B");
        (await leitura.Set<ItemVenda>().IgnoreQueryFilters().AnyAsync(i => i.ProdutoId == outroProdutoId)).Should().BeFalse(
            "a venda da entrega nao pode carregar produto de outra empresa");
        (await leitura.Set<MovimentacaoEstoque>().IgnoreQueryFilters().AnyAsync(m => m.ProdutoId == outroProdutoId)).Should().BeFalse();
    }
    [SkippableTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task EntregaDeProdutoProprioOuAvulsoContinuaOperavel(bool produtoVinculado)
    {
        var (s, provider) = await ComecarAsync();
        await using var _ = provider;
        var produtoMobileId = produtoVinculado ? NoAparelho(Lasanha) : "p-avulso";
        await AparelhoManda(provider, s, "entregue",
            [new OrderItemDto(produtoMobileId, Lasanha, null, "un", 2, 30m)]);

        await using var leitura = fixture.CreateDbContext();
        leitura.SetMobileTenantContext(s.EmpresaId);
        var pedido = await leitura.Set<Pedido>().SingleAsync(p => p.MobileOrderId == PedidoNoAparelho);
        pedido.Status.Should().Be("entregue");
        var produtoId = s.Produtos[Lasanha];
        var vendidos = await leitura.Set<ItemVenda>().IgnoreQueryFilters().CountAsync(i => i.ProdutoId == produtoId);
        vendidos.Should().Be(produtoVinculado ? 1 : 0);
        (await Saldo(s)).Should().Be(produtoVinculado ? 8m : 10m);
        if (produtoVinculado)
        {
            // #2083: a Venda do pedido nascido no aparelho continua saindo dos itens do aparelho.
            var vendido = await leitura.Set<ItemVenda>().IgnoreQueryFilters().SingleAsync(i => i.ProdutoId == produtoId);
            vendido.Quantidade.Value.Should().Be(2m);
            vendido.PrecoTotal.Valor.Should().Be(60m);
        }
    }

    [SkippableTheory]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public async Task PedidoEntregueComAvulso_ContaORecebimentoIntegralNoCaixaSemDuplicarNoReenvio(
        bool primeiroVinculado, bool segundoVinculado)
    {
        var (s, provider) = await ComecarAsync();
        await using var _ = provider;
        var itens = new List<OrderItemDto>
        {
            new(primeiroVinculado ? NoAparelho(Lasanha) : "avulso-1",
                primeiroVinculado ? Lasanha : "Avulso 1", null, "un", 1, 30m),
            new(segundoVinculado ? NoAparelho(Lasanha) : "avulso-2",
                segundoVinculado ? Lasanha : "Avulso 2", null, "un", 1, 20m)
        };
        await AparelhoManda(provider, s, "pronto", itens);
        await AparelhoManda(provider, s, "entregue", itens);
        var pedidoId = await PedidoDoErp(s);

        using var assertions = new AssertionScope();
        for (var tentativa = 0; tentativa < 2; tentativa++)
        {
            if (tentativa > 0) await AparelhoManda(provider, s, "entregue", itens);
            await using var leitura = fixture.CreateDbContext();
            leitura.SetMobileTenantContext(s.EmpresaId);
            var pedido = await leitura.Set<Pedido>().Include(p => p.Pagamentos)
                .SingleAsync(p => p.Id == pedidoId);
            pedido.Status.Should().Be("entregue");
            pedido.Total.Valor.Should().Be(50m);
            pedido.Pagamentos.Should().ContainSingle("o reenvio da entrega não pode receber duas vezes");
            pedido.Pagamentos.Sum(p => p.Valor).Should().Be(50m);
            var todosVinculados = primeiroVinculado && segundoVinculado;
            var vendas = await leitura.Set<Venda>().Include(v => v.ItensVenda).ToListAsync();
            vendas.Should().HaveCount(todosVinculados ? 1 : 0,
                "só uma Venda completa pode substituir o recebimento do pedido no Caixa");
            if (todosVinculados)
            {
                pedido.VendaId.Should().NotBeNull();
                vendas.Should().AllSatisfy(v =>
                {
                    v.ValorTotal.Valor.Should().Be(50m);
                    v.ItensVenda.Sum(i => i.PrecoTotal.Valor).Should().Be(50m);
                });
            }
            else pedido.VendaId.Should().BeNull("o pedido avulso ou misto mantém o recebimento integral");
            (await Saldo(s)).Should().Be(10m - (primeiroVinculado ? 1m : 0m) - (segundoVinculado ? 1m : 0m),
                "a parte vinculada baixa estoque uma vez, mesmo sem consolidar Venda parcial");
            var diaDoRecebimento = HorarioBrasil.DataOperacional(pedido.Pagamentos.Single().PagoEm);

            await Escopo(provider, s.EmpresaId, async sp =>
            {
                var caixa = await sp.GetRequiredService<ObterCaixaDiaUseCase>()
                    .ExecuteAsync(new ObterCaixaDiaQuery(s.EmpresaId, diaDoRecebimento));
                caixa.SaldoInicial.Should().Be(0m);
                caixa.TotalVendas.Should().Be(todosVinculados ? 50m : 0m);
                caixa.TotalPagamentosPedidos.Should().Be(todosVinculados ? 0m : 50m,
                    "pedido avulso ou misto entra inteiro pelo recebimento, sem somar uma Venda parcial");
                caixa.SaldoEsperado.Should().Be(50m,
                    "a presença de uma Venda parcial não pode apagar o recebimento do avulso");
                GavetaCaixa.DinheiroNaGaveta(caixa).Should().Be(50m,
                    "a entrega deste aparelho antigo assume dinheiro e recebeu os R$ 50 integrais");
                caixa.LinhasExtras!.Sum(l => l.Valor).Should().Be(50m);
            });
        }
    }
    // #950: pedido misto entregue e recebido ontem (lasanha ligada ao ERP, torta avulsa) não vira Venda. Hoje a torta ganha
    // vínculo e o aparelho reenvia "entregue" sem novo pagamento: a Venda nasce e passa a contar no caixa no lugar do
    // recebimento. Ela levava o instante do reenvio, então o dinheiro de ontem sumia de ontem e aparecia hoje.
    [SkippableFact]
    public async Task PedidoMistoRecebidoOntem_ConsolidadoHoje_RecebimentoFicaNoDiaOriginal()
    {
        var (s, provider) = await ComecarAsync();
        await using var _ = provider;
        var torta = Guid.NewGuid();
        await using (var seed = fixture.CreateDbContext())
        {
            var agora = DateTime.UtcNow;
            seed.Set<Produto>().Add(new Produto
            {
                Id = torta, EmpresaId = s.EmpresaId, CategoriaId = s.CategoriaId, Nome = "Torta", Status = StatusProduto.Ativo,
                CriadoEm = agora, AlteradoEm = agora
            });
            seed.Set<Product>().Add(new Product { Id = "p-torta", Name = "Torta", Category = "doce", EmpresaId = s.EmpresaId });
            await seed.SaveChangesAsync();
        }
        List<OrderItemDto> itens =
        [
            new(NoAparelho(Lasanha), Lasanha, null, "un", 1, 30m),
            new("p-torta", "Torta", null, "un", 1, 20m),
        ];
        await AparelhoManda(provider, s, "entregue", itens, metodo: "dinheiro");

        // O recebimento foi gravado ontem (o vínculo cria o pedido do ERP com a hora do servidor, então o estado de
        // ontem é posto direto): R$ 50 pagos, sem Venda.
        var ontem = DateTime.UtcNow.AddDays(-1);
        await using (var vinculo = fixture.CreateDbContext())
        {
            vinculo.SetMobileTenantContext(s.EmpresaId);
            var doPedido = await vinculo.Set<PedidoPagamento>().IgnoreQueryFilters().SingleAsync();
            doPedido.Valor.Should().Be(50m);
            doPedido.PagoEm = ontem;
            (await vinculo.Set<Venda>().IgnoreQueryFilters().AnyAsync()).Should().BeFalse("a torta ainda não tem vínculo");
            var produtoDoAparelho = await vinculo.Set<Product>().IgnoreQueryFilters().SingleAsync(p => p.Id == "p-torta");
            produtoDoAparelho.ErpProductId = torta;
            await vinculo.SaveChangesAsync();
        }
        _relogioDoAparelho = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        await AparelhoManda(provider, s, "entregue", itens, metodo: "dinheiro");

        var pedidoId = await PedidoDoErp(s);
        await using var leitura = fixture.CreateDbContext();
        leitura.SetMobileTenantContext(s.EmpresaId);
        var pedido = await leitura.Set<Pedido>().Include(p => p.Pagamentos).SingleAsync(p => p.Id == pedidoId);
        var pagoEm = pedido.Pagamentos.Single().PagoEm;
        pedido.VendaId.Should().NotBeNull("com os dois itens ligados o reenvio consolida a Venda");
        var diaDoRecebimento = HorarioBrasil.DataOperacional(pagoEm);
        diaDoRecebimento.Should().Be(HorarioBrasil.DataOperacional(ontem));

        await Escopo(provider, s.EmpresaId, async sp =>
        {
            var caixa = sp.GetRequiredService<ObterCaixaDiaUseCase>();
            var doDia = await caixa.ExecuteAsync(new ObterCaixaDiaQuery(s.EmpresaId, diaDoRecebimento));
            var deHoje = await caixa.ExecuteAsync(new ObterCaixaDiaQuery(s.EmpresaId, HorarioBrasil.DataOperacional(DateTime.UtcNow)));
            using (new AssertionScope())
            {
                (doDia.TotalVendas + doDia.TotalPagamentosPedidos).Should().Be(50m, "o recebimento foi ontem");
                (deHoje.TotalVendas + deHoje.TotalPagamentosPedidos).Should().Be(0m, "hoje não entrou dinheiro");
            }
        });
    }

    // #1630 (item 1): a Venda que o sync do PWA cria leva a forma do pedido, e o caixa do dia põe na gaveta só o
    // dinheiro. Antes a Venda nascia sem forma e a gaveta esperada ficava sem os pedidos pagos em dinheiro.
    [SkippableTheory]
    [InlineData("dinheiro", 60)]
    [InlineData("pix", 0)]
    public async Task PedidoDoPwaEntreguePagoNaForma_VendaLevaAForma_EAGavetaDoDiaSoContaDinheiro(string metodo, int naGaveta)
    {
        var (s, provider) = await ComecarAsync();
        await using var _ = provider;
        await AparelhoManda(provider, s, "pronto", metodo: metodo);
        await AparelhoManda(provider, s, "entregue", metodo: metodo);

        var pedidoId = await PedidoDoErp(s);
        await using var leitura = fixture.CreateDbContext();
        leitura.SetMobileTenantContext(s.EmpresaId);
        var pedido = await leitura.Set<Pedido>().Include(p => p.Pagamentos).SingleAsync(p => p.Id == pedidoId);
        var venda = await leitura.Set<Venda>().SingleAsync();
        pedido.VendaId.Should().Be(venda.Id);
        venda.FormaPagamentoPrincipal.Should().Be(metodo);
        var dia = HorarioBrasil.DataOperacional(pedido.Pagamentos.Single().PagoEm);

        await Escopo(provider, s.EmpresaId, async sp =>
        {
            var caixa = await sp.GetRequiredService<ObterCaixaDiaUseCase>().ExecuteAsync(new ObterCaixaDiaQuery(s.EmpresaId, dia));
            caixa.TotalVendas.Should().Be(60m);
            caixa.TotalPagamentosPedidos.Should().Be(0m, "com a Venda o recebimento do pedido não conta de novo");
            GavetaCaixa.DinheiroNaGaveta(caixa).Should().Be(naGaveta);
        });
    }

    private sealed record Semente(Guid EmpresaId, Guid CategoriaId, Dictionary<string, Guid> Produtos);

    private static string NoAparelho(string prato) => $"p-{prato.ToLowerInvariant()}";

    /// <summary>Empresa com a lasanha (10 em estoque) já ligada ao produto do aparelho.</summary>
    private async Task<(Semente, ServiceProvider)> ComecarAsync(Microsoft.EntityFrameworkCore.Diagnostics.IInterceptor? interceptor = null)
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL unavailable");
        await fixture.ResetDatabaseAsync();
        var s = new Semente(Guid.NewGuid(), Guid.NewGuid(), []);
        var agora = DateTime.UtcNow;
        await using (var seed = fixture.CreateDbContext())
        {
            seed.Set<Empresa>().Add(new Empresa
            {
                Id = s.EmpresaId, Nome = "Empresa PWA", Documento = $"{Random.Shared.Next(100000, 999999)}", CriadoEm = agora, AlteradoEm = agora
            });
            seed.Set<Categoria>().Add(new Categoria { Id = s.CategoriaId, EmpresaId = s.EmpresaId, Nome = "Massas", CriadoEm = agora, AlteradoEm = agora });
            await seed.SaveChangesAsync();
        }
        var provider = BuildProductionProvider(interceptor: interceptor);
        await SemearProdutoAsync(provider, s, Lasanha, estoque: 10m);
        return (s, provider);
    }

    private async Task SemearProdutoAsync(ServiceProvider provider, Semente s, string nome, decimal estoque)
    {
        var id = s.Produtos[nome] = Guid.NewGuid();
        var agora = DateTime.UtcNow;
        await using (var seed = fixture.CreateDbContext())
        {
            seed.Set<Produto>().Add(new Produto
            {
                Id = id, EmpresaId = s.EmpresaId, CategoriaId = s.CategoriaId, Nome = nome, Status = StatusProduto.Ativo,
                CriadoEm = agora, AlteradoEm = agora
            });
            seed.Set<Product>().Add(new Product { Id = NoAparelho(nome), Name = nome, Category = "massa", EmpresaId = s.EmpresaId, ErpProductId = id });
            await seed.SaveChangesAsync();
        }
        if (estoque > 0m)
            await Escopo(provider, s.EmpresaId, sp => sp.GetRequiredService<RegistrarEntradaEstoqueUseCase>().ExecuteAsync(
                new RegistrarEntradaEstoqueCommand(s.EmpresaId, id, null, estoque, 4m, null, DateTime.UtcNow.AddDays(-1),
                    NaturezaMovimentacaoEstoque.Compra, null, null, null, null, null, null, null, null, null, null, null, null, null)));
    }

    /// <summary>
    /// O envio do aparelho como no <c>SyncController</c>: a mutation num SaveChanges só, e depois o
    /// vínculo. Sem <paramref name="itens"/>, o pedido tem 2 lasanhas.
    /// </summary>
    private Task AparelhoManda(ServiceProvider provider, Semente s, string status, List<OrderItemDto>? itens = null, bool comVinculo = true,
        string? metodo = null, string id = PedidoNoAparelho) =>
        Escopo(provider, s.EmpresaId, async sp =>
        {
            var ts = ++_relogioDoAparelho;
            itens ??= [new OrderItemDto(NoAparelho(Lasanha), Lasanha, null, "un", 2, 30m)];
            var pedido = new OrderDto(
                id, null, new ClientSnapshotDto("Ana", null), itens,
                null, itens.Sum(i => i.Qty * i.UnitPrice), status, ts, ts, Metodo: metodo);
            var mutation = new MutationDto($"m-{ts}-{Guid.NewGuid():N}", "dev-a", "order.upsert", JsonSerializer.SerializeToElement(pedido, Json), ts);

            await sp.GetRequiredService<SyncMutationDispatcher>().ApplyMutationAsync(mutation, "dev-a", "Thati", s.EmpresaId, null);
            await sp.GetRequiredService<EasyStockDbContext>().SaveChangesAsync();
            if (comVinculo) await sp.GetRequiredService<OrderLinker>().ExecuteAsync([id], s.EmpresaId);
        });

    private Task ConsoleAvanca(ServiceProvider provider, Semente s, string status) =>
        Escopo(provider, s.EmpresaId, async sp => await sp.GetRequiredService<AtualizarStatusPedidoUseCase>().ExecuteAsync(
            new AtualizarStatusPedidoCommand(s.EmpresaId, await PedidoDoErp(s), status, UsuarioNome: "Bia", NivelSolicitante: NivelAcesso.Gerente)));

    private Task ConsoleCancela(ServiceProvider provider, Semente s) =>
        Escopo(provider, s.EmpresaId, async sp => await sp.GetRequiredService<CancelarPedidoUseCase>().ExecuteAsync(
            new CancelarPedidoCommand(s.EmpresaId, await PedidoDoErp(s), Motivo: "cliente desistiu", NivelSolicitante: NivelAcesso.Gerente)));

    private Task ConsoleAcrescentaUmaLasanha(ServiceProvider provider, Semente s) =>
        Escopo(provider, s.EmpresaId, async sp => await sp.GetRequiredService<AdicionarItemPedidoUseCase>().ExecuteAsync(
            new AdicionarItemPedidoCommand(s.EmpresaId, await PedidoDoErp(s), Lasanha, 1m, 30m, s.Produtos[Lasanha])));

    private async Task<Guid> PedidoDoErp(Semente s)
    {
        await using var db = fixture.CreateDbContext();
        db.SetMobileTenantContext(s.EmpresaId);
        return await db.Set<Pedido>().Where(p => p.MobileOrderId == PedidoNoAparelho).Select(p => p.Id).SingleAsync();
    }

    private async Task<string?> StatusNoErp(Semente s)
    {
        await using var db = fixture.CreateDbContext();
        db.SetMobileTenantContext(s.EmpresaId);
        return await db.Set<Pedido>().Where(p => p.MobileOrderId == PedidoNoAparelho).Select(p => p.Status).SingleAsync();
    }

    private async Task<decimal> Saldo(Semente s, string prato = Lasanha)
    {
        await using var db = fixture.CreateDbContext();
        db.SetMobileTenantContext(s.EmpresaId);
        var produtoId = s.Produtos[prato];
        return (await db.Set<ItemEstoque>().Where(i => i.ProdutoId == produtoId).ToListAsync()).Sum(i => i.QuantidadeAtual.Value);
    }

    private async Task<int> SaidasDeVendaAbertas(Semente s)
    {
        await using var db = fixture.CreateDbContext();
        db.SetMobileTenantContext(s.EmpresaId);
        var produtoId = s.Produtos[Lasanha];
        return await db.Set<MovimentacaoEstoque>().CountAsync(m =>
            m.ProdutoId == produtoId && m.Natureza == NaturezaMovimentacaoEstoque.Venda
            && m.Tipo == TipoMovimentacaoEstoque.Saida && m.EstornadaEm == null);
    }

    private static async Task Escopo(ServiceProvider provider, Guid empresaId, Func<IServiceProvider, Task> acao)
    {
        await using var scope = provider.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<EasyStockDbContext>().SetMobileTenantContext(empresaId);
        await acao(scope.ServiceProvider);
    }

    private ServiceProvider BuildProductionProvider(string? conexao = null, List<string>? avisos = null, Microsoft.EntityFrameworkCore.Diagnostics.IInterceptor? interceptor = null)
    {
        var config = new ConfigurationBuilder().Build();
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(config);
        services.AddLogging();
        if (avisos is not null) services.AddSingleton<ILoggerProvider>(new CapturaDeAvisos(avisos));
        services.AddHttpContextAccessor();
        services.AddSingleton(Substitute.For<ICurrentUserAccessor>());
        services.AddMemoryCache();
        services.AddSingleton(Substitute.For<EasyStock.Application.Ports.Output.ICacheService>());
        services.AddEasyStockPostgreInfrastructure(conexao ?? fixture.ConnectionString, config);
        services.AddEasyStockApplication();
        // Criar pedido registra o endereço de entrega; CEP e geocoding são registrados pela API (#1560).
        services.AddSingleton(Substitute.For<ICepLookupClient>());
        services.AddSingleton(Substitute.For<IGeocodingClient>());
        services.AddSingleton<OperacaoEventBroker>();
        services.AddScoped<MobileSystemUserResolver>();
        services.AddScoped<MobileStockReconciler>();
        services.AddScoped<MobileSaleSyncService>();
        services.AddScoped<LoteMobileEstadoReconciler>();
        services.AddScoped<SyncMutationDispatcher>();
        services.AddScoped<OrderLinker>();
        if (interceptor is not null) services.ConfigureDbContext<EasyStockDbContext>(o => o.AddInterceptors(interceptor));
        return services.BuildServiceProvider();
    }
}
