// Atendimento (ADR-0050, ADR-0051). Use case, ferramenta do agente e tratador de botão entram por
// convenção (ServiceCollectionExtensions.AtendimentoConvencao.cs, #1178): spec nova NÃO edita este
// arquivo para eles. Aqui fica só o que tem interface própria, outro ciclo de vida ou não é use case.

using EasyStock.Application.Ports.Output.Atendimento;
using EasyStock.Application.Services.Atendimento;
using EasyStock.Application.Services.Operacao;
using EasyStock.Application.UseCases.Atendimento;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace EasyStock.Application.DependencyInjection;

public static partial class ServiceCollectionExtensions
{
    /// <summary>Registra os UseCases do módulo de atendimento por WhatsApp.</summary>
    public static IServiceCollection AddEasyStockAtendimentoUseCases(this IServiceCollection services)
    {
        // SSE de operação (S18): no-op por padrão; a Api substitui pelo publisher sobre o broker.
        services.TryAddSingleton<IOperacaoEventPublisher, NoOpOperacaoEventPublisher>();
        // S48: link do cardápio com token da conversa e o pedido que volta do site por ele.
        services.AddScoped<LinkCardapioConversaService>();
        services.AddScoped<EnvioCardapioConversaService>(); // #3449: a ferramenta do agente e o pedido de cardápio dependem dele
        services.AddScoped<EasyStock.Application.Services.Pedidos.SaldoFinanceiroPedido>();
        services.AddScoped<ArmazenadorMidiaWhatsApp>();
        // #1398: transcrição de áudio, nula por padrão; a Infra troca pela Fireworks quando há chave.
        services.TryAddSingleton<EasyStock.Application.Ports.Output.Ai.ITranscritorAudio, TranscritorAudioNulo>();
        services.AddScoped<TranscricaoAudioWhatsApp>();
        services.AddScoped<ResolvedorCanal>();
        // S60: reserva por SMS, desligada por padrão; a Api liga só com chave e provedor real.
        services.TryAddSingleton(ReservaSmsOpcoes.Desligada);
        services.AddScoped<ReservaSmsAtendimento>();

        // S38: consentimento do cliente final por canal e opt-out por palavra.
        services.AddScoped<PoliticaEnvioCliente>();
        services.AddScoped<AvisoStatusPedidoCliente>(); // S13: aviso de status ao cliente
        services.AddScoped<CanhotoPedidoCliente>(); // #2937: canhoto em imagem no pagamento
        // #2007: o registro de pagamento (muitos hosts) só materializa o aviso no ramo do sinal manual.
        services.AddScoped(sp => new Lazy<AvisoStatusPedidoCliente>(() => sp.GetRequiredService<AvisoStatusPedidoCliente>()));
        // Quem cancela pedido cancela a corrida junto e precisa do gateway em todo host; a API registra o real (Lalamove) por cima.
        Microsoft.Extensions.DependencyInjection.Extensions.ServiceCollectionDescriptorExtensions.TryAddScoped<
            EasyStock.Application.Ports.Output.Integration.Logistica.ILogisticaGateway,
            EasyStock.Application.UseCases.Atendimento.Entregas.GatewayLogisticaIndisponivel>(services);
        services.AddScoped(sp => new Lazy<EasyStock.Application.UseCases.CancelarPedido.CancelarPedidoUseCase>(() => sp.GetRequiredService<EasyStock.Application.UseCases.CancelarPedido.CancelarPedidoUseCase>()));
        services.AddScoped<AvisoPedidoNaConversa>(); // #1991-1: o mesmo aviso no chat do site
        services.AddScoped<ResumoPedidoForaDaJanela>(); // #2871: resumo do pedido pela fila fora da janela de 24 h
        services.AddScoped<EnvioResumoPedido>(); // #3449: o resumo sai pelo código quando criar_pedido monta o pedido
        services.AddScoped<ConversaWhatsAppDoCliente>(); // #1408/#2871: conversa do WhatsApp com cliente cadastrado
        services.AddScoped<AvisoEquipeNoAparelho>(); // #1807: avisos do Balcão no aparelho (Web Push)
        services.AddScoped<OptOutPorPalavra>();
        services.AddScoped<RespostaSemIa>(); // #2885: saudação solta respondida sem o modelo
        services.AddScoped<SaudacaoAtendimento>();
        services.AddScoped<VigiaPonteWppConnect>(); // #3117: ponte conectada que não entrega ao webhook
        services.AddSingleton<MemoriaVigiaPonteWppConnect>();
        services.AddScoped<PerfilClienteWhatsApp>(); // #2155: nome, e-mail e localização no cadastro
        services.AddSingleton<JanelaFotoPerfilWhatsApp>(); // #2838: uma consulta da foto por cliente a cada 12 h

        // S42: variáveis e CRUDs agrupados (*UseCases, fora do sufixo da convenção).
        services.AddScoped<VariaveisAtendimento>();
        services.AddScoped<EasyStock.Application.UseCases.Atendimento.Automacoes.RespostasProntasUseCases>();
        services.AddScoped<EasyStock.Application.UseCases.Atendimento.Automacoes.ModelosMensagemLocaisUseCases>();
        services.AddScoped<EasyStock.Application.UseCases.Atendimento.Automacoes.AutomacoesUseCases>();

        // S54: caderno da loja para o agente.
        services.AddScoped<EasyStock.Application.UseCases.Atendimento.Caderno.CadernoUseCases>();

        // S06: agente de atendimento (LLM com ferramentas) e roteador de botões sem LLM.
        services.AddScoped<AgenteAtendimentoService>();
        // #2285: anti-loop de custo; o padrão (20 por hora) vale sem a chave na configuração.
        services.AddOptions<LimiteRespostasAgenteOptions>()
            .Configure<IConfiguration>((opcoes, configuracao) =>
            {
                if (int.TryParse(configuracao[LimiteRespostasAgenteOptions.ChaveMaximoPorHora], out var maximo))
                    opcoes.MaximoPorHora = maximo;
            });
        // #3068: prazo da equipe antes de o Assistente retomar; o padrão (300 s, #3412) vale sem a seção na configuração.
        services.AddOptions<RetomadaAssistenteOptions>()
            .Configure<IConfiguration>((opcoes, configuracao) => opcoes.Ler(configuracao));
        // #3291: prazo total das chamadas ao modelo em um turno; o padrão (180 s) vale sem a chave na configuração.
        services.AddOptions<PrazoDoTurnoAgenteOptions>()
            .Configure<IConfiguration>((opcoes, configuracao) => opcoes.Ler(configuracao));
        // S67: custo estimado do turno pela tabela Anthropic:Precos; sem a tabela, custo nulo.
        services.AddOptions<PrecosModelosAgenteOptions>()
            .Configure<IConfiguration>((opcoes, configuracao) => opcoes.Ler(configuracao));
        // S68: modelos que a loja pode escolher (Anthropic:ModelosAprovados), com o modelo atual em primeiro.
        services.AddOptions<ModelosAprovadosAgenteOptions>()
            .Configure<IConfiguration>((opcoes, configuracao) => opcoes.Ler(configuracao));
        services.AddScoped<IEscaladorConversa, EscalarConversaUseCase>(); // S07: Assumir + nota + Push + SSE

        services.AddScoped<RoteadorAcoesBotao>();
        services.AddScoped<ConfirmarEnderecoPendente>(); // S14

        // S26: avaliação de um toque (use case em UseCases.Storefront, fora da convenção do atendimento).
        services.AddScoped<EasyStock.Application.UseCases.Storefront.Avaliacao.RegistrarAvaliacaoSimplesUseCase>();

        // S31: interesse em item (use cases em UseCases.Campanhas, fora da convenção do atendimento).
        services.AddScoped<EasyStock.Application.UseCases.Campanhas.Interesse.RegistrarInteresseItemUseCase>();
        services.AddScoped<EasyStock.Application.UseCases.Campanhas.Interesse.ListarSugestoesInteresseUseCase>();
        services.AddScoped<EasyStock.Application.UseCases.Campanhas.Interesse.MarcarInteresseAtendidoUseCase>(); // #1228
        services.AddScoped<EasyStock.Application.UseCases.Campanhas.Interesse.ListarInteressesDoClienteUseCase>();
        services.AddScoped<EasyStock.Application.UseCases.Campanhas.Interesse.FecharInteressesDoPedidoUseCase>();

        // S36: chat do site (canal próprio, sem provedor externo)
        services.AddScoped<ICanalMensageria, CanalChatSite>();
        services.AddScoped<EasyStock.Application.UseCases.Atendimento.ChatSite.AcessoChatSite>();

        return services.AddAtendimentoPorConvencao();
    }
}
