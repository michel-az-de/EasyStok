using EasyStock.Domain.Entities;
using EasyStock.Domain.Enums;
using EasyStock.Domain.Exceptions;
using EasyStock.Domain.ValueObjects;
using FluentAssertions;

namespace EasyStock.Domain.Tests.Entities;

public class ItemEstoqueTests
{
    [Fact]
    public void Deve_criar_item_para_entrada_com_chave_pesquisa_e_status_ativo()
    {
        var produto = new Produto
        {
            Id = Guid.NewGuid(),
            Nome = "Galaxy Buds FE",
            SkuBase = CodigoSku.From("BUDS-FE"),
            PrecoReferencia = Dinheiro.FromDecimal(399.90m)
        };

        var variacao = new ProdutoVariacao
        {
            Id = Guid.NewGuid(),
            Nome = "Grafite",
            Cor = "Grafite",
            Tamanho = "Unico",
            Sku = CodigoSku.From("CAP3426")
        };

        var item = ItemEstoque.CriarParaEntrada(
            Guid.NewGuid(),
            Guid.NewGuid(),
            produto,
            variacao,
            Quantidade.From(10),
            Dinheiro.FromDecimal(250m),
            null,
            new DateTime(2026, 4, 3, 0, 0, 0, DateTimeKind.Utc),
            "CAP3426",
            null,
            "ML-1",
            null,
            null,
            null,
            "Descricao",
            null,
            "Fornecedor",
            null,
            null,
            DateTime.UtcNow);

        item.Status.Should().Be(StatusItemEstoque.Ok);
        item.QuantidadeInicial.Value.Should().Be(10);
        item.ChavePesquisa.Should().Contain("CAP3426");
        item.ChavePesquisa.Should().Contain("Galaxy Buds FE");
    }

    [Fact]
    public void Deve_repor_item_sem_desbloquear_status_bloqueado()
    {
        var item = CriarItem(status: StatusItemEstoque.Bloqueado);

        item.RegistrarReposicao(
            Quantidade.From(5),
            new DateTime(2026, 4, 3, 0, 0, 0, DateTimeKind.Utc),
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            DateTime.UtcNow);

        item.Status.Should().Be(StatusItemEstoque.Bloqueado);
        item.QuantidadeAtual.Value.Should().Be(15);
    }

    [Fact]
    public void Reposicao_com_validade_mais_longa_mantem_a_validade_mais_curta_do_lote()
    {
        // #2575: as unidades antigas do lote vencem antes; trocar pela validade nova escondia o vencimento.
        var atual = Validade.From(new DateTime(2026, 11, 20, 0, 0, 0, DateTimeKind.Utc));
        var item = CriarItem(status: StatusItemEstoque.Ok, validade: atual);

        item.RegistrarReposicao(Quantidade.From(5), new DateTime(2026, 11, 14, 0, 0, 0, DateTimeKind.Utc),
            null, null, null, null, null,
            Validade.From(new DateTime(2026, 11, 30, 0, 0, 0, DateTimeKind.Utc)),
            null, null, DateTime.UtcNow);

        item.ValidadeEm!.DataValidade.Should().Be(atual.DataValidade);
    }

    [Fact]
    public void Reposicao_com_validade_mais_curta_adota_a_nova_validade()
    {
        var item = CriarItem(status: StatusItemEstoque.Ok,
            validade: Validade.From(new DateTime(2026, 11, 30, 0, 0, 0, DateTimeKind.Utc)));
        var nova = Validade.From(new DateTime(2026, 11, 20, 0, 0, 0, DateTimeKind.Utc));

        item.RegistrarReposicao(Quantidade.From(5), new DateTime(2026, 11, 14, 0, 0, 0, DateTimeKind.Utc),
            null, null, null, null, null, nova, null, null, DateTime.UtcNow);

        item.ValidadeEm!.DataValidade.Should().Be(nova.DataValidade);
    }

    [Fact]
    public void Deve_registrar_saida_e_marcar_esgotado_quando_zerar()
    {
        var item = CriarItem(status: StatusItemEstoque.Ok, quantidadeAtual: 3);

        item.RegistrarSaida(Quantidade.From(3), new DateTime(2026, 4, 3, 0, 0, 0, DateTimeKind.Utc), DateTime.UtcNow);

        item.QuantidadeAtual.Value.Should().Be(0);
        item.Status.Should().Be(StatusItemEstoque.Esgotado);
    }

    [Fact]
    public void Nao_deve_permitir_saida_de_item_bloqueado()
    {
        var item = CriarItem(status: StatusItemEstoque.Bloqueado);

        Action act = () => item.RegistrarSaida(Quantidade.From(1), new DateTime(2026, 4, 3, 0, 0, 0, DateTimeKind.Utc), DateTime.UtcNow);

        act.Should().Throw<ItemEstoqueBloqueadoException>();
    }

    [Fact]
    public void Saida_com_descoberto_dentro_do_saldo_abate_normalmente_sem_gerar_descoberto()
    {
        var item = CriarItem(status: StatusItemEstoque.Ok, quantidadeAtual: 10);

        item.RegistrarSaidaPermitindoDescoberto(Quantidade.From(3), new DateTime(2026, 4, 3, 0, 0, 0, DateTimeKind.Utc), DateTime.UtcNow);

        item.QuantidadeAtual.Value.Should().Be(7);
        item.QuantidadeDescoberta.Value.Should().Be(0);
    }

    [Fact]
    public void Saida_acima_do_saldo_zera_e_registra_descoberto_sem_fabricar_estoque()
    {
        var item = CriarItem(status: StatusItemEstoque.Ok, quantidadeAtual: 3);

        item.RegistrarSaidaPermitindoDescoberto(Quantidade.From(999), new DateTime(2026, 4, 3, 0, 0, 0, DateTimeKind.Utc), DateTime.UtcNow);

        item.QuantidadeAtual.Value.Should().Be(0);
        item.QuantidadeDescoberta.Value.Should().Be(996);
        item.Status.Should().Be(StatusItemEstoque.Esgotado);
    }

    [Fact]
    public void Estorno_de_saida_com_descoberto_abate_o_descoberto_antes_de_voltar_ao_saldo()
    {
        var item = CriarItem(status: StatusItemEstoque.Ok, quantidadeAtual: 2);
        item.RegistrarSaidaPermitindoDescoberto(Quantidade.From(5), new DateTime(2026, 4, 3, 0, 0, 0, DateTimeKind.Utc), DateTime.UtcNow);

        item.RestaurarSaidaEstornada(Quantidade.From(5), DateTime.UtcNow);

        item.QuantidadeAtual.Value.Should().Be(2);      // so o que existia de fato
        item.QuantidadeDescoberta.Value.Should().Be(0);
    }

    [Theory]
    [InlineData(10, 3, 7, 0)]   // repoe mais que a divida: so o excedente vira saldo
    [InlineData(2, 3, 0, 1)]    // repoe menos que a divida: abate parte, saldo segue zero
    [InlineData(3, 3, 0, 0)]    // repoe exatamente a divida: zera o descoberto, saldo segue zero
    public void Reposicao_com_descoberto_abate_a_divida_antes_de_somar_ao_saldo(
        int reposto, int descoberto, int saldoEsperado, int descobertoEsperado)
    {
        var item = CriarItem(status: StatusItemEstoque.Ok, quantidadeAtual: 0);
        item.RegistrarSaidaPermitindoDescoberto(Quantidade.From(descoberto), new DateTime(2026, 4, 3, 0, 0, 0, DateTimeKind.Utc), DateTime.UtcNow);

        item.RegistrarReposicao(Quantidade.From(reposto), new DateTime(2026, 4, 4, 0, 0, 0, DateTimeKind.Utc),
            null, null, null, null, null, null, null, null, DateTime.UtcNow);

        item.QuantidadeAtual.Value.Should().Be(saldoEsperado);
        item.QuantidadeDescoberta.Value.Should().Be(descobertoEsperado);
    }

    [Fact]
    public void Saidas_sucessivas_com_descoberto_acumulam_a_falta()
    {
        var item = CriarItem(status: StatusItemEstoque.Ok, quantidadeAtual: 2);

        item.RegistrarSaidaPermitindoDescoberto(Quantidade.From(5), new DateTime(2026, 4, 3, 0, 0, 0, DateTimeKind.Utc), DateTime.UtcNow);
        item.RegistrarSaidaPermitindoDescoberto(Quantidade.From(4), new DateTime(2026, 4, 4, 0, 0, 0, DateTimeKind.Utc), DateTime.UtcNow);

        item.QuantidadeAtual.Value.Should().Be(0);
        item.QuantidadeDescoberta.Value.Should().Be(7); // (5-2) + 4
    }

    [Fact]
    public void Saida_com_descoberto_de_item_bloqueado_continua_barrada()
    {
        var item = CriarItem(status: StatusItemEstoque.Bloqueado, quantidadeAtual: 1);

        Action act = () => item.RegistrarSaidaPermitindoDescoberto(Quantidade.From(10), new DateTime(2026, 4, 3, 0, 0, 0, DateTimeKind.Utc), DateTime.UtcNow);

        act.Should().Throw<ItemEstoqueBloqueadoException>();
    }

    [Fact]
    public void Deve_marcar_vencido_ao_recalcular_status()
    {
        var item = CriarItem(status: StatusItemEstoque.Ok, validade: Validade.From(new DateTime(2026, 4, 1)));

        item.RecalcularIndicadores(new DateTime(2026, 4, 3, 0, 0, 0, DateTimeKind.Utc));

        item.Status.Should().Be(StatusItemEstoque.Vencido);
    }

    [Fact]
    public void Nao_deve_permitir_saida_de_lote_vencido_por_padrao()
    {
        // #983 (regressao): lote vencido continua bloqueado quando permitirVencido
        // nao e informado (default false) — nao e uma regressao de seguranca introduzir
        // o novo parametro, o guard segue valendo pra Venda e demais naturezas comuns.
        var item = CriarItem(status: StatusItemEstoque.Ok, validade: Validade.From(new DateTime(2026, 4, 1)));

        Action act = () => item.RegistrarSaida(Quantidade.From(1), new DateTime(2026, 4, 3, 0, 0, 0, DateTimeKind.Utc), DateTime.UtcNow);

        act.Should().Throw<ItemEstoqueVencidoException>();
    }

    [Fact]
    public void Deve_permitir_saida_de_lote_vencido_quando_permitirVencido_true()
    {
        // #983 (D2): naturezas de baixa/descarte (ex.: Perda) furam o guard de vencido.
        var item = CriarItem(status: StatusItemEstoque.Ok, quantidadeAtual: 5, validade: Validade.From(new DateTime(2026, 4, 1)));

        item.RegistrarSaida(Quantidade.From(5), new DateTime(2026, 4, 3, 0, 0, 0, DateTimeKind.Utc), DateTime.UtcNow, permitirVencido: true);

        item.QuantidadeAtual.Value.Should().Be(0);
    }

    [Fact]
    public void Saida_de_lote_bloqueado_continua_barrada_mesmo_com_permitirVencido_true()
    {
        // permitirVencido fura APENAS o guard de vencido — Bloqueado segue absoluto.
        var item = CriarItem(status: StatusItemEstoque.Bloqueado, validade: Validade.From(new DateTime(2026, 4, 1)));

        Action act = () => item.RegistrarSaida(Quantidade.From(1), new DateTime(2026, 4, 3, 0, 0, 0, DateTimeKind.Utc), DateTime.UtcNow, permitirVencido: true);

        act.Should().Throw<ItemEstoqueBloqueadoException>();
    }

    [Fact]
    public void Saida_nao_vence_3h_cedo_no_fim_do_dia_BRT()
    {
        // #983: lote com ValidadeEm=14/06 ainda e vendavel as 22h BRT do proprio dia 14
        // (= 2026-06-15T01:00:00Z). Com UtcNow.Date cru isso venceria 3h cedo (espelha
        // FaturaTests.MarcarVencidaSeAplicavel_nao_vence_3h_cedo_no_fim_do_dia_BRT).
        var item = CriarItem(status: StatusItemEstoque.Ok, quantidadeAtual: 5, validade: Validade.From(new DateTime(2026, 6, 14)));

        item.RegistrarSaida(Quantidade.From(1), new DateTime(2026, 6, 15, 1, 0, 0, DateTimeKind.Utc), DateTime.UtcNow);

        item.QuantidadeAtual.Value.Should().Be(4);
    }

    [Fact]
    public void RecalcularIndicadores_MovimentoEReferenciaNoMesmoDiaEmBrasilia_NaoContaDiaParado()
    {
        // #2401: 20:00 BRT (23:00 UTC do dia 10) e 22:00 BRT (01:00 UTC do dia 11) são o mesmo dia operacional;
        // o .Date em UTC contava 1 dia parado.
        var item = CriarItem(StatusItemEstoque.Ok);
        item.UltimaMovimentacaoEm = new DateTime(2026, 4, 10, 23, 0, 0, DateTimeKind.Utc);

        item.RecalcularIndicadores(new DateTime(2026, 4, 11, 1, 0, 0, DateTimeKind.Utc));

        item.DiasSemMovimentacao.Should().Be(0);
    }

    private static ItemEstoque CriarItem(StatusItemEstoque status, int quantidadeAtual = 10, Validade? validade = null) =>
        new()
        {
            Id = Guid.NewGuid(),
            EmpresaId = Guid.NewGuid(),
            ProdutoId = Guid.NewGuid(),
            QuantidadeInicial = Quantidade.From(quantidadeAtual),
            QuantidadeAtual = Quantidade.From(quantidadeAtual),
            CustoUnitario = Dinheiro.FromDecimal(100m),
            Status = status,
            EntradaEm = new DateTime(2026, 4, 1, 0, 0, 0, DateTimeKind.Utc),
            ValidadeEm = validade,
            CriadoEm = DateTime.UtcNow,
            AlteradoEm = DateTime.UtcNow
        };
}
