using System.Globalization;
using EasyStock.Application.Ports.Output.Atendimento;
using EasyStock.Application.Ports.Output.Pdf;
using EasyStock.Application.Ports.Output.Persistence.Atendimento;
using EasyStock.Application.Ports.Output.Persistence.Pagamentos;
using EasyStock.Application.Ports.Output.Persistence.Storefront;
using EasyStock.Application.Services.Atendimento;
using EasyStock.Application.Services.Pedidos;
using EasyStock.Domain.Entities.Atendimento;
using EasyStock.Domain.Enums.Atendimento;
using EasyStock.Domain.Sales;
using Microsoft.Extensions.Configuration;
using ClienteEntity = EasyStock.Domain.Entities.Cliente;

namespace EasyStock.Application.UseCases.Atendimento.Avisos;

/// <summary>Resposta do envio. <c>Situacao</c>: enviado, na_fila, ja_enviado, em_andamento ou incerto.</summary>
public sealed record ReciboClienteResult(string Situacao, bool PdfEnviado, Guid? ConversaId);

/// <summary>Recibo que não sai: o código estável que o console lê e a frase com o motivo.</summary>
public sealed class ReciboClienteRecusadoException(string codigo, string mensagem) : Exception(mensagem)
{
    public const string CanalIndisponivel = "canal_indisponivel";

    public string Codigo => codigo;
}

/// <summary>
/// #3538 (C1): manda ao cliente o recibo do pedido (PDF com legenda) pelo WhatsApp, uma vez só. A reserva é um
/// <see cref="PedidoEvento"/> gravado com o pedido travado: falha definitiva troca o tipo e libera; envio incerto fica.
/// No canal oficial fora da janela de 24 h, o aviso vai pela fila, no modelo aprovado.
/// </summary>
public sealed class EnviarReciboClienteUseCase(
    IPedidoRepository pedidos,
    IPedidoStorefrontRepository travaDoPedido,
    IClienteRepository clientes,
    ICobrancaPedidoRepository cobrancas,
    IVagaOcupadaRepository vagas,
    IStorefrontRepository storefronts,
    IEmpresaRepository empresas,
    IConversaRepository conversas,
    SaldoFinanceiroPedido saldos,
    PoliticaEnvioCliente politica,
    ConversaWhatsAppDoCliente conversaDoCliente,
    ResolvedorCanal canais,
    IUnitOfWork unitOfWork,
    IConfiguration configuration,
    TimeProvider relogio,
    ILogger<EnviarReciboClienteUseCase> logger,
    PublicadorDocumentoPedido? documentos = null,
    IRemetenteWhatsApp? remetente = null,
    IOperacaoEventPublisher? eventos = null)
{
    private const string Marco = "recibo_cliente";
    private const string MarcoLiberado = "recibo_cliente_falhou";

    // O estado da reserva é o texto do evento, que a equipe também lê no histórico do pedido.
    private const string EmEnvio = "Recibo ao cliente em envio.";
    private const string EnviadoEmPdf = "Recibo enviado ao cliente em PDF.";
    private const string EnviadoEmTexto = "Recibo enviado ao cliente em texto, sem o PDF.";
    /// <summary>Só em recibo antigo: hoje, fora da janela de 24 h, o canal oficial recusa.</summary>
    private const string NaFila = "Recibo na fila de avisos (fora da janela de 24 h).";
    private const string Incerto = "Recibo com envio incerto: não será repetido.";

    private static readonly TimeSpan PrazoDoEnvio = TimeSpan.FromMinutes(5);

    /// <returns>Nulo quando o pedido não existe nesta empresa.</returns>
    public async Task<ReciboClienteResult?> ExecuteAsync(Guid empresaId, Guid pedidoId, Guid usuarioId, CancellationToken ct = default)
    {
        UseCaseGuards.EnsureEmpresaId(empresaId);
        var pedido = await pedidos.GetByIdWithDetailsAsync(empresaId, pedidoId);
        if (pedido is null || pedido.EmpresaId != empresaId) return null;
        if (pedido.StatusEnum == StatusPedido.Cancelado)
            throw Recusa("pedido_cancelado", "Pedido cancelado não tem recibo.");
        if (pedido.StatusEnum == StatusPedido.Rascunho)
            throw Recusa("pedido_rascunho", "Pedido em rascunho não tem recibo. Conclua o pedido antes de enviar.");

        var cliente = pedido.ClienteId is { } clienteId ? await clientes.GetByIdAsync(empresaId, clienteId) : null;
        // Antes das demais conferências: o clique repetido só ouve o que já aconteceu e não abre conversa.
        if (await AnteriorAsync(pedidoId, conversaId: null) is { } feito)
        {
            var aberta = cliente is null ? null
                : await conversas.ObterAbertaPorClienteNoCanalAsync(empresaId, cliente.Id, CanalConversa.WhatsApp, ct);
            return feito with { ConversaId = aberta?.Id };
        }

        var contato = Contato(cliente, empresaId);
        if (!await politica.PodeEnviarAsync(empresaId, cliente!.Id, CanalConversa.WhatsApp, FinalidadeContato.Transacional, ct))
            throw Recusa("whatsapp_revogado", "O cliente pediu para não receber mensagens no WhatsApp.");

        var aReceber = await saldos.AReceberAsync(pedido, ct);
        if (aReceber > 0m
            && (await cobrancas.ListarDoPedidoAsync(empresaId, pedidoId, ct)).Any(c => c.EstaPendente && c.EhOnline))
            throw Recusa("pagamento_pendente", "O pagamento online está pendente: o link vai no resumo do pedido.");

        // O canal oficial só aceita texto até 24 h da última mensagem do cliente; a ponte (sem modelo ou sessão web) manda
        // direto. Confere antes de abrir a conversa: recibo recusado não deixa uma vazia.
        var canal = canais.Obter(CanalConversa.WhatsApp);
        if (canal is not ICanalSemModeloAprovado
            && (remetente is null || await remetente.ObterSessaoWebAsync(ct) is null)
            && (await conversas.ObterAbertaPorContatoAsync(empresaId, CanalConversa.WhatsApp, contato, ct))?.DentroDaJanela(Agora()) != true)
            throw Recusa(ReciboClienteRecusadoException.CanalIndisponivel, "Fora da janela de 24 h o recibo não sai: peça para o cliente escrever primeiro.");

        Conversa conversa;
        try
        {
            conversa = await conversaDoCliente.AbrirOuReaproveitarAsync(empresaId, cliente, contato, ct);
        }
        catch (RegraDeDominioVioladaException ex)
        {
            throw Recusa("celular_de_outro_cliente", ex.Message);
        }

        var resumo = await ResumoAsync(pedido, aReceber, ct);
        PedidoEvento? reserva = null;
        var anterior = await unitOfWork.ExecuteInTransactionSemRetryAsync<ReciboClienteResult?>(async token =>
        {
            // Com o pedido travado, o clique duplo espera aqui e já encontra a reserva do primeiro.
            await travaDoPedido.GetForUpdateAsync(empresaId, pedidoId, token);
            if (await AnteriorAsync(pedidoId, conversa.Id) is { } jaReservado) return jaReservado;

            reserva = new PedidoEvento
            {
                Id = Guid.NewGuid(), PedidoId = pedidoId, Tipo = Marco, OcorridoEm = Agora(), Origem = "console",
                UsuarioId = usuarioId, Detalhes = EmEnvio,
            };
            await pedidos.AddEventoAsync(reserva);
            await unitOfWork.CommitAsync();
            return null;
        }, ct);

        if (anterior is not null) return anterior;
        var legenda = Legenda(NomesDeContato.PrimeiroNome(cliente.Nome), resumo);
        return await MandarAsync(conversa, canal, resumo, legenda, reserva!, usuarioId, ct);
    }

    private async Task<ReciboClienteResult> MandarAsync(
        Conversa conversa, ICanalMensageria canal, ResumoPedidoDto resumo, string legenda, PedidoEvento reserva,
        Guid usuarioId, CancellationToken ct)
    {
        var pdf = await PublicarPdfAsync(conversa.EmpresaId, resumo, ct);
        string externoId;
        try
        {
            externoId = pdf is null
                ? await canal.EnviarTextoAsync(conversa.ContatoIdExterno, legenda, ct)
                : await canal.EnviarDocumentoAsync(conversa.ContatoIdExterno, pdf.Url, pdf.NomeArquivo, legenda, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogWarning("Recibo do pedido {PedidoId} sem confirmação do canal: {Erro}", reserva.PedidoId, ex.GetType().Name);
            if (ClassificadorFalhaEnvio.Classificar(ex) == TipoFalhaEnvio.Incerta)
            {
                reserva.Detalhes = Incerto;
                await unitOfWork.CommitAsync();
                return new("incerto", false, conversa.Id);
            }

            reserva.Tipo = MarcoLiberado;
            reserva.Detalhes = $"Recibo não enviado ao cliente. {ClassificadorFalhaEnvio.Motivo(ex)}";
            await unitOfWork.CommitAsync();
            throw Recusa(ReciboClienteRecusadoException.CanalIndisponivel, "O WhatsApp não aceitou o recibo. Tente de novo.");
        }

        // O recibo já saiu: o registro não depende da requisição nem lança, para ninguém mandar o segundo.
        try
        {
            reserva.Detalhes = pdf is null ? EnviadoEmTexto : EnviadoEmPdf;
            await unitOfWork.CommitAsync();
            var agora = Agora();
            var mensagem = Mensagem.Saida(conversa.EmpresaId, conversa.Id, AutorMensagem.Dona, agora,
                pdf is null ? TipoConteudoMensagem.Texto : TipoConteudoMensagem.Documento, legenda, externoId);
            // #3815: o eco do recibo pode ter chegado antes; a linha dele recebe o autor do console, sob a trava da conversa.
            await unitOfWork.GravarSaidasAposEnvioAsync(conversas, conversa, [AvisoCobrancaConversa.Assinada(mensagem, usuarioId)],
                agora, CancellationToken.None, eventos: eventos);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Recibo do pedido {PedidoId} enviado, mas o registro não foi gravado", reserva.PedidoId);
            unitOfWork.DescartarAlteracoesPendentes();
        }

        return new("enviado", pdf is not null, conversa.Id);
    }

    private async Task<ReciboClienteResult?> AnteriorAsync(Guid pedidoId, Guid? conversaId)
    {
        var eventos = await pedidos.GetEventosAsync(pedidoId, int.MaxValue);
        if (eventos.FirstOrDefault(e => e.Tipo == Marco) is not { } reserva) return null;
        var situacao = reserva.Detalhes switch
        {
            NaFila => "na_fila",
            Incerto => "incerto",
            // Parada em envio além do prazo é processo que caiu no meio: pode ter saído.
            EmEnvio => Agora() - reserva.OcorridoEm < PrazoDoEnvio ? "em_andamento" : "incerto",
            _ => "ja_enviado",
        };
        return new(situacao, reserva.Detalhes == EnviadoEmPdf, conversaId);
    }

    private async Task<ResumoPedidoDto> ResumoAsync(Domain.Entities.Pedido pedido, decimal aReceber, CancellationToken ct)
    {
        var loja = await NomeDaLojaAsync(pedido.EmpresaId, ct);
        var resumo = ResumoPedidoAtendimento.Montar(pedido, loja, pago: aReceber <= 0m)
            with { SituacaoPagamento = new SituacaoPagamentoDto(aReceber) };
        var ocupadas = await vagas.GetByPedidoIdsAsync(pedido.EmpresaId, [pedido.Id], ct);
        return ocupadas.TryGetValue(pedido.Id, out var ocupada)
            ? resumo with
            {
                Entrega = $"{ocupada.Vaga.DataEntrega.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture)}, {ocupada.Janela.Label}",
            }
            : resumo;
    }

    /// <summary>Quem assina o recibo, com a reserva dos impressos: vitrine, nome fantasia, nome da empresa.</summary>
    private async Task<string?> NomeDaLojaAsync(Guid empresaId, CancellationToken ct)
    {
        var vitrine = (await storefronts.GetByEmpresaAsync(empresaId, ct))?.TituloPublico;
        if (!string.IsNullOrWhiteSpace(vitrine)) return vitrine.Trim();
        var empresa = await empresas.GetByIdAsync(empresaId);
        var nome = string.IsNullOrWhiteSpace(empresa?.NomeFantasia) ? empresa?.Nome : empresa.NomeFantasia;
        return nome?.Trim();
    }

    private async Task<DocumentoPublicado?> PublicarPdfAsync(Guid empresaId, ResumoPedidoDto resumo, CancellationToken ct)
    {
        if (documentos is null || !PublicadorDocumentoPedido.PdfLigado(configuration)) return null;
        try
        {
            return await documentos.PublicarComprovanteAsync(empresaId, resumo, pagoEm: null, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "PDF do recibo {Codigo} não saiu; segue o texto", resumo.Codigo);
            return null;
        }
    }

    private static string Contato(ClienteEntity? cliente, Guid empresaId)
    {
        if (cliente is { Bloqueado: true } or { Ativo: false })
            throw Recusa("cliente_bloqueado", "Cliente bloqueado ou desativado: ajuste o cadastro na Ficha.");
        try
        {
            return ConversaWhatsAppDoCliente.ContatoDoCliente(cliente, empresaId);
        }
        catch (UseCaseValidationException ex)
        {
            throw Recusa("sem_celular", ex.Message);
        }
    }

    private static string Legenda(string? nome, ResumoPedidoDto resumo) => string.Join('\n',
    [
        $"{(nome is null ? "Olá" : $"Olá, {nome}")}! {Apresentacao(resumo)}Este é o recibo do seu pedido {resumo.Codigo}.",
        .. Dados(resumo),
        "Obrigada pelo pedido!",
    ]);

    // "da loja" serve a qualquer nome; sem nome, a mensagem não assina por ninguém.
    private static string Apresentacao(ResumoPedidoDto resumo) =>
        string.IsNullOrWhiteSpace(resumo.NomeLoja) ? string.Empty : $"Aqui é da loja {resumo.NomeLoja}. ";

    // O modelo aprovado já abre com o nome e o número; o parâmetro da Meta não aceita quebra de linha.
    private static string EmUmaLinha(ResumoPedidoDto resumo) => ResumoPedidoConversa.EmUmaLinha(string.Join('\n',
    [
        string.IsNullOrWhiteSpace(resumo.NomeLoja)
            ? $"Segue o recibo do pedido {resumo.Codigo}."
            : $"Aqui é da loja {resumo.NomeLoja}, com o recibo do pedido {resumo.Codigo}.",
        .. Dados(resumo),
        "Obrigada pelo pedido!",
    ]));

    private static string[] Dados(ResumoPedidoDto resumo) =>
    [
        $"Entrega: {resumo.Entrega}.",
        $"Total: {ResumoPedidoAtendimento.Reais(resumo.Total)}.",
        resumo.SituacaoPagamento is { Quitado: false } saldo
            ? $"Pagamento: {ResumoPedidoAtendimento.Reais(saldo.AReceber)} a pagar na entrega."
            : "Pagamento: confirmado.",
    ];

    private DateTime Agora() => relogio.GetUtcNow().UtcDateTime;

    private static ReciboClienteRecusadoException Recusa(string codigo, string mensagem) => new(codigo, mensagem);
}
