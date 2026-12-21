// Atendimento (ADR-0050, ADR-0051). Use case entra por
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
        services.AddScoped<EasyStock.Application.Services.Pedidos.SaldoFinanceiroPedido>();
        services.AddScoped<ArmazenadorMidiaWhatsApp>();
        services.AddScoped<LembreteDeLojaFechada>(); // #3683: lembrete interno da abertura quando o cliente escreve com a loja fechada
        // #1398: transcrição de áudio, nula por padrão; a Infra troca pelo faster-whisper quando configurado.
        services.TryAddSingleton<EasyStock.Application.Ports.Output.Ai.ITranscritorAudio, TranscritorAudioNulo>();
        services.AddScoped<TranscricaoAudioWhatsApp>();
        services.AddScoped<ResolvedorCanal>();
        // S60: reserva por SMS, desligada por padrão; a Api liga só com chave e provedor real.
        services.TryAddSingleton(ReservaSmsOpcoes.Desligada);
        services.AddScoped<ReservaSmsAtendimento>();

        // S38: consentimento do cliente final por canal e opt-out por palavra.
        services.AddScoped<PoliticaEnvioCliente>();
        services.AddScoped<CanhotoPedidoCliente>(); // #2937: canhoto em imagem no pagamento
        // Quem cancela pedido cancela a corrida junto e precisa do gateway em todo host; a API registra o real (Lalamove) por cima.
        Microsoft.Extensions.DependencyInjection.Extensions.ServiceCollectionDescriptorExtensions.TryAddScoped<
            EasyStock.Application.Ports.Output.Integration.Logistica.ILogisticaGateway,
            EasyStock.Application.UseCases.Atendimento.Entregas.GatewayLogisticaIndisponivel>(services);
        services.AddScoped(sp => new Lazy<EasyStock.Application.UseCases.CancelarPedido.CancelarPedidoUseCase>(() => sp.GetRequiredService<EasyStock.Application.UseCases.CancelarPedido.CancelarPedidoUseCase>()));
        services.AddScoped<ConversaWhatsAppDoCliente>(); // #1408/#2871: conversa do WhatsApp com cliente cadastrado
        services.AddScoped<AvisoEquipeNoAparelho>(); // #1807: avisos do Balcão no aparelho (Web Push)
        services.AddScoped<OptOutPorPalavra>();
        services.AddScoped<VigiaPonteWppConnect>(); // #3117: ponte conectada que não entrega ao webhook
        services.AddSingleton<MemoriaVigiaPonteWppConnect>();
        services.AddScoped<PerfilClienteWhatsApp>(); // #2155: nome, e-mail e localização no cadastro
        services.AddSingleton<JanelaFotoPerfilWhatsApp>(); // #2838: uma consulta da foto por cliente a cada 12 h

        // S42: variáveis e CRUDs agrupados (*UseCases, fora do sufixo da convenção).
        services.AddScoped<VariaveisAtendimento>();
        services.AddScoped<EasyStock.Application.UseCases.Atendimento.Mensagens.RespostasProntasUseCases>();
        services.AddScoped<EasyStock.Application.UseCases.Atendimento.Mensagens.ModelosMensagemLocaisUseCases>();

        // Custo estimado das chamadas de IA pela tabela Anthropic:Precos; sem a tabela, custo nulo.
        services.AddOptions<PrecosModelosAgenteOptions>()
            .Configure<IConfiguration>((opcoes, configuracao) => opcoes.Ler(configuracao));
        services.AddScoped<IEscaladorConversa, EscalarConversaUseCase>(); // S07: Assumir + nota + Push + SSE
        services.AddScoped<EasyStock.Application.Services.Atendimento.Assistente.IConsultasAssistente, EasyStock.Application.Services.Atendimento.Assistente.ConsultasAssistente>(); // #3900
        services.AddScoped<EasyStock.Application.Services.Atendimento.Assistente.FabricaFerramentasAssistenteSombra>(); // #3900: modo sombra
        services.AddScoped<EasyStock.Application.Services.Atendimento.Assistente.LacoAssistente>(); // #3900: laço de tool use do turno
        services.AddScoped<EasyStock.Application.UseCases.Atendimento.Assistente.ExecutarTurnoAssistenteUseCase>(); // #3900: turno rodado pelo Worker

        services.AddScoped<EasyStock.Application.UseCases.Atendimento.Assistente.ObterRascunhoAssistenteUseCase>(); // #3900: rascunho para a dona ver
        services.AddScoped<EasyStock.Application.UseCases.Atendimento.Assistente.DescartarRascunhoAssistenteUseCase>(); // #3900: dona descarta o rascunho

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
