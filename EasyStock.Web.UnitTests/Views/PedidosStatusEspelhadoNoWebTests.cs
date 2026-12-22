using System.Text.RegularExpressions;
using EasyStock.Domain.Sales;
using FluentAssertions;

namespace EasyStock.Web.UnitTests.Views;

// #3962: o Web espelha o vocabulario de status do dominio em tres lugares que nao compilam contra ele (Detail.cshtml,
// pedidos-cockpit.js e a lista de filtro do PedidosController). Quem cria um StatusPedido e esquece de um deles deixa o
// pedido com o botao "Registrar pagamento" ou sem filtro. Estes testes leem o fonte real e travam o drift.
public class PedidosStatusEspelhadoNoWebTests
{
    public static IEnumerable<object[]> TodosOsStatus() =>
        Enum.GetValues<StatusPedido>().Select(s => new object[] { StatusPedidoMapper.Format(s) });

    public static IEnumerable<object[]> PreOperacionais() =>
        PedidoStateMachine.PreOperacionais.Select(s => new object[] { StatusPedidoMapper.Format(s) });

    private static string Ler(params string[] caminho)
    {
        var relativo = Path.Combine(caminho);
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, relativo)))
            dir = dir.Parent;
        dir.Should().NotBeNull($"{relativo} precisa existir na arvore do repositorio");
        return File.ReadAllText(Path.Combine(dir!.FullName, relativo));
    }

    private static string Trecho(string fonte, string padrao)
    {
        var m = Regex.Match(fonte, padrao, RegexOptions.Singleline);
        m.Success.Should().BeTrue($"o trecho /{padrao}/ precisa existir no fonte");
        return m.Value;
    }

    [Theory]
    [MemberData(nameof(PreOperacionais))]
    public void Detail_nao_oferece_pagamento_manual_a_status_pre_operacional(string status)
    {
        var linha = Trecho(Ler("EasyStock.Web", "Views", "Pedidos", "Detail.cshtml"), @"var preOperacional = [^;]+;");

        linha.Should().Contain($"\"{status}\"");
    }

    [Theory]
    [MemberData(nameof(PreOperacionais))]
    public void Cockpit_suprime_o_receber_do_status_pre_operacional(string status)
    {
        var lista = Trecho(Ler("EasyStock.Web", "wwwroot", "js", "pedidos-cockpit.js"), @"var PRE_OPERACIONAL = \[[^\]]*\]");

        lista.Should().Contain($"'{status}'");
    }

    [Theory]
    [MemberData(nameof(TodosOsStatus))]
    public void Cockpit_rotula_todo_status(string status)
    {
        var rotulos = Trecho(Ler("EasyStock.Web", "wwwroot", "js", "pedidos-cockpit.js"), @"var STATUS_LABEL = \{.*?\};");

        rotulos.Should().Contain($"{status}:");
    }

    [Theory]
    [MemberData(nameof(TodosOsStatus))]
    public void Filtro_do_PedidosController_aceita_todo_status(string status)
    {
        var lista = Trecho(Ler("EasyStock.Web", "Controllers", "PedidosController.cs"), @"var statusesValidos = new\[\].*?\};");

        lista.Should().Contain($"\"{status}\"");
    }
}
