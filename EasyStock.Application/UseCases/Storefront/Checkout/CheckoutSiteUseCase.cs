using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using EasyStock.Application.Ports.Output.Atendimento;
using EasyStock.Application.Ports.Output.Persistence.Storefront;
using EasyStock.Application.Ports.Output.Persistence.Pagamentos;
using EasyStock.Application.Services.Atendimento;
using EasyStock.Application.Services.Storefront;
using EasyStock.Application.UseCases.Atendimento.ChatSite;
using EasyStock.Application.UseCases.Storefront.Checkout.Idempotency;
using EasyStock.Domain.Entities.Atendimento;
using EasyStock.Domain.Enums.Pagamentos;
using EasyStock.Domain.ValueObjects;

namespace EasyStock.Application.UseCases.Storefront.Checkout;

public sealed class CheckoutSiteUseCase(
    AcessoChatSite acessoChat, AbrirSessaoChatSiteUseCase abrirSessao,
    ConversaChatSiteService conversaChat,
    IClienteStorefrontRepository clientes, IPedidoStorefrontRepository pedidos,
    CheckoutIdempotencyService idempotencia, ICheckoutIdempotencyRepository registros,
    IniciarCheckoutUseCase logado, IniciarCheckoutGuestUseCase guest,
    AcompanhamentoTokenService acompanhamento, IOperacaoEventPublisher eventos, ICobrancaPedidoRepository cobrancas,
    IUnitOfWork unitOfWork, TimeProvider relogio, ILogger<CheckoutSiteUseCase> logger)
{
    public async Task<CheckoutCriadoDto> LogadoAsync(IniciarCheckoutInput input, EnderecoCheckout? endereco,
        string? chatToken, Guid? chave, CancellationToken ct = default)
    {
        endereco = endereco?.Validar(input.Cep, input.Numero);
        var sessao = await SessaoAsync(input.Slug, chatToken, input.Campanha, ct);
        if (sessao is null)
            return await logado.ExecuteAsync(input with { Numero = endereco?.Numero ?? input.Numero, EnderecoEntrega = Entrega(endereco),
                Observacoes = endereco?.Snapshot(input.Observacoes) ?? input.Observacoes }, ct);
        var cliente = await clientes.GetByIdAsync(input.ClienteId, ct);
        if (cliente is null || cliente.EmpresaId != sessao.EmpresaId)
            throw new RegraDeDominioVioladaException("Cliente não pertence a esta loja.");
        if (cliente.Bloqueado) throw new ClienteBloqueadoException(cliente.Id);
        var key = ChaveEscopada(sessao, cliente.Id, chave);
        var hash = Hash(new { input.Slug, input.ClienteId, input.Items, input.JanelaId, input.DataEntrega,
            input.Cep, input.Numero, input.Observacoes, endereco, input.DescontoPrimeiroPedido, input.DescontoVisto });
        var anterior = await ReservarAsync(key, hash, sessao.EmpresaId, ct);
        if (anterior is not null)
        {
            var anteriorPedido = await pedidos.GetByIdAsync(anterior.PedidoId, ct);
            return anterior with { Desconto = anteriorPedido is not null && anteriorPedido.EmpresaId == sessao.EmpresaId ? anteriorPedido.Desconto : 0m };
        }
        try
        {
            var conversa = await conversaChat.ObterOuCriarAsync(sessao, cliente.Id, relogio.GetUtcNow().UtcDateTime, ct);
            var result = await logado.ExecuteAsync(input with { IdempotencyKey = null, ContentHash = null,
                ConversaId = conversa.Id, OrigemDaConversa = conversa.OrigemAnuncio, Numero = endereco?.Numero ?? input.Numero, EnderecoEntrega = Entrega(endereco),
                Observacoes = endereco?.Snapshot(input.Observacoes) ?? input.Observacoes }, ct,
                (id, token) => CheckpointAsync(sessao, conversa, key, hash, id, token),
                TravaIdentidade(sessao, conversa));
            // #3478: o pedido já tem cobrança; a página fechada não pode impedir a resposta de ficar gravada.
            await RegistrarAsync(key, hash, result.PedidoId, result.InitPointUrl, CancellationToken.None);
            await AvisarAsync(sessao.EmpresaId, conversa.Id, result.PedidoId, CancellationToken.None);
            return result;
        }
        catch (Exception ex) when (FalhaRecuperavel(ex))
        {
            await LiberarFalhaConfirmadaAsync(key, hash);
            throw;
        }
    }

    public async Task<IniciarCheckoutGuestResult> GuestAsync(IniciarCheckoutGuestInput input, EnderecoCheckout? endereco,
        string? chatToken, Guid? chave, CancellationToken ct = default)
    {
        endereco = endereco?.Validar(input.Cep, input.Numero);
        var sessao = await SessaoAsync(input.Slug, chatToken, input.Campanha, ct);
        if (sessao is null)
            return await guest.ExecuteAsync(input with { Numero = endereco?.Numero ?? input.Numero, EnderecoEntrega = Entrega(endereco),
                Observacoes = endereco?.Snapshot(input.Observacoes) ?? input.Observacoes }, ct);
        var key = ChaveEscopada(sessao, null, chave);
        var hash = Hash(new { input.Slug, input.Nome, input.Telefone, input.Items, input.JanelaId, input.DataEntrega,
            input.Cep, input.Numero, input.Observacoes, endereco, input.DescontoPrimeiroPedido });
        var anterior = await ReservarAsync(key, hash, sessao.EmpresaId, ct);
        if (anterior is not null)
        {
            var pedido = await pedidos.GetByIdComItensAsync(anterior.PedidoId, ct);
            if (pedido is null || pedido.EmpresaId != sessao.EmpresaId) throw new IdempotencyMismatchException();
            var frete = pedido.Itens.FirstOrDefault(i => i.EhLinhaDeFrete)?.PrecoUnitario;
            return new IniciarCheckoutGuestResult(pedido.Id, CodigoCurto.De(pedido.Id),
                acompanhamento.Gerar(pedido.Id), frete, anterior.InitPointUrl == "sem-cobranca" ? null : anterior.InitPointUrl,
                anterior.InitPointUrl == "sem-cobranca" ? 0 : anterior.ExpiresIn, pedido.Desconto);
        }
        try
        {
            var conversa = await conversaChat.ObterOuCriarAsync(sessao, null, relogio.GetUtcNow().UtcDateTime, ct);
            var result = await guest.ExecuteAsync(input with { ConversaId = conversa.Id, OrigemDaConversa = conversa.OrigemAnuncio, Numero = endereco?.Numero ?? input.Numero, EnderecoEntrega = Entrega(endereco),
                Observacoes = endereco?.Snapshot(input.Observacoes) ?? input.Observacoes }, ct,
                (id, token) => CheckpointAsync(sessao, conversa, key, hash, id, token),
                TravaIdentidade(sessao, conversa));
            await RegistrarAsync(key, hash, result.PedidoId, result.LinkPagamento ?? "sem-cobranca", CancellationToken.None);
            await AvisarAsync(sessao.EmpresaId, conversa.Id, result.PedidoId, CancellationToken.None);
            return result;
        }
        catch (Exception ex) when (FalhaRecuperavel(ex))
        {
            await LiberarFalhaConfirmadaAsync(key, hash);
            throw;
        }
    }

    // O que o cliente digitou vai para o endereço de entrega do pedido, não só para a observação (#1704).
    private static EasyStock.Application.Services.Pedidos.DadosEnderecoEntrega? Entrega(EnderecoCheckout? e) => e is null ? null
        : new(e.Logradouro, e.Numero, e.Complemento, e.Bairro, e.Cidade, e.Uf, e.Cep);

    private async Task<SessaoChatSite?> SessaoAsync(string slug, string? token, CampanhaInput? campanha, CancellationToken ct)
    {
        // Sem token, uma loja legada sem chat conserva seu checkout comercial. Com token, nunca há downgrade.
        if (string.IsNullOrWhiteSpace(token))
        {
            try { token = (await abrirSessao.ExecuteAsync(slug, campanha, ct)).Token; }
            catch (ChatSiteIndisponivelException) { return null; }
        }
        return await acessoChat.ResolverSessaoAsync(slug, token, relogio.GetUtcNow().UtcDateTime, ct);
    }

    public static Guid ChaveEscopada(SessaoChatSite sessao, Guid? clienteVerificadoId, Guid? chave)
    {
        chave = chave is null || chave == Guid.Empty ? Guid.NewGuid() : chave;
        var identidade = clienteVerificadoId?.ToString("N") ?? "guest";
        return new Guid(SHA256.HashData(Encoding.UTF8.GetBytes($"checkout:{sessao.StorefrontId:N}:{identidade}:{chave:N}"))[..16]);
    }

    private static string Hash<T>(T valor) => Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(valor)));
    private async Task<CheckoutCriadoDto?> ReservarAsync(Guid chave, string hash, Guid empresaId, CancellationToken ct)
    {
        try
        {
            var replay = await idempotencia.TentarReservarAsync(chave, hash, ct);
            return replay is null ? null : await ReplayAsync(chave, hash, empresaId, replay, ct);
        }
        catch (CheckoutEmAndamentoException)
        {
            // Recupera resposta perdida depois do commit da cobrança, sem chamar o gateway novamente.
            var registro = await registros.GetByKeyHashAsync(chave, hash, ct);
            if (registro?.FaturaId is not { } pedidoId) throw;
            // Tentativa que morreu entre o pedido e a cobrança: quando a varredura cancela o pedido, a chave
            // volta a valer em vez de responder "em andamento" para sempre (#1719).
            if ((await pedidos.GetByIdAsync(pedidoId, ct)) is { Status: "cancelado" } cancelado && cancelado.EmpresaId == empresaId)
            {
                await registros.RemoverSemRespostaAsync(chave, hash, ct);
                return await idempotencia.TentarReservarAsync(chave, hash, ct);
            }
            var cobranca = (await cobrancas.ListarDoPedidoAsync(empresaId, pedidoId, ct))
                .LastOrDefault(c => c.EmpresaId == empresaId && c.PedidoId == pedidoId && c.EstaPendente
                    && c.ExpiraEm > relogio.GetUtcNow().UtcDateTime && c.LinkPagamento is not null);
            if (cobranca is null) throw;
            await RegistrarAsync(chave, hash, pedidoId, cobranca.LinkPagamento!, CancellationToken.None);
            return new CheckoutCriadoDto(pedidoId, cobranca.LinkPagamento!,
                (int)(cobranca.ExpiraEm!.Value - relogio.GetUtcNow().UtcDateTime).TotalSeconds);
        }
    }

    /// <summary>
    /// #3597: o replay devolvia o link gravado com validade fixa. Pedido cancelado porque o pagamento expirou libera a chave
    /// (só se o registro ainda aponta para ele: a tentativa concorrente que já trocou o registro não é apagada); recusa da
    /// loja ou cancelamento da equipe seguem no replay. Pedido vivo devolve o link e a validade da cobrança pendente atual.
    /// </summary>
    private async Task<CheckoutCriadoDto?> ReplayAsync(Guid chave, string hash, Guid empresaId, CheckoutCriadoDto replay, CancellationToken ct)
    {
        var pedido = await pedidos.GetByIdAsync(replay.PedidoId, ct);
        if (pedido is null || pedido.EmpresaId != empresaId) return replay;
        var doPedido = (await cobrancas.ListarDoPedidoAsync(empresaId, pedido.Id, ct))
            .Where(c => c.EmpresaId == empresaId && c.PedidoId == pedido.Id).ToList();
        if (pedido.Status == "cancelado" && pedido.MotivoRecusa is null
            && doPedido.Any(c => c.Status == StatusCobrancaPedido.Expirada) && doPedido.All(c => c.Status != StatusCobrancaPedido.Paga))
        {
            await registros.RemoverDoPedidoAsync(chave, hash, pedido.Id, ct);
            return await idempotencia.TentarReservarAsync(chave, hash, ct);
        }
        var agora = relogio.GetUtcNow().UtcDateTime;
        var atual = doPedido.LastOrDefault(c => c.EstaPendente && c.ExpiraEm > agora && c.LinkPagamento is not null);
        return atual is null ? replay with { ExpiresIn = 0 }
            : replay with { InitPointUrl = atual.LinkPagamento!, ExpiresIn = (int)(atual.ExpiraEm!.Value - agora).TotalSeconds };
    }

    private async Task RegistrarAsync(Guid chave, string hash, Guid pedidoId, string link, CancellationToken ct)
    {
        await idempotencia.RegistrarRespostaAsync(chave, hash, pedidoId, link, ct);
        await unitOfWork.CommitAsync();
    }

    private async Task VincularAsync(SessaoChatSite sessao, Conversa conversa, Guid pedidoId, CancellationToken ct)
    {
        var pedido = await pedidos.GetByIdComItensAsync(pedidoId, ct)
            ?? throw new InvalidOperationException("Pedido recém-criado não foi encontrado.");
        if (pedido.EmpresaId != sessao.EmpresaId || conversa.EmpresaId != sessao.EmpresaId)
            throw new InvalidOperationException("Pedido e conversa pertencem a lojas diferentes.");
        // Nota interna: contém o snapshot informado, mas não concede identidade nem expõe cadastro ao visitante.
        await conversaChat.RegistrarPedidoAsync(sessao.EmpresaId, conversa.Id, pedido.Id, NotaDoPedido(pedido),
            relogio.GetUtcNow().UtcDateTime, ct);
    }

    private async Task AvisarAsync(Guid empresaId, Guid conversaId, Guid pedidoId, CancellationToken ct)
    {
        try
        {
            var pedido = await pedidos.GetByIdComItensAsync(pedidoId, ct);
            if (pedido is null || pedido.EmpresaId != empresaId) return;
            await eventos.PublicarAsync(EventosOperacao.ConversaPedidoPelaPagina, empresaId,
                new ConversaPedidoPelaPaginaOperacao(conversaId, pedidoId, CodigoCurto.De(pedidoId), pedido.Total), ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Pedido {PedidoId} vinculado ao chat; aviso ao console falhou.", pedidoId);
        }
    }

    /// <summary>#1865: quantidade e total no formato brasileiro ("2 × Lasanha", "R$ 65,00"), não "2.000" e "65.00".</summary>
    public static string NotaDoPedido(Domain.Entities.Pedido pedido)
    {
        var linhas = string.Join("; ", pedido.Itens.Select(i => $"{i.Quantidade.ToString("0.###", Cultura.PtBr)} × {i.Nome}"));
        return $"Pedido do site #{CodigoCurto.De(pedido.Id)}: {linhas}. Total {pedido.Total.Valor.ToString("C", Cultura.PtBr)}. {pedido.Observacoes}".TrimEnd();
    }

    private async Task CheckpointAsync(SessaoChatSite sessao, Conversa conversa, Guid chave, string hash, Guid pedidoId, CancellationToken ct)
    {
        var registro = await registros.GetByKeyHashAsync(chave, hash, ct)
            ?? throw new InvalidOperationException("Reserva idempotente não encontrada.");
        registro.VincularPedidoEmProcessamento(pedidoId);
        await registros.UpdateAsync(registro, ct);
        await VincularAsync(sessao, conversa, pedidoId, ct);
    }

    private Func<CancellationToken, Task> TravaIdentidade(SessaoChatSite sessao, Conversa conversa)
    {
        var clienteId = conversa.ClienteId;
        var revisao = conversa.VinculoRevisao;
        return ct => conversaChat.TravarIdentidadePedidoAsync(sessao, conversa.Id, clienteId, revisao,
            relogio.GetUtcNow().UtcDateTime, ct);
    }

    private async Task LiberarFalhaConfirmadaAsync(Guid chave, string hash)
    {
        try
        {
            var registro = await registros.GetByKeyHashAsync(chave, hash, CancellationToken.None);
            if (registro?.FaturaId is { } id)
            {
                var pedido = await pedidos.GetByIdAsync(id, CancellationToken.None);
                if (pedido?.Status != "cancelado") return;
            }
            await registros.RemoverSemRespostaAsync(chave, hash, CancellationToken.None);
        }
        catch (Exception ex)
        {
            // A falha original é a que o cliente precisa ver; a chave presa fica registrada.
            logger.LogError(ex, "Checkout chave-nao-liberada chave={Chave}", chave);
        }
    }

    // Toda falha tenta soltar a chave (#1719): validação, cancelamento da requisição e erro de banco prendiam a
    // reserva e a repetição respondia "em andamento" sem fim. Pedido criado e ainda vivo conserva a reserva.
    private static bool FalhaRecuperavel(Exception ex) => ex is not (IdempotencyMismatchException or CheckoutEmAndamentoException);
}
