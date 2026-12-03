using System.Text.Json;
using System.Text.Json.Serialization;
using System.Security.Cryptography;
using System.Text;
using EasyStock.Application.Ports.Output.Atendimento;
using EasyStock.Application.Ports.Output.Pagamentos;
using EasyStock.Application.Ports.Output.Persistence.Atendimento;
using EasyStock.Application.Ports.Output.Persistence.Pagamentos;
using EasyStock.Application.Ports.Output.Persistence.Storefront;
using EasyStock.Application.Services.Atendimento;
using EasyStock.Application.Services.Pedidos;
using EasyStock.Application.Services.Storefront;
using EasyStock.Application.UseCases.Pedidos.Cobranca;
using EasyStock.Application.UseCases.Atendimento.ChatSite;
using EasyStock.Application.UseCases.Atendimento.ClienteDaConversa;
using EasyStock.Domain.Entities.Atendimento;
using EasyStock.Domain.Entities.Pagamentos;
using EasyStock.Domain.Entities.Storefront;
using EasyStock.Domain.Enums.Atendimento;
using EasyStock.Domain.Enums.Pagamentos;
using EasyStock.Domain.Exceptions.Storefront;
using EasyStock.Domain.Sales;
using PedidoEntity = EasyStock.Domain.Entities.Pedido;
using StorefrontEntity = EasyStock.Domain.Entities.Storefront.Storefront;

namespace EasyStock.Application.UseCases.Atendimento.Comanda;

public sealed record RascunhoComandaCliente(IReadOnlyList<ItemPedidoCheckout> Itens, string? Observacoes = null,
    Guid? JanelaId = null, DateOnly? DataEntrega = null, EnderecoCheckout? Endereco = null,
    string Acerto = "estorno", string? CodigoCupom = null, Guid? PedidoId = null, DateTime? PedidoAtualizadoEm = null,
    string? PedidoResumoHash = null, string? Nome = null, string? Telefone = null,
    Guid? JanelaDoPedidoId = null, DateOnly? DataDoPedido = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<PrecoVistoComanda>? PrecosVistos = null)
{
    /// <summary>
    /// E10: o cliente escolheu outra janela ou data no link de ajuste. Compara com a do pedido quando o rascunho foi
    /// salvo (<see cref="JanelaDoPedidoId"/>, <see cref="DataDoPedido"/>): reagendar pela Ficha depois disso não
    /// conta como pedido do cliente. Rascunho sem essa marca compara com a vaga atual.
    /// </summary>
    public (Guid JanelaId, DateOnly Data)? DataPedidaPeloCliente(Guid? janelaAtualId, DateOnly? dataAtual) =>
        JanelaId is { } janela && DataEntrega is { } dia
        && (DataDoPedido is not null ? (janela, dia) != (JanelaDoPedidoId, DataDoPedido) : (janela, dia) != (janelaAtualId, dataAtual))
            ? (janela, dia) : null;
}
public sealed record ItemSelecionadoComanda(Guid CardapioItemId, Guid? VariacaoId, string Nome, int Qtd, decimal Preco, string? Observacao);
public sealed record CupomAplicadoComandaCliente(Guid UsoId, string Codigo, decimal Valor, decimal SaldoCupom);
/// <param name="EmCobranca">Resultado provisório (#1961): o pedido foi gravado e a cobrança ainda está saindo, fora do lock.</param>
public sealed record EnvioComandaCliente(Guid PedidoId, string Situacao, decimal Total, decimal Saldo, string? LinkPagamento = null,
    string? CodigoCupom = null, CupomAplicadoComandaCliente? CupomAplicado = null, bool EmCobranca = false);
public sealed record CupomComandaCliente(string Codigo, decimal Saldo, decimal? ValorEmitido = null, DateTime? CriadoEm = null);
public sealed record DevolucaoComandaCliente(Guid OperacaoId, decimal Valor, string Situacao, string? Meio, string Provedor,
    DateTime CriadoEm, DateTime? ConfirmadoEm, string? Referencia);
public sealed record AcertoComandaCliente(string Tipo, decimal Valor, string Situacao, IReadOnlyList<DevolucaoComandaCliente> Devolucoes,
    string? CodigoCupom = null, DateTime? ConfirmadoEm = null, decimal? SaldoCupom = null);
/// <param name="PedidoEncerrado">Status do pedido que o link usado registrou quando ele já foi encerrado (<c>cancelado</c>,
/// <c>entregue</c>); aí <c>Pedido</c> e <c>Financeiro</c> vêm nulos e o envio sem saldo nem link (#1686-2).</param>
public sealed record ComandaClienteResult(Guid LinkId, string Nome, DateOnly Dia, DateTime ExpiraEm, int Revisao, bool PodeEditar,
    RascunhoComandaCliente Rascunho, IReadOnlyList<ItemSelecionadoComanda> Selecao, PedidoConversaResult? Pedido,
    EnvioComandaCliente? Envio, IReadOnlyList<CupomComandaCliente> Cupons, decimal? TotalPrevisto = null,
    long NumeroComanda = 0, Guid ConversaId = default, SaldoFinanceiroComanda? Financeiro = null, AcertoComandaCliente? Acerto = null,
    bool PrecisaCadastro = false, bool EntregaACombinar = false, decimal? FreteCombinado = null,
    bool AjudaSolicitada = false, DateTime? AjudaSolicitadaEm = null, string? PedidoEncerrado = null, bool ChatSite = false);
public sealed record FreteCombinadoComanda(Guid LinkId, int Revisao, decimal Valor);
public sealed record EntregaACombinarComanda(Guid LinkId, int Revisao);
public sealed class ComandaClienteConflitoException(string mensagem) : Exception(mensagem);

public sealed class ComandaClienteUseCase(ILinkCardapioConversaRepository links, IConversaRepository conversas,
    IClienteRepository clientes, IPedidoRepository pedidos, IStorefrontRepository vitrines, ICardapioItemRepository pratos, CheckoutCoreService checkout,
    CriarPedidoPeloCardapioConversaUseCase criarPedido, ObterPedidoConversaUseCase obterPedido, SaldoFinanceiroPedido saldoFinanceiro,
    ICreditoClienteComandaRepository creditos, GerarCobrancaPedidoUseCase cobrar, IUnitOfWork uow,
    ITenantContextAccessor tenant, IOperacaoEventPublisher eventos, TimeProvider relogio,
    CalculadoraInicioPrevistoPedido inicioPrevisto, QuitacaoPedido quitacao, LinkCardapioConversaService gerarLink,
    IEstornoOnlineRepository estornos, AvisoStatusPedidoCliente avisoCliente, CadastrarClienteDaConversaUseCase cadastrarCliente,
    TrocarFormaPagamentoPedidoUseCase trocarForma, AvisoCobrancaConversa avisoCanal, ICobrancaPedidoRepository cobrancasPedido,
    ILogger<ComandaClienteUseCase> logger, ExpiracaoPreferenciaMercadoPago expiracao)
{
    private const string RevisaoEntregaACombinar = "comandaEntregaACombinarRevisao";
    private const string FreteCombinadoChave = "comandaFreteCombinado";
    private const string AjudaSolicitadaChave = Conversa.ChaveAjudaComandaSolicitadaEm;
    public const string Evento = "conversa.comanda_atualizada";
    public const string PrefixoAvisoChatSite = CanalChatSite.PrefixoIdExterno + "comanda:";
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    public static T? Ler<T>(string? json) => json is null ? default : JsonSerializer.Deserialize<T>(json, Json);
    public static bool PodeAlterar(PedidoEntity p) => p.StatusEnum is StatusPedido.AguardandoPagamento or StatusPedido.Aguardando
        or StatusPedido.AguardandoAprovacaoBaba or StatusPedido.AprovadoBaba or StatusPedido.Preparando or StatusPedido.Pronto;

    public async Task<LinkCardapioConversa> AcessoAsync(string token, CancellationToken ct) =>
        await AcessoAsync(token, new LeituraComanda(), ct);

    private async Task<LinkCardapioConversa> AcessoAsync(string token, LeituraComanda leitura, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(token) || token.Length > 512) throw new LinkCardapioConversaIndisponivelException();
        var link = await links.ObterPorTokenHashAsync(AcessoChatSite.HashDoToken(token.Trim()), ct);
        if (link is null || relogio.GetUtcNow().UtcDateTime >= link.ExpiraEm) throw new LinkCardapioConversaIndisponivelException();
        tenant.SetCurrentTenant(link.EmpresaId);
        var conversa = await ConversaAsync(link.EmpresaId, link.ConversaId, leitura, ct);
        if (conversa is null || !conversa.EstaAberta) throw new LinkCardapioConversaIndisponivelException();
        return link;
    }

    public async Task<ComandaClienteResult> ObterAsync(string token, CancellationToken ct)
    {
        var leitura = new LeituraComanda();
        var link = await AcessoAsync(token, leitura, ct);
        return await EstadoAsync(link, leitura, ct);
    }

    /// <summary>
    /// Comandas da conversa para o console (#1725-7): os links do dia dividem a conversa, o cliente, o pedido, o
    /// cardápio e os cupons, lidos uma vez para a lista inteira. Nulo quando a conversa não existe.
    /// </summary>
    public async Task<IReadOnlyList<ComandaClienteResult>?> ListarDoAtendimentoAsync(Guid empresaId, Guid conversaId, CancellationToken ct)
    {
        var leitura = new LeituraComanda();
        if (await ConversaAsync(empresaId, conversaId, leitura, ct) is null) return null;
        var agora = relogio.GetUtcNow().UtcDateTime;
        var resultado = new List<ComandaClienteResult>();
        foreach (var link in (await links.ListarDaConversaAsync(empresaId, conversaId, agora.AddDays(-1), ct))
            .Where(l => l.Revisao > 0 || l.EstaValido(agora)))
            resultado.Add(await EstadoAsync(link, leitura, ct));
        return resultado;
    }

    public async Task<LinkCardapioConversaGerado> NovaEdicaoAsync(string token, CancellationToken ct)
    {
        var acesso = await AcessoAsync(token, ct);
        var novo = await uow.ExecuteInTransactionSemRetryAsync(async t =>
        {
            await conversas.TravarParaPedidoAsync(acesso.EmpresaId, acesso.ConversaId, t);
            var link = await AcessoAsync(token, t);
            var estado = await EstadoAsync(link, t);
            if (estado.PedidoEncerrado is not null) throw new LinkCardapioConversaIndisponivelException();
            if (link.UsadoEm is null || estado.Pedido is null || estado.Envio?.Situacao is "alteracao_aguardando_confirmacao" or "estorno_pendente")
                throw new ComandaClienteConflitoException("Aguarde a confirmação deste envio antes de abrir outra edição.");
            var pedido = await pedidos.GetByIdWithDetailsAsync(link.EmpresaId, estado.Pedido.PedidoId);
            if (pedido is null || !PodeAlterar(pedido)) throw new LinkCardapioConversaIndisponivelException();
            var anterior = link;
            var tokenAnterior = token.Trim();
            var agora = relogio.GetUtcNow().UtcDateTime;
            while (true)
            {
                // Recibos anteriores convergem à próxima edição, mesmo após o consumo de seus filhos.
                var novoToken = Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes($"nova-edicao:{anterior.Id:N}:{tokenAnterior}")))
                    .TrimEnd('=').Replace('+', '-').Replace('/', '_');
                var filho = await links.ObterPorTokenHashAsync(AcessoChatSite.HashDoToken(novoToken), t);
                if (filho is not null && (filho.EmpresaId != link.EmpresaId || filho.ConversaId != link.ConversaId))
                    throw new LinkCardapioConversaIndisponivelException();
                if (filho is null || filho.EstaValido(agora))
                    return await gerarLink.GerarAsync(link.EmpresaId, link.ConversaId, agora, t, novoToken);
                anterior = filho;
                tokenAnterior = novoToken;
            }
        }, ct);
        await AvisarAsync(acesso.EmpresaId, acesso.ConversaId, ct);
        return novo;
    }

    public Task<ComandaClienteResult> EstadoAsync(LinkCardapioConversa link, CancellationToken ct) =>
        EstadoAsync(link, new LeituraComanda(), ct);

    private async Task<ComandaClienteResult> EstadoAsync(LinkCardapioConversa link, LeituraComanda leitura, CancellationToken ct)
    {
        var conversa = await ConversaAsync(link.EmpresaId, link.ConversaId, leitura, ct)
            ?? throw new LinkCardapioConversaIndisponivelException();
        var cliente = conversa.ClienteId is { } clienteId
            ? await leitura.ObterAsync("cliente", clienteId, () => clientes.GetByIdWithDetailsAsync(link.EmpresaId, clienteId))
            : null;
        if (conversa.ClienteId is not null && (cliente is null || cliente.EmpresaId != link.EmpresaId || cliente.Bloqueado))
            throw new UseCaseValidationException("Confirme seu cadastro no atendimento para abrir a comanda.");
        var pedidoId = link.PedidoRegistradoId ?? conversa.PedidoEmAndamentoId;
        var pedido = pedidoId is { } id ? await leitura.ObterAsync("pedido", id, () => pedidos.GetByIdWithDetailsAsync(link.EmpresaId, id)) : null;
        // Pedido do site ligado ao chat sem conceder identidade (#1865): de outro cadastro, o link começa comanda nova
        // e não expõe o pedido. Só o pedido registrado pelo próprio link exige o mesmo cliente.
        if (pedido is not null && link.PedidoRegistradoId is null && pedido.ClienteId != cliente?.Id) pedido = null;
        if (pedido is not null && pedido.ClienteId != cliente?.Id) throw new LinkCardapioConversaIndisponivelException();
        // #1686-2: pedido encerrado (cancelado ou entregue) não é o pedido da comanda. O link novo começa outra comanda; o
        // usado diz só o desfecho, sem o saldo nem o link de pagamento dele. O acerto do link (cupom, devolução) continua.
        PedidoEntity? encerrado = null;
        if (pedido is not null && pedido.EstaFinalizado)
        {
            if (link.UsadoEm is not null) encerrado = pedido;
            pedido = null;
        }
        var dados = Ler<RascunhoComandaCliente>(link.RascunhoJson);
        var semRascunho = dados?.Itens is null;
        if (dados?.Itens is null)
        {
            var endereco = cliente?.Enderecos.FirstOrDefault(e => e.Id == CriarPedidoAtendimentoUseCase.EnderecoPadrao(cliente));
            dados = new(pedido?.Itens.Where(i => i.CardapioItemId is not null).Select(i =>
                new ItemPedidoCheckout(i.CardapioItemId!.Value, (int)i.Quantidade, i.Observacao, i.CardapioItemVariacaoId)).ToList() ?? [],
                Observacoes: pedido?.Observacoes, PedidoId: pedido?.Id, PedidoAtualizadoEm: pedido?.AlteradoEm,
                Endereco: endereco is null ? null : new(endereco.Cep ?? "", endereco.Logradouro ?? "", endereco.Numero ?? "",
                    endereco.Bairro ?? "", endereco.Cidade ?? "", endereco.Estado ?? "", endereco.Complemento));
        }
        // Endereço em branco é endereço não informado (#1839): a cliente finaliza sem ele e a atendente registra pela Ficha.
        // #2007 (item 11): o retrato "[Entrega] ..." das observações é da equipe; o rascunho mostra só o que o cliente escreveu.
        // O preço guardado fica no servidor (#3479): o cliente devolve o rascunho inteiro e não decide o preço.
        dados = dados with
        {
            Endereco = Informado(dados.Endereco), Observacoes = EnderecoCheckout.SemRetratoDaEntrega(dados.Observacoes),
            PrecosVistos = null,
        };
        // Comanda entregue à atendente com endereço incompleto: vale o que ela registrar na Ficha (#1839).
        var comAtendente = ContextoConversaJson.Ler<EntregaACombinarComanda>(conversa, RevisaoEntregaACombinar)?.LinkId == link.Id
            || ContextoConversaJson.Ler<FreteCombinadoComanda>(conversa, FreteCombinadoChave)?.LinkId == link.Id;
        // Rascunhos anteriores podem ter itens e ainda não ter recebido o endereço do cadastro.
        if ((dados.Endereco is null || comAtendente && Valido(dados.Endereco) is null) && cliente is not null)
        {
            var endereco = cliente.Enderecos.FirstOrDefault(e => e.Id == CriarPedidoAtendimentoUseCase.EnderecoPadrao(cliente));
            if (endereco is not null) dados = dados with { Endereco = new(endereco.Cep ?? "", endereco.Logradouro ?? "",
                endereco.Numero ?? "", endereco.Bairro ?? "", endereco.Cidade ?? "", endereco.Estado ?? "", endereco.Complemento) };
        }
        if (link.UsadoEm is null && pedido is not null && dados.PedidoId == pedido.Id)
            dados = dados with { PedidoAtualizadoEm = pedido.AlteradoEm };
        var selecao = dados.Itens.Count == 0 ? [] : Selecionar(dados.Itens, pedido,
            await leitura.ObterAsync("cardapio", link.EmpresaId, () => CardapioCompletoAsync(link.EmpresaId, ct)), validar: false);
        // O histórico do dinheiro (recebido, devolvido) do pedido encerrado continua: diz à equipe o que ainda está retido.
        var comDinheiro = pedido ?? encerrado;
        var financeiro = comDinheiro is null ? null
            : await leitura.ObterAsync("saldo", comDinheiro.Id, () => saldoFinanceiro.ConsultarAsync(comDinheiro, ct));
        var detalhe = pedido is null || financeiro is null ? null : await leitura.ObterAsync("detalhe", pedido.Id, async () =>
            (await obterPedido.MontarAsync(conversa, pedido, financeiro, ct)) with
            {
                TotalPago = financeiro.Alocado,
                // #3611: regra interna da equipe; o link público do cliente não a leva.
                AReceber = null,
                ExigeGerenciaParaCancelar = null,
                // #2007 (item 11): o pedido do link fala como o rascunho, sem o retrato "[Entrega] ..." da equipe.
                Observacoes = EnderecoCheckout.SemRetratoDaEntrega(pedido.Observacoes),
            });
        // E10: o link de ajuste começa com a janela e a data do pedido; trocar a data pelo link é uma alteração visível.
        if (semRascunho && dados.JanelaId is null && detalhe?.Janela is { } janelaAtual)
            dados = dados with { JanelaId = janelaAtual.JanelaId, DataEntrega = janelaAtual.Data };
        var acerto = comDinheiro is null ? null : await AcertoAsync(link, comDinheiro, leitura, ct);
        var envio = SemCobrancaSeEncerrado(Ler<EnvioComandaCliente>(link.ResultadoJson), encerrado);
        if (pedido is not null && financeiro is not null) envio = Quitado(envio, pedido, financeiro.Alocado);
        if (envio?.CupomAplicado is { } usado)
        {
            var cupom = cliente is null ? null : await creditos.ObterPorCodigoAsync(link.EmpresaId, cliente.Id, usado.Codigo, ct);
            if (cupom is not null) envio = envio with { CupomAplicado = usado with { SaldoCupom = cupom.Saldo } };
        }
        if (envio is not null && acerto?.Tipo == "estorno")
            envio = envio with { Situacao = acerto.Situacao switch
            {
                "confirmado" => "estorno_confirmado", "recusado" => "estorno_recusado", _ => "estorno_pendente"
            } };
        var pode = link.EstaValido(relogio.GetUtcNow().UtcDateTime)
            && conversa.EstaAberta
            && HorarioBrasil.DataOperacional(link.CriadoEm) == HorarioBrasil.DataOperacional(relogio.GetUtcNow().UtcDateTime)
            && (pedido is null || PodeAlterar(pedido));
        var freteCombinado = ContextoConversaJson.Ler<FreteCombinadoComanda>(conversa, FreteCombinadoChave);
        var valorCombinado = freteCombinado?.LinkId == link.Id && freteCombinado.Revisao == link.Revisao ? freteCombinado.Valor : (decimal?)null;
        var ajudaEm = ContextoConversaJson.Ler<DateTime?>(conversa, AjudaSolicitadaChave);
        var cupons = cliente is null ? [] : await leitura.ObterAsync("cupons", cliente.Id, async () =>
            (IReadOnlyList<CupomComandaCliente>)(await creditos.ListarAsync(link.EmpresaId, cliente.Id, ct))
                .Select(c => new CupomComandaCliente(c.Codigo, c.Saldo, c.Valor, c.CriadoEm)).ToList());
        return new(link.Id, NomesDeContato.PrimeiroNome(cliente?.Nome) ?? NomesDeContato.PrimeiroNome(conversa.ContatoNome) ?? "",
            HorarioBrasil.DataOperacional(link.CriadoEm), link.ExpiraEm, link.Revisao, pode, dados, selecao, detalhe,
            envio, cupons,
            pedido is null ? selecao.Sum(i => i.Qtd * i.Preco) + (valorCombinado ?? 0m) : pedido.TotalComPratos(selecao.Sum(i => i.Qtd * i.Preco)), conversa.NumeroComanda, conversa.Id, financeiro, acerto,
            cliente is null, valorCombinado is null && ContextoConversaJson.Ler<EntregaACombinarComanda>(conversa, RevisaoEntregaACombinar) == new EntregaACombinarComanda(link.Id, link.Revisao), valorCombinado,
            ajudaEm is not null && conversa.Situacao == SituacaoConversa.Assumida, ajudaEm,
            encerrado is null ? null : StatusPedidoMapper.Format(encerrado.StatusEnum), conversa.Canal == CanalConversa.ChatSite);
    }

    /// <summary>E11: o complemento pago quita o pedido; o envio deixa de pedir pagamento e de oferecer o link antigo.</summary>
    private static EnvioComandaCliente? Quitado(EnvioComandaCliente? envio, PedidoEntity pedido, decimal alocado) =>
        envio is { Situacao: "aguardando_pagamento" } && pedido.Total.Valor - alocado <= 0
            ? envio with { Situacao = "pedido_confirmado", Saldo = 0, LinkPagamento = null, EmCobranca = false } : envio;

    /// <summary>#1686-2: o envio de um pedido encerrado não oferece saldo nem link de pagamento.</summary>
    private static EnvioComandaCliente? SemCobrancaSeEncerrado(EnvioComandaCliente? envio, PedidoEntity? pedido) =>
        envio is not null && pedido is { EstaFinalizado: true } ? envio with { Saldo = 0, LinkPagamento = null, EmCobranca = false } : envio;

    private async Task<AcertoComandaCliente?> AcertoAsync(LinkCardapioConversa link, PedidoEntity pedido, LeituraComanda leitura,
        CancellationToken ct)
    {
        var credito = await creditos.ObterPorOperacaoAsync(link.EmpresaId, link.Id, ct);
        if (credito is not null && credito.PedidoOrigemId == pedido.Id)
            return new("cupom", credito.Valor, "confirmado", [], credito.Codigo, credito.CriadoEm, credito.Saldo);
        var proprios = (await leitura.ObterAsync("estornos", pedido.Id, () => estornos.ListarAsync(link.EmpresaId, pedido.Id, ct)))
            .Where(e => e.Id == ConfirmarAlteracaoComandaUseCase.IdEstorno(link.Id, e.PagamentoId)).ToList();
        if (proprios.Count == 0) return null;
        var pagamentos = await leitura.ObterAsync("recebimentos", pedido.Id, () => estornos.RecebimentosAsync(link.EmpresaId, pedido.Id, ct));
        var situacao = proprios.Any(e => e.Situacao == PedidoEstornoOnline.Pendente) ? "pendente"
            : proprios.All(e => e.Situacao == PedidoEstornoOnline.Confirmado) ? "confirmado" : "recusado";
        return new("estorno", proprios.Sum(e => e.Valor), situacao, proprios.Select(e => new DevolucaoComandaCliente(
            e.Id, e.Valor, e.Situacao, pagamentos.SingleOrDefault(p => p.PagamentoId == e.PagamentoId)?.Metodo,
            "mercadopago", e.CriadoEm, e.ConfirmadoEm, e.EstornoExternoId)).ToList(),
            ConfirmadoEm: situacao == "confirmado" ? proprios.Max(e => e.ConfirmadoEm) : null);
    }

    public async Task<ComandaClienteResult> SalvarAsync(string token, int revisao, RascunhoComandaCliente dados, CancellationToken ct)
    {
        Validar(dados);
        var acesso = await AcessoAsync(token, ct);
        await SalvarLinkAsync(acesso, revisao, dados, peloCliente: true, ct);
        return await ObterAsync(token, ct);
    }

    public async Task<ComandaClienteResult> SalvarDoAtendimentoAsync(Guid empresaId, Guid conversaId, Guid linkId,
        int revisao, RascunhoComandaCliente dados, CancellationToken ct)
    {
        Validar(dados);
        var acesso = (await links.ListarDaConversaAsync(empresaId, conversaId, relogio.GetUtcNow().UtcDateTime.AddDays(-1), ct))
            .SingleOrDefault(l => l.Id == linkId) ?? throw new LinkCardapioConversaIndisponivelException();
        await SalvarLinkAsync(acesso, revisao, dados, peloCliente: false, ct);
        var atualizado = (await links.ListarDaConversaAsync(empresaId, conversaId, acesso.CriadoEm, ct)).Single(l => l.Id == linkId);
        return await EstadoAsync(atualizado, ct);
    }

    private async Task SalvarLinkAsync(LinkCardapioConversa acesso, int revisao, RascunhoComandaCliente dados, bool peloCliente,
        CancellationToken ct)
    {
        dados = dados with { Endereco = Informado(dados.Endereco) };
        await uow.ExecuteInTransactionSemRetryAsync(async t =>
        {
            await conversas.TravarParaPedidoAsync(acesso.EmpresaId, acesso.ConversaId, t);
            var link = await links.ObterComLockAsync(acesso.EmpresaId, acesso.Id, t) ?? throw new LinkCardapioConversaIndisponivelException();
            var estado = await EstadoAsync(link, t);
            if (!estado.PodeEditar) throw new LinkCardapioConversaIndisponivelException();
            if (link.Revisao != revisao) throw new ComandaClienteConflitoException("A comanda mudou em outra tela. Recarregue para conferir.");
            if (dados.PedidoId != estado.Pedido?.PedidoId) throw new ComandaClienteConflitoException("O pedido mudou. Recarregue a comanda.");
            var pedido = dados.PedidoId is { } id ? await pedidos.GetByIdWithDetailsAsync(link.EmpresaId, id) : null;
            if (pedido is not null && pedido.AlteradoEm != dados.PedidoAtualizadoEm)
                throw new ComandaClienteConflitoException("O atendimento atualizou o pedido. Recarregue antes de alterar.");
            var selecao = await SelecionarAsync(link.EmpresaId, dados.Itens, pedido, t, teto: CheckoutCoreService.QuantidadeMaximaPorItemDaEquipe);
            var salvo = Ler<RascunhoComandaCliente>(link.RascunhoJson);
            if (peloCliente) await ExigirTetoDoClienteAsync(link.EmpresaId, selecao, salvo?.Itens, pedido, t);
            var anteriores = salvo?.PrecosVistos;
            dados = dados with { PedidoResumoHash = pedido is null ? null : ResumoHash(pedido),
                JanelaDoPedidoId = estado.Pedido?.Janela?.JanelaId, DataDoPedido = estado.Pedido?.Janela?.Data,
                PrecosVistos = PrecosVistosDaComanda.Guardar(dados.Itens, selecao, anteriores) };
            link.SalvarRascunho(revisao, JsonSerializer.Serialize(dados, Json), relogio.GetUtcNow().UtcDateTime);
            // Data e horário, inclusive a primeira escolha (#3087), não alteram a cotação manual (#1717-6); qualquer outra edição continua exigindo novo acordo.
            if (estado.Pedido is null && estado.FreteCombinado is decimal frete && dados.DataEntrega is not null &&
                dados.JanelaId is not null &&
                (dados.JanelaId != estado.Rascunho.JanelaId || dados.DataEntrega != estado.Rascunho.DataEntrega) &&
                dados.Itens.SequenceEqual(estado.Rascunho.Itens) &&
                (dados with
                {
                    JanelaId = estado.Rascunho.JanelaId, DataEntrega = estado.Rascunho.DataEntrega, Itens = estado.Rascunho.Itens,
                    PrecosVistos = null,
                }) == estado.Rascunho)
            {
                await GravarFreteCombinadoAsync(link, frete, t);
            }
            await uow.CommitAsync();
            return true;
        }, ct);
        await AvisarAsync(acesso.EmpresaId, acesso.ConversaId, ct);
    }

    public async Task<EnvioComandaCliente> EnviarAsync(string token, int revisao, CancellationToken ct)
    {
        var acesso = await AcessoAsync(token, ct);
        return await EnviarAsync(acesso, revisao, ct);
    }

    public async Task<EnvioComandaCliente> ConfirmarPedidoDoAtendimentoAsync(Guid empresaId, Guid conversaId, Guid linkId,
        int revisao, CancellationToken ct)
    {
        var acesso = (await links.ListarDaConversaAsync(empresaId, conversaId, relogio.GetUtcNow().UtcDateTime.AddDays(-1), ct))
            .SingleOrDefault(l => l.Id == linkId) ?? throw new LinkCardapioConversaIndisponivelException();
        return await EnviarAsync(acesso, revisao, ct, peloAtendimento: true);
    }

    private async Task<EnvioComandaCliente> EnviarAsync(LinkCardapioConversa acesso, int revisao, CancellationToken ct,
        bool peloAtendimento = false)
    {
        await ConfirmarCadastroAsync(acesso, revisao, ct);
        EfeitosQuitacao? efeitos = null;
        string? confirmacaoNoCanal = null;
        var cobrarDepoisDoCommit = false;
        string? precoMudou = null;
        var resposta = await uow.ExecuteInTransactionSemRetryAsync(async t =>
        {
            efeitos = null;
            confirmacaoNoCanal = null;
            cobrarDepoisDoCommit = false;
            precoMudou = null;
            await conversas.TravarParaPedidoAsync(acesso.EmpresaId, acesso.ConversaId, t);
            var link = await links.ObterComLockAsync(acesso.EmpresaId, acesso.Id, t) ?? throw new LinkCardapioConversaIndisponivelException();
            if (link.Revisao != revisao) throw new ComandaClienteConflitoException("A seleção mudou. Confira a comanda antes de enviar.");
            if (peloAtendimento && Ler<RascunhoComandaCliente>(link.RascunhoJson)?.PedidoId is not null)
                throw new ComandaClienteConflitoException("Esta seleção já é um ajuste. Confira a alteração no pedido existente.");
            if (link.UsadoEm is not null)
            {
                var anterior = Ler<EnvioComandaCliente>(link.ResultadoJson)
                    ?? throw new ComandaClienteConflitoException("O envio está em confirmação. Atualize em instantes.");
                // Reenvio do link usado: o pedido pode ter sido encerrado depois (#1686-2).
                var doEnvio = await pedidos.GetByIdWithDetailsAsync(link.EmpresaId, anterior.PedidoId);
                if (doEnvio is not null && !doEnvio.EstaFinalizado)
                    return Quitado(anterior, doEnvio, (await saldoFinanceiro.ConsultarAsync(doEnvio, t)).Alocado)!;
                return SemCobrancaSeEncerrado(anterior, doEnvio)!;
            }
            var estado = await EstadoAsync(link, t);
            if (!estado.PodeEditar) throw new LinkCardapioConversaIndisponivelException();
            if (peloAtendimento && estado.Pedido is not null)
                throw new ComandaClienteConflitoException("A conversa já tem um pedido. Atualize antes de continuar.");
            var dados = Ler<RascunhoComandaCliente>(link.RascunhoJson) is { Itens: not null } salvo ? salvo : estado.Rascunho;
            // Endereço parcial no rascunho cede só a um substituto válido do estado (o da Ficha, com a atendente);
            // sem ele, o parcial fica e a validação do pedido recusa, sem cair no endereço do cadastro.
            if (Valido(dados.Endereco) is null && Valido(estado.Rascunho.Endereco) is { } substituto) dados = dados with { Endereco = substituto };
            Validar(dados);
            if (dados.Itens.Count == 0) throw new UseCaseValidationException("Escolha ao menos um prato.");
            var agora = relogio.GetUtcNow().UtcDateTime;
            EnvioComandaCliente resultado;
            if (dados.PedidoId is { } pedidoId)
            {
                var pedido = await pedidos.GetByIdWithDetailsAsync(link.EmpresaId, pedidoId)
                    ?? throw new ComandaClienteConflitoException("Pedido não encontrado.");
                if (!PodeAlterar(pedido) || pedido.AlteradoEm != dados.PedidoAtualizadoEm)
                    throw new ComandaClienteConflitoException("O pedido mudou. Recarregue antes de enviar a alteração.");
                var selecao = await SelecionarAsync(link.EmpresaId, dados.Itens, pedido, t,
                    teto: CheckoutCoreService.QuantidadeMaximaPorItemDaEquipe);
                precoMudou = await GuardarPrecoNovoAsync(link, selecao, estado.FreteCombinado, agora, t);
                if (precoMudou is not null) return default!;
                var total = pedido.TotalComPratos(selecao.Sum(i => i.Qtd * i.Preco));
                await ValidarCupomAsync(pedido, dados.CodigoCupom, total, t);
                link.Consumir(agora);
                resultado = new(pedido.Id, "alteracao_aguardando_confirmacao", total,
                    total - (await saldoFinanceiro.ConsultarAsync(pedido, t)).Alocado);
                // E10: a data nova pedida pelo link aparece para a equipe junto com o total.
                var novaData = dados.DataPedidaPeloCliente(estado.Pedido!.Janela?.JanelaId, estado.Pedido.Janela?.Data) is { } pedida
                    ? $" Nova data de entrega: {pedida.Data:dd/MM}." : "";
                await conversas.AddMensagemAsync(Mensagem.Saida(link.EmpresaId, link.ConversaId, AutorMensagem.Sistema, agora,
                    TipoConteudoMensagem.Texto, $"Cliente enviou uma alteração de comanda. Total proposto: {total.ToString("C", Cultura.PtBr)}.{novaData} Confira a seleção na Ficha."), t);
            }
            else
            {
                if (dados.JanelaId is not { } janela || dados.DataEntrega is not { } dia)
                    throw new UseCaseValidationException("Escolha o horário de entrega antes de enviar.");
                if (peloAtendimento && estado.FreteCombinado is null)
                    throw new UseCaseValidationException("Combine o frete com o cliente antes de confirmar o pedido pelo atendimento.");
                precoMudou = await GuardarPrecoNovoAsync(link, await SelecionarAsync(link.EmpresaId, dados.Itens, null, t,
                        teto: CheckoutCoreService.QuantidadeMaximaPorItemDaEquipe),
                    estado.FreteCombinado, agora, t);
                if (precoMudou is not null) return default!;
                var criado = await criarPedido.ExecuteComLinkAsync(new(null, dados.Itens, janela, dia,
                    Observacoes: dados.Observacoes, Endereco: dados.Endereco, SemCobranca: true,
                    TetoPorItem: CheckoutCoreService.QuantidadeMaximaPorItemDaEquipe), link, t,
                    freteCombinado: estado.FreteCombinado, peloAtendimento: peloAtendimento);
                // O núcleo consumiu o link por UPDATE; relê para não sobrescrever o uso no flush.
                link = await links.ObterComLockAsync(acesso.EmpresaId, acesso.Id, t) ?? throw new LinkCardapioConversaIndisponivelException();
                var pedido = await pedidos.GetByIdWithDetailsAsync(link.EmpresaId, criado.PedidoId)
                    ?? throw new InvalidOperationException("Pedido criado sem persistência.");
                // #1971: o aviso do cupom só sai com o envio de pé; a cobrança depois do commit ainda pode desfazê-lo.
                var cupomAplicado = await AplicarCupomAsync(pedido, dados.CodigoCupom, t);
                var saldo = pedido.Total.Valor - (await saldoFinanceiro.ConsultarAsync(pedido, t)).Alocado;
                if (saldo > 0)
                {
                    // #1725-6: a cobrança sai depois do commit, como no console; a conversa não fica travada durante a
                    // chamada ao provedor. Até lá, um reenvio concorrente recebe este resultado provisório, sem link.
                    resultado = new(pedido.Id, "aguardando_pagamento", pedido.Total.Valor, saldo, CupomAplicado: cupomAplicado,
                        EmCobranca: true);
                    cobrarDepoisDoCommit = true;
                }
                else
                {
                    pedido.MudarStatus(pedido.RequerAprovacao ? StatusPedido.AguardandoAprovacaoBaba : StatusPedido.Aguardando);
                    await inicioPrevisto.AplicarNaFilaAsync(pedido, t);
                    await pedidos.UpdateAsync(pedido);
                    efeitos = await quitacao.PrepararCreditoAsync(pedido, link.ConversaId, agora, t);
                    resultado = new(pedido.Id, "pedido_confirmado", pedido.Total.Valor, saldo, CupomAplicado: cupomAplicado);
                    if (cupomAplicado is not null) await AvisarCupomAsync(pedido.EmpresaId, pedido.Id, cupomAplicado, t);
                    confirmacaoNoCanal = await ConfirmarNaConversaAsync(link, $"pedido:{pedido.Id:N}",
                        TextoPedidoChatSite(pedido, resultado, null, agora), agora, t);
                }
            }
            link.RegistrarResultado(resultado.PedidoId, JsonSerializer.Serialize(resultado, Json));
            await uow.CommitAsync();
            return resultado;
        }, ct);
        // A recusa sai depois da transação: dentro dela, o preço novo guardado voltaria atrás.
        if (precoMudou is not null)
        {
            await AvisarAsync(acesso.EmpresaId, acesso.ConversaId, ct);
            throw new ComandaClienteConflitoException(precoMudou);
        }
        if (cobrarDepoisDoCommit)
            (resposta, confirmacaoNoCanal) = await CobrarDepoisDoCommitAsync(acesso, resposta, peloAtendimento);
        else if (resposta.EmCobranca)
            resposta = await AguardarCobrancaAsync(acesso, resposta, ct);
        await AvisarAsync(acesso.EmpresaId, acesso.ConversaId, ct);
        await quitacao.PublicarAsync(acesso.EmpresaId, efeitos, ct);
        // Sem o token da requisição: o pedido já está gravado e a confirmação não pode se perder com a página fechada.
        await EnviarNoCanalAsync(acesso, confirmacaoNoCanal, CancellationToken.None);
        return resposta;
    }

    /// <summary>
    /// #3479: preço diferente do guardado grava o preço novo no rascunho, para o próximo envio passar, e devolve a mensagem
    /// da recusa. Rascunho salvo antes desta regra não tem preço guardado e segue como estava.
    /// </summary>
    private async Task<string?> GuardarPrecoNovoAsync(LinkCardapioConversa link, IReadOnlyList<ItemSelecionadoComanda> selecao,
        decimal? freteCombinado, DateTime agora, CancellationToken ct)
    {
        var salvo = Ler<RascunhoComandaCliente>(link.RascunhoJson);
        if (salvo?.Itens is not { } itens || PrecosVistosDaComanda.AvisoDeMudanca(itens, selecao, salvo.PrecosVistos) is not { } aviso)
            return null;
        var atualizado = salvo with { PrecosVistos = PrecosVistosDaComanda.Guardar(itens, selecao) };
        var revisaoRecusada = link.Revisao;
        link.SalvarRascunho(revisaoRecusada, JsonSerializer.Serialize(atualizado, Json), agora);
        if (freteCombinado is { } frete) await GravarFreteCombinadoAsync(link, frete, ct);
        await ManterEntregaACombinarAsync(link, revisaoRecusada, ct);
        await uow.CommitAsync();
        return aviso;
    }

    /// <summary>A marca "entrega a combinar" vale para uma revisão; a recusa não muda a seleção, então ela acompanha.</summary>
    private async Task ManterEntregaACombinarAsync(LinkCardapioConversa link, int revisaoRecusada, CancellationToken ct)
    {
        var conversa = await conversas.ObterPorIdAsync(link.EmpresaId, link.ConversaId, ct)
            ?? throw new LinkCardapioConversaIndisponivelException();
        if (ContextoConversaJson.Ler<EntregaACombinarComanda>(conversa, RevisaoEntregaACombinar)
            == new EntregaACombinarComanda(link.Id, revisaoRecusada))
            ContextoConversaJson.Gravar(conversa, RevisaoEntregaACombinar, new EntregaACombinarComanda(link.Id, link.Revisao));
    }

    /// <summary>A revisão do rascunho subiu sem mudar o frete: o valor combinado passa a valer para a revisão nova.</summary>
    private async Task GravarFreteCombinadoAsync(LinkCardapioConversa link, decimal frete, CancellationToken ct)
    {
        var conversa = await conversas.ObterPorIdAsync(link.EmpresaId, link.ConversaId, ct)
            ?? throw new LinkCardapioConversaIndisponivelException();
        ContextoConversaJson.Gravar(conversa, FreteCombinadoChave, new FreteCombinadoComanda(link.Id, link.Revisao, frete));
    }

    /// <summary>
    /// Cobrança do pedido já gravado e commitado pela comanda (#1725-6). Sem o token da requisição: com o pedido no
    /// banco, a cobrança e a compensação terminam mesmo se o cliente fechar a página (o provedor tem limite de 5 s).
    /// <list type="bullet">
    ///   <item>#1717-7: nada alocado, a encomenda cobra o sinal, a mesma conta do console; com cupom, o restante (#1865).</item>
    ///   <item>Sem Mercado Pago configurado (decisão do Felipe, 22/10): o pedido do dia paga na entrega, entra na fila como
    ///     o pedido na entrega e a equipe é avisada na conversa. A encomenda já sai como sinal manual (#1736).</item>
    ///   <item>Provedor fora do ar: desfaz o envio (<see cref="DesfazerEnvioAsync"/>) e relança para o 503.</item>
    /// </list>
    /// </summary>
    private async Task<(EnvioComandaCliente, string?)> CobrarDepoisDoCommitAsync(LinkCardapioConversa acesso,
        EnvioComandaCliente provisorio, bool peloAtendimento)
    {
        CobrancaPedidoResult cobranca;
        var semProvedor = false;
        try
        {
            // #1726: confirmado pela atendente também nasce com cobrança (na entrega, se o provedor falhar); sem ela a
            // varredura de abandonados cancelava o pedido em silêncio 30 minutos depois.
            cobranca = await cobrar.ExecuteAsync(new(acesso.EmpresaId, provisorio.PedidoId, acesso.ConversaId,
                NaEntregaSemProvedor: peloAtendimento), CancellationToken.None);
            // #1717-8: sem transação aberta, a cobrança já commitou; o link substituído para de aceitar pagamento.
            if (cobranca.PreferenciaSubstituida is { } substituida)
                await expiracao.ExpirarAsync([substituida], CancellationToken.None);
        }
        catch (MercadoPagoIndisponivelException ex) when (ex.InnerException is MercadoPagoNaoConfiguradoException)
        {
            cobranca = (await trocarForma.ExecuteAsync(new(acesso.EmpresaId, provisorio.PedidoId,
                TrocarFormaPagamentoPedidoUseCase.FormaNaEntrega, UsuarioNome: "comanda do cliente"), CancellationToken.None)).Cobranca;
            semProvedor = true;
        }
        catch (MercadoPagoIndisponivelException)
        {
            await DesfazerEnvioAsync(acesso, provisorio.PedidoId, CheckoutCoreService.MotivoMercadoPagoIndisponivel);
            await AvisarAsync(acesso.EmpresaId, acesso.ConversaId, CancellationToken.None);
            throw;
        }

        try
        {
            return await RegistrarCobrancaAsync(acesso, provisorio, cobranca, semProvedor);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // A confirmação ao cliente e o resultado não gravaram: o envio volta inteiro, como antes do #1961, para o
            // cliente não ficar com um pedido que ele não viu confirmado.
            await DesfazerEnvioAsync(acesso, provisorio.PedidoId, MotivoConfirmacaoNaoRegistrada);
            await AvisarAsync(acesso.EmpresaId, acesso.ConversaId, CancellationToken.None);
            throw;
        }
    }

    /// <summary>Motivo do pedido desfeito porque a confirmação da comanda não gravou depois da cobrança (#1961).</summary>
    public const string MotivoConfirmacaoNaoRegistrada = "confirmacao_da_comanda_nao_registrada";

    private Task<(EnvioComandaCliente, string?)> RegistrarCobrancaAsync(LinkCardapioConversa acesso, EnvioComandaCliente provisorio,
        CobrancaPedidoResult cobranca, bool semProvedor) =>
        uow.ExecuteInTransactionSemRetryAsync(async t =>
        {
            await conversas.TravarParaPedidoAsync(acesso.EmpresaId, acesso.ConversaId, t);
            var link = await links.ObterComLockAsync(acesso.EmpresaId, acesso.Id, t) ?? throw new LinkCardapioConversaIndisponivelException();
            var pedido = await pedidos.GetByIdWithDetailsAsync(acesso.EmpresaId, provisorio.PedidoId)
                ?? throw new InvalidOperationException("Pedido criado sem persistência.");
            var agora = relogio.GetUtcNow().UtcDateTime;
            var resultado = provisorio with
            {
                Situacao = semProvedor ? "pedido_confirmado" : "aguardando_pagamento",
                LinkPagamento = cobranca.LinkPagamento,
                EmCobranca = false,
            };
            if (semProvedor)
                await conversas.AddMensagemAsync(Mensagem.Saida(acesso.EmpresaId, acesso.ConversaId, AutorMensagem.Sistema, agora,
                    TipoConteudoMensagem.Texto, "Pagamento online indisponível (Mercado Pago não configurado). O pedido da comanda " +
                    $"entrou na fila para pagar na entrega: receba {resultado.Saldo.ToString("C", Cultura.PtBr)} na entrega. " +
                    "O resumo acima previa o link de pagamento; não vale mais."), t);
            if (provisorio.CupomAplicado is { } cupom) await AvisarCupomAsync(acesso.EmpresaId, pedido.Id, cupom, t);
            var texto = await ConfirmarNaConversaAsync(link, $"pedido:{pedido.Id:N}", TextoPedidoChatSite(pedido, resultado, cobranca, agora), agora, t);
            link.RegistrarResultado(resultado.PedidoId, JsonSerializer.Serialize(resultado, Json));
            await uow.CommitAsync();
            return (resultado, texto);
        }, CancellationToken.None);

    /// <summary>
    /// Reenvio concorrente (clique duplo; cliente e atendente juntos): o primeiro envio está cobrando fora do lock. Espera
    /// o resultado final sem travar nada. Envio desfeito responde como o primeiro (provedor indisponível, tente de novo).
    /// </summary>
    private async Task<EnvioComandaCliente> AguardarCobrancaAsync(LinkCardapioConversa acesso, EnvioComandaCliente provisorio,
        CancellationToken ct)
    {
        var espera = System.Diagnostics.Stopwatch.StartNew();
        while (true)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(200), ct);
            var link = await links.ObterPorTokenHashAsync(acesso.TokenHash, ct);
            if (link?.UsadoEm is null)
                throw new MercadoPagoIndisponivelException("O envio anterior não foi concluído. Tente novamente em instantes.");
            var atual = Ler<EnvioComandaCliente>(link.ResultadoJson);
            if (atual is { EmCobranca: false }) return atual;
            // Provisório antigo (processo caiu no meio da cobrança) não segura cada reenvio pelo limite inteiro.
            if (espera.Elapsed > LimiteEsperaCobranca || relogio.GetUtcNow().UtcDateTime - link.UsadoEm > LimiteEsperaCobranca)
                return atual ?? provisorio;
        }
    }

    /// <summary>O provedor responde em até 5 s (<see cref="GerarCobrancaPedidoUseCase"/>); a margem cobre a gravação.</summary>
    private static readonly TimeSpan LimiteEsperaCobranca = TimeSpan.FromSeconds(15);

    /// <summary>
    /// A cobrança ou a confirmação não saiu depois do commit (#1725-6). Desfaz como o console (#1301): pedido cancelado com
    /// o motivo, vaga liberada e cobrança pendente cancelada; devolve o cupom usado e o link, para o cliente reenviar a mesma
    /// seleção. Se a compensação falhar, a resposta segue com o erro e a varredura de abandonados cancela o pedido sem
    /// cobrança depois de 30 minutos.
    /// </summary>
    private async Task DesfazerEnvioAsync(LinkCardapioConversa acesso, Guid pedidoId, string motivo)
    {
        try
        {
            // O que falhou de gravar não pode voltar no commit da compensação.
            uow.DescartarAlteracoesPendentes();
            await uow.ExecuteInTransactionSemRetryAsync(async t =>
            {
                await conversas.TravarParaPedidoAsync(acesso.EmpresaId, acesso.ConversaId, t);
                var link = await links.ObterComLockAsync(acesso.EmpresaId, acesso.Id, t) ?? throw new LinkCardapioConversaIndisponivelException();
                await pedidos.TravarAsync(acesso.EmpresaId, pedidoId, t);
                var pedido = await pedidos.GetByIdWithDetailsAsync(acesso.EmpresaId, pedidoId)
                    ?? throw new InvalidOperationException("Pedido criado sem persistência.");
                // Na fila só pelo pagamento na entrega sem provedor (nada recebido); com dinheiro ou preparo, não desfaz.
                if (pedido.StatusEnum is not (StatusPedido.AguardandoPagamento or StatusPedido.Aguardando) || pedido.TotalPago > 0) return false;
                await checkout.DesfazerReservaDoPedidoAsync(pedido, motivo, t);
                // Link já emitido fica sem efeito: pagamento que chegue por ele cai no pedido cancelado e é devolvido.
                foreach (var pendente in (await cobrancasPedido.ListarDoPedidoAsync(acesso.EmpresaId, pedidoId, t)).Where(c => c.EstaPendente))
                    pendente.Cancelar(motivo, relogio.GetUtcNow().UtcDateTime);
                foreach (var uso in await creditos.ListarUsosDoPedidoAsync(acesso.EmpresaId, pedidoId, t))
                {
                    var credito = await creditos.ObterComLockPorIdAsync(acesso.EmpresaId, uso.CreditoId, t)
                        ?? throw new InvalidOperationException("Cupom do uso não encontrado.");
                    credito.Devolver(uso);
                    creditos.RemoverUso(uso);
                }
                var conversa = await conversas.ObterPorIdAsync(acesso.EmpresaId, acesso.ConversaId, t);
                if (conversa?.PedidoEmAndamentoId == pedidoId) conversa.DefinirPedidoEmAndamento(null);
                if (link.PedidoRegistradoId == pedidoId) link.DesfazerEnvio();
                await uow.CommitAsync();
                return true;
            }, CancellationToken.None);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Comanda: envio nao desfeito pedidoId={PedidoId} linkId={LinkId}", pedidoId, acesso.Id);
        }
    }

    /// <summary>
    /// #1717-12: fora do ChatSite, a confirmação sai pela porta do canal (respeita a janela de 24 h) depois do commit, por
    /// ser chamada externa. Best-effort: falha fica registrada na conversa e não desfaz o envio.
    /// </summary>
    private async Task EnviarNoCanalAsync(LinkCardapioConversa acesso, string? texto, CancellationToken ct)
    {
        if (texto is null) return;
        await avisoCanal.EnviarAsync(acesso.EmpresaId, acesso.ConversaId, texto, relogio.GetUtcNow().UtcDateTime, ct);
    }

    /// <param name="exigirEndereco">Falso só na entrega a combinar (#1839): a atendente pede o endereço na conversa.</param>
    private Task<bool> ConfirmarCadastroAsync(LinkCardapioConversa acesso, int revisao, CancellationToken ct, bool exigirEndereco = true) =>
        uow.ExecuteInTransactionSemRetryAsync(async t =>
        {
            var conversa = await conversas.ObterPorIdComLockAsync(acesso.EmpresaId, acesso.ConversaId, t)
                ?? throw new LinkCardapioConversaIndisponivelException();
            var link = await links.ObterComLockAsync(acesso.EmpresaId, acesso.Id, t) ?? throw new LinkCardapioConversaIndisponivelException();
            if (link.Revisao != revisao) throw new ComandaClienteConflitoException("A seleção mudou. Confira antes de enviar.");
            var estado = await EstadoAsync(link, t);
            if (!estado.PrecisaCadastro) return true;
            if (!estado.PodeEditar) throw new LinkCardapioConversaIndisponivelException();
            var dados = estado.Rascunho;
            Validar(dados);
            if (dados.Itens.Count == 0) throw new UseCaseValidationException("Escolha ao menos um prato.");
            if (string.IsNullOrWhiteSpace(dados.Nome) || string.IsNullOrWhiteSpace(dados.Telefone))
                throw new UseCaseValidationException("Informe seu nome e telefone para a Casa acompanhar seu pedido.");
            var endereco = exigirEndereco ? dados.Endereco?.Validar() : Valido(dados.Endereco);
            if (endereco is null && exigirEndereco) throw new UseCaseValidationException("Informe seu endereço de entrega.");
            await cadastrarCliente.ExecuteAsync(new(acesso.EmpresaId, acesso.ConversaId, conversa.ClienteId, conversa.VinculoRevisao, dados.Nome, dados.Telefone,
                endereco is null ? null : new(endereco.Cep, endereco.Logradouro, endereco.Numero, endereco.Complemento, endereco.Bairro, endereco.Cidade, endereco.Uf),
                ReutilizarCadastro: false), t);
            return true;
        }, ct);

    public async Task<ComandaClienteResult> CombinarFreteAsync(Guid empresaId, Guid conversaId, Guid linkId, int revisao,
        decimal valor, string quem, CancellationToken ct)
    {
        if (valor < 0 || valor > 100000 || decimal.Round(valor, 2) != valor)
            throw new UseCaseValidationException("Informe um frete válido em reais e centavos.");
        string? avisoNoCanal = null;
        var link = await uow.ExecuteInTransactionSemRetryAsync(async t =>
        {
            avisoNoCanal = null;
            await conversas.TravarParaPedidoAsync(empresaId, conversaId, t);
            var acesso = await links.ObterComLockAsync(empresaId, linkId, t) ?? throw new LinkCardapioConversaIndisponivelException();
            if (acesso.ConversaId != conversaId) throw new LinkCardapioConversaIndisponivelException();
            if (acesso.Revisao != revisao) throw new ComandaClienteConflitoException("A seleção mudou. Confira o endereço antes de combinar o frete.");
            var estado = await EstadoAsync(acesso, t);
            if (estado.FreteCombinado == valor && estado.Pedido is null) return acesso;
            if (!estado.PodeEditar || estado.Pedido is not null || !estado.EntregaACombinar)
                throw new UseCaseValidationException("Esta comanda não tem entrega pendente para combinar.");
            var conversa = await conversas.ObterPorIdAsync(empresaId, conversaId, t) ?? throw new LinkCardapioConversaIndisponivelException();
            ContextoConversaJson.Gravar(conversa, FreteCombinadoChave, new FreteCombinadoComanda(linkId, revisao, valor));
            await conversas.AddMensagemAsync(Mensagem.Saida(empresaId, conversaId, AutorMensagem.Sistema,
                relogio.GetUtcNow().UtcDateTime, TipoConteudoMensagem.Texto,
                $"Frete de {valor.ToString("C", Cultura.PtBr)} combinado por {quem}. O cliente precisa conferir e confirmar o total na comanda."), t);
            avisoNoCanal = await ConfirmarNaConversaAsync(acesso, $"frete:{acesso.Id:N}:{revisao}",
                $"O frete combinado é {valor.ToString("C", Cultura.PtBr)}. Confira e confirme o total na comanda para enviar o pedido.",
                relogio.GetUtcNow().UtcDateTime, t);
            await uow.CommitAsync();
            return acesso;
        }, ct);
        await AvisarAsync(empresaId, conversaId, ct);
        await EnviarNoCanalAsync(link, avisoNoCanal, CancellationToken.None);
        return await EstadoAsync(link, ct);
    }

    /// <summary>
    /// #3538: descarta a comanda do link, que vence na hora. A já enviada fica, porque é o comprovante do pedido.
    /// Falso quando o link não é desta conversa.
    /// </summary>
    public async Task<bool> DescartarDoAtendimentoAsync(Guid empresaId, Guid conversaId, Guid linkId, CancellationToken ct)
    {
        var descartada = await uow.ExecuteInTransactionSemRetryAsync(async t =>
        {
            // Mesma ordem de trava do envio: conversa e depois link.
            await conversas.TravarParaPedidoAsync(empresaId, conversaId, t);
            var link = await links.ObterComLockAsync(empresaId, linkId, t);
            if (link is null || link.ConversaId != conversaId) return false;
            if (link.UsadoEm is not null)
                throw new ComandaClienteConflitoException("Esta comanda já foi enviada e não pode ser descartada.");
            link.Expirar(relogio.GetUtcNow().UtcDateTime);
            await uow.CommitAsync();
            return true;
        }, ct);
        if (descartada) await AvisarAsync(empresaId, conversaId, ct);
        return descartada;
    }

    public async Task<ComandaClienteResult> EncaminharEntregaAsync(string token, int revisao, CancellationToken ct)
    {
        var acesso = await AcessoAsync(token, ct);
        return await EncaminharEntregaAsync(acesso, revisao, ct);
    }

    public async Task<ComandaClienteResult> EncaminharEntregaDoAtendimentoAsync(Guid empresaId, Guid conversaId, Guid linkId,
        int revisao, CancellationToken ct)
    {
        var acesso = (await links.ListarDaConversaAsync(empresaId, conversaId, relogio.GetUtcNow().UtcDateTime.AddDays(-1), ct))
            .SingleOrDefault(l => l.Id == linkId) ?? throw new LinkCardapioConversaIndisponivelException();
        return await EncaminharEntregaAsync(acesso, revisao, ct);
    }

    private async Task<ComandaClienteResult> EncaminharEntregaAsync(LinkCardapioConversa acesso, int revisao, CancellationToken ct)
    {
        await uow.ExecuteInTransactionSemRetryAsync(async t =>
        {
            // Cadastro e encaminhamento conservam o mesmo lock conversa→link: outro envio não pode
            // gravar o cliente entre as etapas e deixar o xmin rastreado desta requisição obsoleto.
            await ConfirmarCadastroAsync(acesso, revisao, t, exigirEndereco: false);
            var conversa = await conversas.ObterPorIdComLockAsync(acesso.EmpresaId, acesso.ConversaId, t)
                ?? throw new LinkCardapioConversaIndisponivelException();
            var link = await links.ObterComLockAsync(acesso.EmpresaId, acesso.Id, t) ?? throw new LinkCardapioConversaIndisponivelException();
            if (link.Revisao != revisao) throw new ComandaClienteConflitoException("A seleção mudou. Confira antes de enviar.");
            var estado = await EstadoAsync(link, t);
            if (!estado.PodeEditar || estado.Pedido is not null) throw new LinkCardapioConversaIndisponivelException();
            Validar(estado.Rascunho);
            if (estado.Rascunho.Itens.Count == 0) throw new UseCaseValidationException("Escolha ao menos um prato.");
            var endereco = Valido(estado.Rascunho.Endereco);
            if (endereco is not null)
                await cadastrarCliente.ExecuteAsync(new(acesso.EmpresaId, acesso.ConversaId, conversa.ClienteId, conversa.VinculoRevisao, null, null,
                    new(endereco.Cep, endereco.Logradouro, endereco.Numero, endereco.Complemento, endereco.Bairro, endereco.Cidade, endereco.Uf)), t);
            if (ContextoConversaJson.Ler<EntregaACombinarComanda>(conversa, RevisaoEntregaACombinar) == new EntregaACombinarComanda(link.Id, revisao)) return true;
            var agora = relogio.GetUtcNow().UtcDateTime;
            conversa.Escalar(agora, endereco is null ? "Endereço pendente. Peça o endereço ao cliente e combine a entrega e o frete."
                : "Entrega e frete a combinar. Confira o endereço e a seleção da comanda.");
            ContextoConversaJson.Gravar(conversa, RevisaoEntregaACombinar, new EntregaACombinarComanda(link.Id, revisao));
            await conversas.AddMensagemAsync(Mensagem.Saida(acesso.EmpresaId, acesso.ConversaId, AutorMensagem.Sistema,
                agora, TipoConteudoMensagem.Texto, endereco is null
                    ? "Cliente enviou a comanda sem endereço completo. Endereço pendente: peça o endereço na conversa e registre na Ficha. " +
                      "Seleção preservada. Frete pendente de decisão humana; não cobrar nem prometer entrega ainda."
                    : "Cliente enviou a comanda para combinar entrega fora da área automática. " +
                      "Seleção e endereço preservados. Frete pendente de decisão humana; não cobrar nem prometer entrega ainda."), t);
            await uow.CommitAsync();
            return true;
        }, ct);
        await AvisarAsync(acesso.EmpresaId, acesso.ConversaId, ct);
        return await EstadoAsync(acesso, ct);
    }

    public async Task<ComandaClienteResult> PedirAjudaAsync(string token, CancellationToken ct)
    {
        var acesso = await AcessoAsync(token, ct);
        await uow.ExecuteInTransactionSemRetryAsync(async t =>
        {
            // Relê após o lock: duas abas podem pedir ajuda sem alterar a revisão do rascunho.
            var conversa = await conversas.ObterPorIdComLockAsync(acesso.EmpresaId, acesso.ConversaId, t)
                ?? throw new LinkCardapioConversaIndisponivelException();
            await AcessoAsync(token, t);
            if (conversa.Situacao == SituacaoConversa.Assumida
                && ContextoConversaJson.Ler<DateTime?>(conversa, AjudaSolicitadaChave) is not null) return true;
            var agora = relogio.GetUtcNow().UtcDateTime;
            conversa.Escalar(agora, "Cliente pediu ajuda pela comanda. Confira a conversa e a seleção antes de continuar.");
            ContextoConversaJson.Gravar(conversa, AjudaSolicitadaChave, agora);
            await conversas.AddMensagemAsync(Mensagem.Saida(acesso.EmpresaId, acesso.ConversaId, AutorMensagem.Sistema,
                agora, TipoConteudoMensagem.Texto, "Cliente pediu ajuda pela comanda. A solicitação chegou ao atendimento; seleção preservada, sem confirmar pedido ou pagamento."), t);
            await uow.CommitAsync();
            return true;
        }, ct);
        await AvisarAsync(acesso.EmpresaId, acesso.ConversaId, ct);
        return await ObterAsync(token, ct);
    }

    /// <summary>
    /// Usa o cupom no pedido, sem avisar o cliente: o envio ainda pode ser desfeito (cobrança depois do commit, #1971).
    /// Quem chama avisa com <see cref="AvisarCupomAsync"/> quando o envio fica de pé.
    /// </summary>
    public async Task<CupomAplicadoComandaCliente?> AplicarCupomAsync(PedidoEntity pedido, string? codigo, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(codigo)) return null;
        var (credito, valor) = await CupomDisponivelAsync(pedido, codigo, pedido.Total.Valor, ct);
        var uso = credito.Usar(pedido.Id, valor, relogio.GetUtcNow().UtcDateTime);
        await creditos.AdicionarUsoAsync(uso, ct);
        await pedidos.AddEventoAsync(new() { Id = Guid.NewGuid(), PedidoId = pedido.Id, Tipo = "cupom_cliente_aplicado",
            Origem = "comanda_cliente", OcorridoEm = relogio.GetUtcNow().UtcDateTime, Detalhes = $"{credito.Codigo}: {valor}" });
        await uow.CommitAsync();
        return new(uso.Id, credito.Codigo, uso.Valor, credito.Saldo);
    }

    /// <summary>
    /// #3604: o envio da alteração confere o cupom sem usar, pelo total proposto; o uso fica no aceite. Sem isso, cupom
    /// que não vale só recusava no aceite, com o envio já gravado.
    /// </summary>
    private async Task ValidarCupomAsync(PedidoEntity pedido, string? codigo, decimal totalProposto, CancellationToken ct)
    {
        if (!string.IsNullOrWhiteSpace(codigo)) await CupomDisponivelAsync(pedido, codigo, totalProposto, ct);
    }

    private async Task<(CreditoClienteComanda Credito, decimal Valor)> CupomDisponivelAsync(PedidoEntity pedido, string codigo,
        decimal total, CancellationToken ct)
    {
        if (pedido.ClienteId is not { } clienteId) throw new UseCaseValidationException("Cliente não identificado.");
        var credito = await creditos.ObterComLockAsync(pedido.EmpresaId, clienteId, codigo.Trim().ToUpperInvariant(), ct)
            ?? throw new UseCaseValidationException("Este cupom não está disponível para seu cadastro.");
        var saldo = await saldoFinanceiro.ConsultarAsync(pedido, ct);
        var valor = Math.Min(credito.Saldo, Math.Max(0, total - saldo.Alocado));
        if (valor <= 0) throw new UseCaseValidationException("Não há saldo a pagar com esse cupom.");
        return (credito, valor);
    }

    /// <summary>Aviso ao cliente do cupom usado no pedido; a chave do uso evita repetir.</summary>
    public Task AvisarCupomAsync(Guid empresaId, Guid pedidoId, CupomAplicadoComandaCliente cupom, CancellationToken ct) =>
        avisoCliente.EnfileirarAsync(Domain.Enums.Notifications.TipoEventoNotificacao.ComandaAtualizada,
            empresaId, pedidoId, $"cupom-usado:{cupom.UsoId:N}", ct,
            mensagem: $"Cupom {cupom.Codigo}: crédito de {cupom.Valor.ToString("C", Cultura.PtBr)} aplicado neste pedido. Saldo do cupom: {cupom.SaldoCupom.ToString("C", Cultura.PtBr)}.");

    public async Task<IReadOnlyList<ItemSelecionadoComanda>> SelecionarAsync(Guid empresaId, IReadOnlyList<ItemPedidoCheckout> itens,
        PedidoEntity? pedido, CancellationToken ct, bool validar = true,
        int teto = CheckoutCoreService.QuantidadeMaximaPorItem)
    {
        if (itens.Count == 0) return [];
        var menu = validar
            ? await checkout.CarregarItensCardapioAsync((await LojaAsync(empresaId, ct)).Id, itens.Select(i => i.CardapioItemId), ct,
                PratosMantidos(itens, pedido))
            : await CardapioCompletoAsync(empresaId, ct);
        return Selecionar(itens, pedido, menu, validar, teto);
    }

    /// <summary>
    /// #3499: no salvar do cliente a soma por prato e porção vai até 99, ou até o que o rascunho salvo do link ou o pedido
    /// já somavam (a equipe pode ter lançado mais). "Sem porção" conta na porção de venda. O cardápio completo só é lido
    /// quando algum grupo passa de 99.
    /// </summary>
    public async Task ExigirTetoDoClienteAsync(Guid empresaId, IReadOnlyList<ItemSelecionadoComanda> selecao,
        IReadOnlyList<ItemPedidoCheckout>? salvos, PedidoEntity? pedido, CancellationToken ct)
    {
        var acima = selecao.GroupBy(s => (s.CardapioItemId, s.VariacaoId))
            .Select(g => (g.Key, Soma: g.Sum(s => (decimal)s.Qtd)))
            .Where(g => g.Soma > CheckoutCoreService.QuantidadeMaximaPorItem).ToList();
        if (acima.Count == 0) return;
        var menu = await CardapioCompletoAsync(empresaId, ct);
        Guid? Porcao(Guid pratoId, Guid? variacaoId) => variacaoId ?? menu.GetValueOrDefault(pratoId)?.VariacaoPadrao()?.Id;
        var noRascunho = (salvos ?? []).ToLookup(
            i => (i.CardapioItemId, Porcao(i.CardapioItemId, i.VariacaoId)), i => (decimal)i.Qtd);
        var noPedido = (pedido?.Itens ?? []).Where(i => i.CardapioItemId is not null).ToLookup(
            i => (i.CardapioItemId!.Value, Porcao(i.CardapioItemId!.Value, i.CardapioItemVariacaoId)), i => (decimal)i.Quantidade);
        var violou = acima.Where(g => g.Soma > Math.Max(noRascunho[g.Key].Sum(), noPedido[g.Key].Sum())).Select(g => g.Key).ToHashSet();
        if (violou.Count == 0) return;
        var recusa = $"A quantidade de cada item vai até {CheckoutCoreService.QuantidadeMaximaPorItem}.";
        // O status de antes: uma linha sozinha acima do teto é entrada inválida (400); só a soma é regra de domínio (422).
        if (selecao.Any(s => s.Qtd > CheckoutCoreService.QuantidadeMaximaPorItem && violou.Contains((s.CardapioItemId, s.VariacaoId))))
            throw new UseCaseValidationException(recusa);
        throw new RegraDeDominioVioladaException(recusa);
    }

    private async Task<StorefrontEntity> LojaAsync(Guid empresaId, CancellationToken ct) =>
        await vitrines.GetByEmpresaAsync(empresaId, ct) ?? throw new UseCaseValidationException("Cardápio indisponível.");

    private async Task<IReadOnlyDictionary<Guid, CardapioItem>> CardapioCompletoAsync(Guid empresaId, CancellationToken ct) =>
        (await pratos.GetTodosDoStorefrontAsync((await LojaAsync(empresaId, ct)).Id, ct)).ToDictionary(p => p.Id);

    private Task<Conversa?> ConversaAsync(Guid empresaId, Guid conversaId, LeituraComanda leitura, CancellationToken ct) =>
        leitura.ObterAsync("conversa", conversaId, () => conversas.ObterPorIdAsync(empresaId, conversaId, ct));

    /// <summary>
    /// #2002 comanda-02: as linhas que o pedido já reservou, do mesmo prato e da mesma porção, na quantidade igual ou menor.
    /// Prato que esgotou depois do pedido não trava a alteração dessas linhas; só acrescentar quantidade ou prato novo exige
    /// que ele esteja à venda.
    /// </summary>
    public static IReadOnlySet<(Guid CardapioItemId, Guid? VariacaoId)> LinhasMantidas(IEnumerable<ItemPedidoCheckout> itens, PedidoEntity? pedido)
    {
        if (pedido is null) return new HashSet<(Guid, Guid?)>();
        var reservado = pedido.Itens.Where(p => p.CardapioItemId is not null)
            .GroupBy(p => (p.CardapioItemId!.Value, p.CardapioItemVariacaoId))
            .ToDictionary(g => g.Key, g => g.Sum(p => p.Quantidade));
        return itens.Where(i => reservado.TryGetValue((i.CardapioItemId, i.VariacaoId), out var qtd) && i.Qtd <= qtd)
            .Select(i => (i.CardapioItemId, i.VariacaoId)).ToHashSet();
    }

    /// <summary>Os pratos cujas linhas, todas, o pedido já reserva (<see cref="LinhasMantidas"/>): só esses dispensam estar à venda.</summary>
    public static IReadOnlySet<Guid> PratosMantidos(IReadOnlyList<ItemPedidoCheckout> itens, PedidoEntity? pedido)
    {
        var mantidas = LinhasMantidas(itens, pedido);
        return itens.GroupBy(i => i.CardapioItemId)
            .Where(g => g.All(i => mantidas.Contains((i.CardapioItemId, i.VariacaoId))))
            .Select(g => g.Key).ToHashSet();
    }

    private static IReadOnlyList<ItemSelecionadoComanda> Selecionar(IReadOnlyList<ItemPedidoCheckout> itens, PedidoEntity? pedido,
        IReadOnlyDictionary<Guid, CardapioItem> menu, bool validar, int teto = CheckoutCoreService.QuantidadeMaximaPorItem)
    {
        var mantidas = validar ? LinhasMantidas(itens, pedido) : new HashSet<(Guid, Guid?)>();
        var selecao = itens.Select(i =>
        {
            if (!menu.TryGetValue(i.CardapioItemId, out var prato))
            {
                var salvo = pedido?.Itens.FirstOrDefault(p => p.CardapioItemId == i.CardapioItemId && p.CardapioItemVariacaoId == i.VariacaoId);
                return new ItemSelecionadoComanda(i.CardapioItemId, i.VariacaoId, salvo?.Nome ?? "Item indisponível", i.Qtd, salvo?.PrecoUnitario ?? 0m, i.Observacao);
            }
            var porcao = validar ? prato.PorcaoParaVenda(i.VariacaoId, exigirDisponivel: !mantidas.Contains((i.CardapioItemId, i.VariacaoId)))
                : prato.Variacoes.FirstOrDefault(v => i.VariacaoId is null ? v.EhPadrao : v.Id == i.VariacaoId);
            var anterior = pedido?.Itens.FirstOrDefault(p => p.CardapioItemId == i.CardapioItemId && p.CardapioItemVariacaoId == porcao?.Id);
            return new ItemSelecionadoComanda(i.CardapioItemId, porcao?.Id, prato.NomeEfetivo() ?? "", i.Qtd,
                anterior?.PrecoUnitario ?? porcao?.PrecoStorefront ?? prato.PrecoEfetivo(), i.Observacao?.Trim());
        }).ToList();
        // #3478: "sem porção" e a porção padrão chegam aqui como a mesma; a soma delas respeita o teto.
        if (validar) CheckoutCoreService.ExigirTetoPorPorcao(selecao.Select(s => (s.CardapioItemId, s.VariacaoId, s.Qtd)), teto);
        return selecao;
    }

    // O ChatSite entrega a saída persistida pelo GET/SSE. O lock da conversa/link e a chave do marco
    // impedem repetição; gravar antes do commit preserva o aviso e a alteração na mesma transação.
    // Nos outros canais (#1717-12) devolve o texto para quem chama mandar pela porta do canal depois do commit.
    private async Task<string?> ConfirmarNaConversaAsync(LinkCardapioConversa link, string marco, string texto, DateTime agora, CancellationToken ct)
    {
        var conversa = await conversas.ObterPorIdAsync(link.EmpresaId, link.ConversaId, ct)
            ?? throw new LinkCardapioConversaIndisponivelException();
        if (conversa.Canal != CanalConversa.ChatSite) return texto;
        var externoId = PrefixoAvisoChatSite + marco;
        if (await conversas.ObterMensagemPorExternoIdAsync(link.EmpresaId, externoId, ct) is not null) return null;
        conversa.RegistrarSaida(agora);
        await conversas.AddMensagemAsync(Mensagem.Saida(link.EmpresaId, link.ConversaId, AutorMensagem.Sistema,
            agora, TipoConteudoMensagem.Texto, texto, externoId), ct);
        return null;
    }

    private static string TextoPedidoChatSite(PedidoEntity pedido, EnvioComandaCliente envio, CobrancaPedidoResult? cobranca, DateTime agora)
    {
        var texto = $"Recebemos seu pedido. Total: {envio.Total.ToString("C", Cultura.PtBr)}.";
        if (pedido.RequerAprovacao) texto += " A equipe ainda precisa conferir o pedido.";
        if (envio.Saldo <= 0) return texto + " Saldo a pagar: R$ 0,00.";
        if (cobranca is { Status: nameof(StatusCobrancaPedido.Pendente), LinkPagamento: { } link }
            && (cobranca.ExpiraEm is null || cobranca.ExpiraEm > agora))
            // #1717-7: a encomenda cobra o sinal pelo link; o restante fica para a entrega.
            return texto + (cobranca.Valor < envio.Saldo
                ? $"\n\nSinal de {cobranca.Valor.ToString("C", Cultura.PtBr)} pelo link: {link}\nRestante na entrega: {(envio.Saldo - cobranca.Valor).ToString("C", Cultura.PtBr)}."
                : $"\n\nPagamento de {cobranca.Valor.ToString("C", Cultura.PtBr)} pelo link: {link}");
        if (cobranca is { Provedor: CobrancaPedido.ProvedorNaEntrega }
            && PlanoPagamentoEncomenda.TemSinal(pedido.AgendadoParaEm, pedido.CriadoEm))
        {
            var sinal = PlanoPagamentoEncomenda.SinalRestante(envio.Total, envio.Saldo);
            return texto + $"\n\nSinal a receber: {sinal.ToString("C", Cultura.PtBr)} por Pix, dinheiro ou maquininha. Restante na entrega: {(envio.Saldo - sinal).ToString("C", Cultura.PtBr)}. Combine o pagamento com a equipe.";
        }
        if (cobranca is { Provedor: CobrancaPedido.ProvedorNaEntrega })
            return texto + $"\n\nPagamento na entrega: {envio.Saldo.ToString("C", Cultura.PtBr)}, por Pix, dinheiro ou maquininha.";
        return texto + $" Saldo a pagar: {envio.Saldo.ToString("C", Cultura.PtBr)}. Combine o pagamento com a equipe.";
    }

    public Task AvisarAsync(Guid empresaId, Guid conversaId, CancellationToken ct) =>
        eventos.PublicarAsync(Evento, empresaId, new { conversaId }, ct);

    /// <summary>Na entrega a combinar, endereço incompleto fica no rascunho e a atendente confere na conversa (#1839).</summary>
    private static EnderecoCheckout? Valido(EnderecoCheckout? e)
    {
        try { return e?.Validar(); }
        catch (RegraDeDominioVioladaException) { return null; }
    }

    private static EnderecoCheckout? Informado(EnderecoCheckout? e) =>
        e is null || new[] { e.Cep, e.Logradouro, e.Numero, e.Bairro, e.Cidade, e.Uf, e.Complemento }.All(string.IsNullOrWhiteSpace) ? null : e;

    public static void Validar(RascunhoComandaCliente dados)
    {
        // #3499: aqui só o teto técnico da linha; o de 99 do cliente é conferido no salvar (ExigirTetoDoClienteAsync).
        if (dados?.Itens is null || dados.Itens.Count > CheckoutCoreService.MaximoPratosDistintos || dados.Itens.Any(i => i.CardapioItemId == Guid.Empty || i.Qtd < 1 || i.Qtd > CheckoutCoreService.QuantidadeMaximaPorItemDaEquipe || i.Observacao?.Length > 500)
            || dados.Itens.GroupBy(i => (i.CardapioItemId, i.VariacaoId)).Any(g => g.Count() > 1)
            || dados.Observacoes?.Length > 2000 || dados.Acerto is not ("estorno" or "cupom") || dados.CodigoCupom?.Length > 35)
            throw new UseCaseValidationException("Confira os itens, quantidades e observações da comanda.");
        // #2002 comanda-07: o rascunho inteiro volta em todo GET e no SSE; o teto é o do cadastro (Cliente.Nome 150,
        // Telefone 32) e, no endereço, o do pedido (EnderecoCheckout.Validar), sem exigir o endereço completo: a atendente confere o parcial (#1839).
        if (dados.Nome?.Length > 150 || dados.Telefone?.Length > 32 || dados.Endereco is { } e
            && (e.Cep?.Length > 20 || e.Logradouro?.Length > 200 || e.Numero?.Length > 20 || e.Bairro?.Length > 100
                || e.Cidade?.Length > 100 || e.Uf?.Length > 2 || e.Complemento?.Length > 100))
            throw new UseCaseValidationException("Confira o nome, o telefone e o endereço: algum campo passou do tamanho permitido.");
    }

    /// <summary>
    /// O que a alteração da comanda troca: itens e observação. A data fica fora (#1686-6): reagendar com a alteração
    /// aguardando a aprovação não conflita com ela, e o aceite aplica os itens sobre o pedido como está.
    /// </summary>
    public static string ResumoHash(PedidoEntity pedido) => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
    {
        pedido.Observacoes,
        Itens = pedido.Itens.OrderBy(i => i.Id).Select(i => new { i.Id, i.CardapioItemId, i.CardapioItemVariacaoId, i.Quantidade, i.PrecoUnitario, i.Observacao })
    }, Json)));

    /// <summary>
    /// Leituras de uma montagem de estado (#1725-7). A lista do console monta vários links da mesma conversa, que
    /// dividem conversa, cliente, pedido, cardápio, saldo e cupons: cada um vai ao banco uma vez. Vive só durante a
    /// chamada que a criou; o que muda dentro de uma transação usa uma leitura nova.
    /// </summary>
    private sealed class LeituraComanda
    {
        private readonly Dictionary<(string Tipo, Guid Id), object?> _lidos = [];

        public async Task<T> ObterAsync<T>(string tipo, Guid id, Func<Task<T>> carregar)
        {
            if (_lidos.TryGetValue((tipo, id), out var lido)) return (T)lido!;
            var novo = await carregar();
            _lidos[(tipo, id)] = novo;
            return novo;
        }
    }
}
