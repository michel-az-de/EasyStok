using EasyStock.Domain.Entities;
using FluentAssertions;
using Mono.Cecil;
using Mono.Cecil.Cil;

namespace EasyStock.ArchitectureTests;

/// <summary>
/// Guard (#3712, fase 1 do sincronismo unico, ADR-0073): todo tipo do backend que grava <see cref="Pedido"/>
/// esta na lista <see cref="Gravadores"/>, espelhada no inventario
/// docs/plan/sync-unico-3701/inventario-gravacoes-pedido.md. Le o IL (Mono.Cecil), no molde de
/// <see cref="StatusPedidoSoNoDominioIlTests"/>, e sobe de lambda e maquina async ate o tipo escrito no codigo.
///
/// "Gravar Pedido" e o conjunto declarado aqui: setter ou metodo mutador de <see cref="Pedido"/> (fora do proprio
/// Pedido), <c>DbSet&lt;Pedido&gt;</c> / <c>DbContext</c> com Pedido (Add, Update, Remove, Attach), os metodos de
/// escrita dos repositorios de Pedido e <c>ExecuteUpdate</c>/<c>ExecuteDelete</c> sobre as tabelas do pedido.
///
/// A lista so encolhe: tipo novo que grava Pedido falha o teste e tem de usar um dos tipos ja inventariados
/// (ou ser inventariado de proposito, com a fase 2 em mente); tipo que parou de gravar tem de sair da lista.
///
/// Lacunas, todas no inventario: o EasyStock.Worker nao esta no diretorio de saida deste projeto (nao ha
/// ProjectReference para ele) e SQL cru (ExecuteSqlRaw, Dapper, NpgsqlCommand) e texto, nao chamada tipada.
/// </summary>
[Trait("Category", "Architecture")]
public class GravacaoDePedidoInventariadaIlTests
{
    /// <summary>Tipos fora do Domain que gravam Pedido hoje. So encolhe.</summary>
    private static readonly HashSet<string> Gravadores = new(StringComparer.Ordinal)
    {
        // Console e operacao (casos de uso e servicos de pedido)
        "EasyStock.Application.UseCases.CriarPedido.CriarPedidoUseCase",
        "EasyStock.Application.UseCases.AtualizarStatusPedido.AtualizarStatusPedidoUseCase",
        "EasyStock.Application.UseCases.CancelarPedido.CancelarPedidoUseCase",
        "EasyStock.Application.UseCases.AdicionarItemPedido.AdicionarItemPedidoUseCase",
        "EasyStock.Application.UseCases.RemoverItemPedido.RemoverItemPedidoUseCase",
        "EasyStock.Application.UseCases.AlterarAgendamentoPedido.AlterarAgendamentoPedidoUseCase",
        "EasyStock.Application.UseCases.AlterarAgendamentoPedido.TrocarJanelaPedidoUseCase",
        "EasyStock.Application.Services.Pedidos.CalculadoraInicioPrevistoPedido",
        "EasyStock.Application.Services.Pedidos.CanhotoClienteDoApp",
        "EasyStock.Application.UseCases.Atendimento.Entregas.CancelarCorridaDoPedidoUseCase",
        "EasyStock.Application.UseCases.Atendimento.Entregas.ReconciliarCorridaDePedidoCanceladoUseCase",
        "EasyStock.Application.Services.Pedidos.EnderecoEntregaPedido",
        "EasyStock.Application.Services.Pedidos.NumeradorPedidoDoDia",
        "EasyStock.Application.Services.Pedidos.QuitacaoPedido",

        // Cobranca, Pix e Mercado Pago
        "EasyStock.Application.UseCases.RegistrarPagamentoPedido.RegistrarPagamentoPedidoUseCase",
        "EasyStock.Application.UseCases.RemoverPagamentoPedido.RemoverPagamentoPedidoUseCase",
        "EasyStock.Application.UseCases.Pedidos.Cobranca.AtualizarCobrancaPorPagamentoUseCase",
        "EasyStock.Application.UseCases.Pedidos.Cobranca.ConfirmarPagamentoPedidoUseCase",
        "EasyStock.Application.UseCases.Pedidos.Cobranca.DesfazerPagamentoManualUseCase",
        "EasyStock.Application.UseCases.Pedidos.Cobranca.EstornosOnlineService",
        "EasyStock.Application.UseCases.Pedidos.Cobranca.RegistrarEstornoManualUseCase",
        "EasyStock.Application.UseCases.Pedidos.Cobranca.TrocarFormaPagamentoPedidoUseCase",

        // Storefront e checkout do site
        "EasyStock.Application.Services.Storefront.CheckoutCoreService",
        "EasyStock.Application.UseCases.Storefront.Checkout.IniciarCheckoutGuestUseCase",
        "EasyStock.Application.UseCases.Storefront.Aprovacao.AprovarPedidoStorefrontUseCase",
        "EasyStock.Application.UseCases.Storefront.Aprovacao.RecusarPedidoStorefrontUseCase",

        // Atendimento (conversa, comanda e avisos ao cliente)
        "EasyStock.Application.UseCases.Atendimento.CriarPedidoAtendimentoUseCase",
        "EasyStock.Application.UseCases.Atendimento.Comanda.ComandaClienteUseCase",
        "EasyStock.Application.UseCases.Atendimento.Comanda.ConfirmarAlteracaoComandaUseCase",
        "EasyStock.Application.UseCases.Atendimento.Avisos.ConfirmarEncomendaPeloClienteUseCase",
        "EasyStock.Application.UseCases.Atendimento.Avisos.EnviarReciboClienteUseCase",
        "EasyStock.Application.Services.Atendimento.CanhotoPedidoCliente",

        // Entregas
        "EasyStock.Application.UseCases.Atendimento.Entregas.RetornoViagem",
        "EasyStock.Application.UseCases.Atendimento.Entregas.TransicaoPedidoViagem",

        // Mobile
        "EasyStock.Api.Mobile.Services.LegacySnapshotImportService",
        "EasyStock.Api.Mobile.Services.Linkers.OrderLinker",

        // Jobs
        "EasyStock.Infra.Postgre.Hosting.CancelarPedidosAbandonadosBackgroundService",
        "EasyStock.Application.UseCases.Operacao.Atraso.NotificarAtrasoPedidoUseCase",

        // Repositorios (Infra.Postgre)
        "EasyStock.Infra.Postgre.Repositories.PedidoRepository",
        "EasyStock.Infra.Postgre.Repositories.Storefront.PedidoStorefrontRepository",
        "EasyStock.Infra.Postgre.Repositories.Atendimento.OrigemAnuncioRepository",

        // Seeders de demonstracao
        "EasyStock.Api.Data.DemoStore.LogisticaDemoSeeder",
    };

    private static readonly HashSet<string> RepositoriosDePedido = new(StringComparer.Ordinal)
    {
        "EasyStock.Application.Ports.Output.Persistence.IPedidoRepository",
        "EasyStock.Application.Ports.Output.Persistence.Storefront.IPedidoStorefrontRepository",
    };

    private static readonly HashSet<string> EscritaDeRepositorio = new(StringComparer.Ordinal)
    {
        "AddAsync", "UpdateAsync", "AddItemAsync", "AddEventoAsync", "AddPagamentoAsync",
    };

    private static readonly HashSet<string> EscritaDeContexto = new(StringComparer.Ordinal)
    {
        "Add", "AddAsync", "AddRange", "AddRangeAsync", "Update", "UpdateRange",
        "Remove", "RemoveRange", "Attach", "AttachRange",
    };

    private static readonly HashSet<string> EscritaEmMassa = new(StringComparer.Ordinal)
    {
        "ExecuteUpdate", "ExecuteUpdateAsync", "ExecuteDelete", "ExecuteDeleteAsync",
    };

    private static readonly HashSet<string> TabelasDoPedido = new(StringComparer.Ordinal)
    {
        typeof(Pedido).FullName!, typeof(PedidoItem).FullName!, typeof(PedidoPagamento).FullName!,
        typeof(PedidoEvento).FullName!,
    };

    [Fact]
    public void QuemGravaPedido_EstaNaListaInventariada()
    {
        var chamadores = Varrer();

        string.Join(Environment.NewLine, chamadores.Except(Gravadores)).Should().BeEmpty(
            "tipo novo que grava Pedido precisa ser inventariado (docs/plan/sync-unico-3701/inventario-gravacoes-pedido.md) " +
            "e entrar na lista, ou reaproveitar um caminho que ja esta nela (#3712, ADR-0073)");
        string.Join(Environment.NewLine, Gravadores.Except(chamadores)).Should().BeEmpty(
            "a lista so encolhe: remova dela o tipo que deixou de gravar Pedido, e do inventario tambem");
    }

    private static SortedSet<string> Varrer()
    {
        var pedido = typeof(Pedido);
        var mutadores = pedido.GetMethods(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance
                | System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.DeclaredOnly)
            .Where(m => m is { IsSpecialName: false, ReturnType: var r } && !m.Name.StartsWith("Get", StringComparison.Ordinal)
                && !m.Name.StartsWith("EstaAtrasado", StringComparison.Ordinal)
                && !m.Name.StartsWith("Tem", StringComparison.Ordinal) && !m.Name.StartsWith("Eh", StringComparison.Ordinal)
                && !m.Name.StartsWith("Total", StringComparison.Ordinal) && !m.Name.StartsWith("Desconto", StringComparison.Ordinal)
                && r != null)
            .Select(m => m.Name)
            .ToHashSet(StringComparer.Ordinal);
        var setters = pedido.GetProperties().Where(p => p.SetMethod is { IsPublic: true } && p.DeclaringType == pedido)
            .Select(p => p.SetMethod!.Name).ToHashSet(StringComparer.Ordinal);
        var alvoPedido = pedido.FullName!;

        var dominio = pedido.Assembly.GetName().Name!;
        var assemblies = Directory.GetFiles(AppContext.BaseDirectory, "EasyStock.*.dll")
            .Where(p => !Path.GetFileNameWithoutExtension(p).Contains("Tests", StringComparison.Ordinal))
            .ToList();
        assemblies.Should().Contain(p => p.EndsWith("EasyStock.Api.dll", StringComparison.Ordinal)
            && assemblies.Any(a => a.EndsWith("EasyStock.Application.dll", StringComparison.Ordinal)),
            "a varredura precisa enxergar ao menos Api e Application no diretorio de saida");

        var chamadores = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var caminho in assemblies)
        {
            var ehDominio = Path.GetFileNameWithoutExtension(caminho).Equals(dominio, StringComparison.Ordinal);
            using var modulo = ModuleDefinition.ReadModule(caminho);
            foreach (var tipo in modulo.GetTypes())
            {
                var origem = TipoDeOrigem(tipo);
                if (ehDominio && origem == alvoPedido) continue;
                foreach (var metodo in tipo.Methods.Where(m => m.HasBody))
                foreach (var instr in metodo.Body.Instructions)
                {
                    if (instr.OpCode != OpCodes.Call && instr.OpCode != OpCodes.Callvirt && instr.OpCode != OpCodes.Newobj) continue;
                    if (instr.Operand is not MethodReference mr) continue;
                    if (GravaPedido(mr, alvoPedido, mutadores, setters)) chamadores.Add(origem);
                }
            }
        }
        return chamadores;
    }

    private static bool GravaPedido(MethodReference mr, string alvoPedido, HashSet<string> mutadores, HashSet<string> setters)
    {
        var dono = mr.DeclaringType;
        if (dono.FullName == alvoPedido) return mutadores.Contains(mr.Name) || setters.Contains(mr.Name);
        if (RepositoriosDePedido.Contains(dono.FullName)) return EscritaDeRepositorio.Contains(mr.Name);
        if (EscritaEmMassa.Contains(mr.Name) && mr is GenericInstanceMethod gm)
            return gm.GenericArguments.Any(a => TabelasDoPedido.Contains(a.FullName));
        if (!EscritaDeContexto.Contains(mr.Name)) return false;
        if (dono is GenericInstanceType gt && gt.ElementType.Name.StartsWith("DbSet", StringComparison.Ordinal))
            return gt.GenericArguments.Any(a => TabelasDoPedido.Contains(a.FullName));
        return mr is GenericInstanceMethod gi && dono.Name.StartsWith("DbContext", StringComparison.Ordinal)
            && gi.GenericArguments.Any(a => TabelasDoPedido.Contains(a.FullName));
    }

    /// <summary>Sobe de lambdas e maquinas de estado async ate o tipo escrito no codigo.</summary>
    private static string TipoDeOrigem(TypeDefinition tipo)
    {
        var atual = tipo;
        while (atual.IsNested && atual.Name.StartsWith('<')) atual = atual.DeclaringType;
        return atual.FullName.Replace('/', '+');
    }
}
