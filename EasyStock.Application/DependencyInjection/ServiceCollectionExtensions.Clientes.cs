// Camada de Clientes
// Registra UseCases relacionados a: CRUD de clientes, endereços, telefones, documentos

using Microsoft.Extensions.DependencyInjection;
using EasyStock.Application.UseCases.CriarCliente;
using EasyStock.Application.UseCases.AtualizarCliente;
using EasyStock.Application.UseCases.ListarClientes;
using EasyStock.Application.UseCases.BuscarCliente;
using EasyStock.Application.UseCases.DesativarCliente;
using EasyStock.Application.UseCases.ReativarCliente;
using EasyStock.Application.UseCases.AdicionarClienteEndereco;
using EasyStock.Application.UseCases.RemoverClienteEndereco;
using EasyStock.Application.UseCases.AdicionarClienteTelefone;
using EasyStock.Application.UseCases.RemoverClienteTelefone;
using EasyStock.Application.UseCases.AdicionarClienteDocumento;
using EasyStock.Application.UseCases.RemoverClienteDocumento;
using EasyStock.Application.UseCases.ObterClienteDetalhes;
using EasyStock.Application.UseCases.ClienteCrm;
using EasyStock.Application.Services.Campanhas;
using EasyStock.Application.UseCases.Campanhas;
using EasyStock.Application.UseCases.Cliente.Dossie;
using EasyStock.Application.UseCases.Cliente.Foto;

namespace EasyStock.Application.DependencyInjection;

/// <summary>
/// Extensão de ServiceCollection para registrar UseCases de Clientes.
/// Faz parte da divisão de responsabilidades do ServiceCollectionExtensions.
/// </summary>
public static partial class ServiceCollectionExtensions
{
    /// <summary>
    /// Registra todos os UseCases de gerenciamento de clientes e seus dados de contato.
    /// </summary>
    public static IServiceCollection AddEasyStockClienteUseCases(this IServiceCollection services)
    {
        // CRUD de clientes
        services.AddScoped<CriarClienteUseCase>();
        services.AddScoped<AtualizarClienteUseCase>();
        services.AddScoped<ListarClientesUseCase>();
        services.AddScoped<BuscarClienteUseCase>();
        services.AddScoped<ObterClienteDetalhesUseCase>();
        services.AddScoped<ClienteFotoUseCase>();
        services.AddScoped<DesativarClienteUseCase>();
        services.AddScoped<ReativarClienteUseCase>();

        // Gerenciamento de endereços
        services.AddScoped<AdicionarClienteEnderecoUseCase>();
        services.AddScoped<RemoverClienteEnderecoUseCase>();

        // Gerenciamento de telefones
        services.AddScoped<AdicionarClienteTelefoneUseCase>();
        services.AddScoped<RemoverClienteTelefoneUseCase>();

        // Gerenciamento de documentos (CPF, CNPJ, RG, etc)
        services.AddScoped<AdicionarClienteDocumentoUseCase>();
        services.AddScoped<RemoverClienteDocumentoUseCase>();

        // CRM leve (S24): tags, notas internas, bloqueio e preferências
        services.AddScoped<ListarTagsClienteUseCase>();
        services.AddScoped<AdicionarTagClienteUseCase>();
        services.AddScoped<RemoverTagClienteUseCase>();
        services.AddScoped<ListarNotasClienteUseCase>();
        services.AddScoped<AdicionarNotaClienteUseCase>();
        services.AddScoped<AdicionarNotaConversaUseCase>();
        services.AddScoped<DefinirBloqueioClienteUseCase>();
        services.AddScoped<DefinirPreferenciasClienteUseCase>();

        // Campanhas (S28): cadastro, agendamento e cancelamento
        services.AddScoped<CriarCampanhaUseCase>();
        services.AddScoped<AtualizarCampanhaUseCase>();
        services.AddScoped<ObterCampanhaUseCase>();
        services.AddScoped<ListarCampanhasUseCase>();
        services.AddScoped<CancelarCampanhaUseCase>();
        // Público, exclusões e limite semanal (S29)
        services.AddScoped<CalcularPublicoCampanhaUseCase>();
        services.AddScoped<ListarDestinatariosCampanhaUseCase>();
        // Disparo, ondas, encerramento, lembrete e atribuição do pedido (S30)
        services.AddScoped<EnfileiradorMensagensCampanha>();
        services.AddScoped<AtribuicaoPedidoCampanha>();
        services.AddScoped<DispararOndaCampanhaUseCase>();
        services.AddScoped<ProcessarCampanhaUseCase>();
        // Dossiê do cliente ao lado da conversa (S25)
        services.AddScoped<ObterDossieClienteUseCase>();

        return services;
    }
}
