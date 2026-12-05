using Microsoft.AspNetCore.Mvc.ApplicationModels;
using Microsoft.AspNetCore.Mvc.Authorization;

namespace EasyStock.Api.Authorization;

// Matriz única, aplicada além das policies de nível e das permissões finas já existentes.
// Exceções por ação evitam liberar pedidos/conversas só para ler o catálogo compartilhado.
public sealed class ModulosConvention : IApplicationModelConvention
{
    private static readonly Dictionary<string, Modulo[]> Mapa = CriarMapa();
    private static readonly HashSet<string> Transversais =
    [
        "Auth", "Notificacao", "Uploads", "PreferenciaMenu", "PwaPush", "FeatureFlags", "EntregasDemonstracao",
        "PainelDeck", "DeckMensagens", "Consentimentos", "ContatoUsuario", "ReportArtefatos",
        "AdminTenants", "AdminNotificacoes", "WebhookGateway", "WebhookPix",
        "Internal.NotificacoesJobs", "Webhooks.WebhookMensageriaMeta", "Webhooks.WebhookWhatsApp",
        "Webhooks.WebhookWhatsAppPlataforma", "Webhooks.WebhookWppConnect", "Webhooks.WebhookWaha", "Webhooks.WebhookLalamove",
        "Storefront.Agendamento", "Storefront.Auth", "Storefront.Avaliacao", "Storefront.CardapioConversa",
        "Storefront.ChatSite", "Storefront.ChatSiteMidia", "Storefront.Checkout", "Storefront.ComandaCliente", "Storefront.FotosCardapioPublicas",
        "Storefront.Frete", "Storefront.Menu", "Storefront.PedidosCliente",
        // O backup PWA usa o contrato próprio de dispositivo/loja, fora do shell do Console.
        "Mobile.DeviceBackup", "Mobile.DevicePairing", "Mobile.MobileBatches", "Mobile.MobileCalculadora",
        "Mobile.MobileCash", "Mobile.MobileClients", "Mobile.MobileDiagnostics", "Mobile.MobileDiagTrace",
        "Mobile.MobileEstoque", "Mobile.MobileOrders", "Mobile.MobileProducts", "Mobile.MobileQuickReports",
        "Mobile.MobileVendas", "Mobile.MobileVersion", "Mobile.Operation", "Mobile.Sync", "Mobile.LegacySnapshot",
        "Mobile.PushReceipts", "Mobile.MobileImpressao", "Mobile.LegacyCashClosings", "Mobile.MobileCanhotoCliente",
        // #3638: cópia do perfil de impressora entre aparelhos da loja, no mesmo contrato de dispositivo do backup.
        "Mobile.MobileCopiaImpressoras"
    ];
    private static readonly HashSet<string> Bastidor =
    [
        "Financeiro", "ContasAPagar", "ContasAReceber", "CategoriasFinanceiras", "CentrosCusto",
        "Fornecedor", "Analytics", "Reports", "Relatorios", "Inteligencia", "InteligenciaLojas", "EntityAudit"
    ];

    public static string Chave(Type tipo) => tipo.FullName!
        .Replace("EasyStock.Api.Mobile.Controllers.", "Mobile.")
        .Replace("EasyStock.Api.Controllers.", "")[..^"Controller".Length];

    public static bool Classificado(Type tipo) =>
        Mapa.ContainsKey(Chave(tipo)) || Transversais.Contains(Chave(tipo)) || Bastidor.Contains(Chave(tipo));

    public static Modulo[]? ModulosDe(Type tipo, string acao)
    {
        var chave = Chave(tipo);
        if (chave == "AtendimentoComanda" && acao == "Cardapio")
            return [Modulo.Cardapio, Modulo.Producao, Modulo.Atendimento, Modulo.Cozinha];
        if (chave == "Kds" && acao == "GetPedidos") return [Modulo.Cozinha, Modulo.Entregas];
        if (chave == "AtendimentoLogistica" && acao == "Pagar") return [Modulo.Caixa];
        // Upload transversal, menos a foto do produto: é edição de cardápio, como /api/produtos/{id}/fotos.
        if (chave == "Uploads" && acao == "UploadFotoProduto") return [Modulo.Cardapio];
        // #2199: quem imprime lê a regra da loja; só Configurações grava.
        if (chave == "LojaImpressao" && acao == "Obter")
            return [Modulo.Configuracoes, Modulo.Producao, Modulo.Atendimento, Modulo.Caixa, Modulo.Cozinha, Modulo.Entregas];
        // #2233: quem escolhe a forma de pagamento lê se a loja tem Pix direto (mascarado); só Configurações grava.
        if (chave == "LojaPix" && acao is "Obter" or "Disponivel")
            return [Modulo.Configuracoes, Modulo.Atendimento, Modulo.Caixa, Modulo.Entregas];
        if (EscritaGestaoMobile.TryGetValue((chave, acao), out var mobile)) return mobile;
        return Mapa.GetValueOrDefault(chave);
    }

    // #2448: a escrita da gestão mobile leva ao ERP o mesmo que a ação web equivalente, então exige o mesmo módulo.
    // Leitura e rotas do aparelho pareado seguem transversais.
    private static readonly Dictionary<(string Controller, string Acao), Modulo[]> EscritaGestaoMobile = new()
    {
        [("Mobile.MobileCash", "Promover")] = [Modulo.Caixa],
        [("Mobile.MobileCash", "Unlink")] = [Modulo.Caixa],
        [("Mobile.MobileProducts", "Approve")] = [Modulo.Cardapio],
        [("Mobile.MobileProducts", "Link")] = [Modulo.Cardapio],
        [("Mobile.MobileProducts", "Unlink")] = [Modulo.Cardapio],
        [("Mobile.MobileProducts", "ReconcileStock")] = [Modulo.Producao],
        [("Mobile.MobileOrders", "Link")] = [Modulo.Atendimento],
        [("Mobile.MobileOrders", "Unlink")] = [Modulo.Atendimento],
        [("Mobile.MobileOrders", "BackfillVendas")] = [Modulo.Caixa],
        [("Mobile.MobileBatches", "Link")] = [Modulo.Producao],
        [("Mobile.MobileBatches", "Unlink")] = [Modulo.Producao],
        [("Mobile.MobileClients", "Link")] = [Modulo.Atendimento],
        [("Mobile.MobileClients", "Unlink")] = [Modulo.Atendimento],
        [("Mobile.MobileCalculadora", "CriarCompra")] = [Modulo.Producao],
    };

    public void Apply(ApplicationModel application)
    {
        foreach (var controller in application.Controllers)
        {
            var tipo = controller.ControllerType.AsType();
            if (!Classificado(tipo))
                throw new InvalidOperationException($"Controller sem classificação de módulo: {tipo.FullName}");
            foreach (var action in controller.Actions)
            {
                var modulos = ModulosDe(tipo, action.ActionMethod.Name);
                if (modulos is null) continue;
                var requisito = new ModuloRequirement(modulos)
                {
                    AceitaBridge = Chave(tipo) is "Impressao" or "PedidoImpresso"
                };
                action.Filters.Add(new AuthorizeFilter(new AuthorizationPolicyBuilder()
                    .RequireAuthenticatedUser().AddRequirements(requisito).Build()));
            }
        }
    }

    private static Dictionary<string, Modulo[]> CriarMapa()
    {
        var mapa = new Dictionary<string, Modulo[]>();
        void Associar(Modulo modulo, params string[] controllers)
        {
            foreach (var controller in controllers) mapa.Add(controller, [modulo]);
        }
        Associar(Modulo.Cardapio, "Acervo", "Produto", "ProdutosDesempenho", "Categoria", "IaAutoPreenchimento", "AtendimentoItensCardapio",
            "AtendimentoSecoesCardapio", "Storefront.TenantVitrineCardapio");
        Associar(Modulo.Producao, "Producao", "ProdutoComposicao", "Lotes", "ItemEstoque", "Movimentacao",
            "EstoqueDesacertos", "ListasCompras", "EtiquetaTemplates", "EtiquetasPdf", "AtendimentoProducao", "AtendimentoProducaoPesquisa");
        Associar(Modulo.Atendimento, "AtendimentoAtendentes", "AtendimentoCaderno", "AtendimentoAssistente",
            "AtendimentoAvisos", "AtendimentoComanda", "AtendimentoComandasCliente", "AtendimentoConfiguracao", "AtendimentoConsentimentos", "AtendimentoConversas",
            "AtendimentoAutomacoes", "AtendimentoEsteira", "AtendimentoExpediente", "AtendimentoMensagensProgramadas",
            "AtendimentoLembretes", "AtendimentoModelosLocais", "AtendimentoRespostasProntas","Clientes", "ClientesFoto", "ClientesFrete", "ClientesViagem", "ClientesCrm", "ClienteInteresses",
            "Ocorrencias", "Pedidos", "PedidosCobranca", "PedidosResumo", "PedidoReciboCliente");
        Associar(Modulo.Atendimento, "AtendimentoVinculoCliente");
        Associar(Modulo.Caixa, "CadastrosFinanceiros");
        Associar(Modulo.Cozinha, "Kds");
        Associar(Modulo.Caixa, "Caixa", "Venda");
        Associar(Modulo.Campanhas, "Campanhas", "CampanhasSugestoes");
        Associar(Modulo.Configuracoes, "Usuario", "Configuracoes", "Loja", "LojaImpressao", "LojaPix", "NotificacoesConfiguracao",
            "Integracoes", "IntegracoesWhatsApp", "IntegracoesWppConnect", "IntegracoesEmail", "Storefront.StorefrontConfiguracao", "ConfiguracaoInicial");
        Associar(Modulo.Entregas, "AtendimentoEntregadores", "AtendimentoViagens", "AtendimentoAgenda", "AtendimentoRelatoriosEntrega", "AtendimentoCorridas", "AtendimentoRelatorioCustoDeEntrega",
            "Storefront.TenantVitrineEntrega");
        mapa.Add("Storefront.AprovacaoPedido", [Modulo.Atendimento, Modulo.Entregas]);
        mapa.Add("PedidoJanela", [Modulo.Atendimento, Modulo.Entregas]);
        mapa.Add("PedidoConfirmacaoCliente", [Modulo.Atendimento, Modulo.Entregas]); // #2096
        mapa.Add("AtendimentoLogistica", [Modulo.Atendimento, Modulo.Entregas]);
        mapa.Add("AtendimentoCardapioDoDia", [Modulo.Cardapio, Modulo.Producao, Modulo.Atendimento]);
        mapa.Add("OperacaoEventos", [Modulo.Atendimento, Modulo.Cozinha, Modulo.Entregas]);
        mapa.Add("Impressao", [Modulo.Atendimento, Modulo.Cozinha, Modulo.Entregas]);
        mapa.Add("PedidoImpresso", [Modulo.Atendimento, Modulo.Cozinha, Modulo.Entregas]);
        mapa.Add("DocumentosImpressos", [Modulo.Atendimento, Modulo.Cozinha, Modulo.Entregas]);
        return mapa;
    }
}
