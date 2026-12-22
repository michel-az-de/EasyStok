using EasyStock.Application.Ports.Output.Persistence.Atendimento;
using EasyStock.Application.Ports.Output.Persistence.Storefront;
using EasyStock.Application.Services.Atendimento;
using EasyStock.Domain.Entities.Storefront;
using ClienteEntity = EasyStock.Domain.Entities.Cliente;

namespace EasyStock.Application.UseCases.Atendimento;

/// <param name="WaId">Dígitos E.164 sem <c>+</c>, como a Meta entrega em <c>contacts[].wa_id</c>.</param>
/// <param name="NomePerfil">Nome do perfil do WhatsApp; vira o nome do cadastro quando o contato é novo.</param>
/// <param name="HonrarDecisaoDaEquipe">#2492: só o webhook do WhatsApp liga. Aplica a correção que a equipe fez
/// numa conversa anterior deste telefone. Quem prova identidade (OTP, cadastro pela equipe) não passa por ela.</param>
public sealed record IdentificarClientePorTelefoneInput(Guid EmpresaId, string WaId, string? NomePerfil,
    bool ReutilizarCadastro = true, bool HonrarDecisaoDaEquipe = false);

/// <param name="EhLead">Ainda não gerou pedido que faça dele cliente (<c>RegraDeCliente</c>, #3538), RN-03.</param>
/// <param name="EhNovo">O cadastro foi criado agora, nesta identificação.</param>
public sealed record IdentificacaoCliente(ClienteEntity? Cliente, bool EhLead, bool EhNovo)
{
    public bool IdentidadePendente => Cliente is null;
}

public sealed class TelefoneCompartilhadoException() : RegraDeDominioVioladaException(
    "Este telefone está em mais de um cadastro. Confira a pessoa e escolha explicitamente no Atendimento.");

public sealed class TelefoneExigeVerificacaoException() : Exception(
    "Para continuar com este telefone, confirme o código enviado pelo WhatsApp. Sua seleção está salva.");

/// <summary>
/// RN-02 e RN-03 (S05): acha o <see cref="ClienteEntity"/> do contato pelo telefone ou cria o lead.
/// Procura, nesta ordem, pelo <c>TelefoneHash</c> (preenchido pelo OTP do storefront) e pelo
/// telefone do cadastro em E.164, com o DDI sem <c>+</c> e em dígitos nacionais; achado pelo telefone,
/// ganha o <c>TelefoneHash</c> que faltar. Não faz commit: participa da unidade
/// de trabalho do chamador, para o cliente novo e a conversa que o referencia nascerem juntos.
/// </summary>
public sealed class IdentificarClientePorTelefoneUseCase(
    IClienteRepository clienteRepository,
    IClienteStorefrontRepository clienteStorefrontRepository,
    IVinculoClienteConversaRepository vinculos,
    ILogger<IdentificarClientePorTelefoneUseCase> logger)
{
    /// <summary>Nome do lead quando o perfil do WhatsApp não traz nome.</summary>
    public const string NomePadraoLead = "Cliente WhatsApp";

    private const int NomeTamanhoMaximo = 150;

    public async Task<IdentificacaoCliente> ExecuteAsync(IdentificarClientePorTelefoneInput input, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(input);

        var candidatos = NormalizadorTelefone.CandidatosDeWaId(input.WaId);
        var telefones = candidatos.SelectMany(GrafiasDoCadastro).Distinct().ToArray();
        var hashes = candidatos.Select(ClienteOtp.CalcularTelefoneHash).ToArray();
        var decisao = input.HonrarDecisaoDaEquipe
            ? await vinculos.ObterDecisaoAtivaAsync(input.EmpresaId, hashes, ct)
            : null;

        // #2492 D4: a pessoa que a equipe apontou resolve até o telefone compartilhado.
        if (decisao?.ClienteEscolhidoId is { } escolhidoId
            && await clienteRepository.GetByIdAsync(input.EmpresaId, escolhidoId) is { Ativo: true } escolhido
            && escolhido.EmpresaId == input.EmpresaId)
            return await ConhecidoAsync(input.EmpresaId, escolhido, ct);

        if (await clienteRepository.TemTelefoneCompartilhadoAsync(input.EmpresaId, telefones, hashes, ct))
            return new IdentificacaoCliente(null, EhLead: false, EhNovo: false);

        var recusado = decisao?.ClienteRecusadoId;
        var existente = await ProcurarAsync(input.EmpresaId, candidatos, input.ReutilizarCadastro, recusado, ct);
        if (existente is not null && !input.ReutilizarCadastro)
            throw new TelefoneExigeVerificacaoException();
        if (existente is not null)
            return await ConhecidoAsync(input.EmpresaId, existente, ct);

        // #2492 D1: só sobrou quem a equipe recusou. Um lead novo repetiria o telefone dele e deixaria o
        // número compartilhado; a conversa fica sem cliente, com a identidade a conferir.
        if (recusado is not null)
            return new IdentificacaoCliente(null, EhLead: false, EhNovo: false);

        var novo = CriarLead(input.EmpresaId, candidatos[0], input.NomePerfil);
        await clienteRepository.AddAsync(novo);

        logger.LogInformation(
            "Atendimento: lead criado pelo telefone informado. empresaId={EmpresaId} clienteId={ClienteId}",
            input.EmpresaId, novo.Id);

        return new IdentificacaoCliente(novo, EhLead: true, EhNovo: true);
    }

    /// <summary>
    /// #2915 (eco da loja): só leitura, com a decisão da equipe e sem criar lead nem gravar hash. Devolve <c>null</c>
    /// quando o telefone não tem cadastro; com cadastro compartilhado ou recusado pela equipe, o <c>Cliente</c> vem nulo.
    /// </summary>
    public async Task<IdentificacaoCliente?> ConsultarAsync(Guid empresaId, string waId, CancellationToken ct = default)
    {
        var candidatos = NormalizadorTelefone.CandidatosDeWaId(waId);
        var telefones = candidatos.SelectMany(GrafiasDoCadastro).Distinct().ToArray();
        var hashes = candidatos.Select(ClienteOtp.CalcularTelefoneHash).ToArray();
        var decisao = await vinculos.ObterDecisaoAtivaAsync(empresaId, hashes, ct);

        if (decisao?.ClienteEscolhidoId is { } escolhidoId
            && await clienteRepository.GetByIdAsync(empresaId, escolhidoId) is { Ativo: true } escolhido
            && escolhido.EmpresaId == empresaId)
            return await ConhecidoAsync(empresaId, escolhido, ct);

        if (await clienteRepository.TemTelefoneCompartilhadoAsync(empresaId, telefones, hashes, ct))
            return new IdentificacaoCliente(null, EhLead: false, EhNovo: false);

        var recusado = decisao?.ClienteRecusadoId;
        var existente = await ProcurarAsync(empresaId, candidatos, preencherHash: false, recusado, ct);
        if (existente is not null) return await ConhecidoAsync(empresaId, existente, ct);

        return recusado is null ? null : new IdentificacaoCliente(null, EhLead: false, EhNovo: false);
    }

    // #3538: quem gerou pedido é cliente, mesmo antes de pagar; o contador de compras do cadastro não decide.
    private async Task<IdentificacaoCliente> ConhecidoAsync(Guid empresaId, ClienteEntity cliente, CancellationToken ct)
    {
        var jaClientes = await clienteRepository.ListarQuemEhClienteAsync(empresaId, [cliente.Id], ct);
        return new IdentificacaoCliente(cliente, EhLead: !jaClientes.Contains(cliente.Id), EhNovo: false);
    }

    private async Task<ClienteEntity?> ProcurarAsync(Guid empresaId, IReadOnlyList<string> candidatos, bool preencherHash,
        Guid? recusado, CancellationToken ct)
    {
        foreach (var e164 in candidatos)
        {
            var porHash = await clienteStorefrontRepository.GetByTelefoneHashAsync(
                empresaId, ClienteOtp.CalcularTelefoneHash(e164), ct);
            if (porHash is not null && porHash.Id != recusado)
                return porHash;
        }

        foreach (var e164 in candidatos)
        {
            foreach (var grafia in GrafiasDoCadastro(e164))
            {
                var porTelefone = await clienteRepository.FindByTelefoneAsync(empresaId, grafia);
                if (porTelefone is null || porTelefone.Id == recusado) continue;

                // #1290: cadastro do ERP não tem TelefoneHash; sem ele o OTP e o checkout guest do site
                // (que procuram por hash) criam outro cliente. O hash do canônico está livre: nenhum
                // candidato achou cliente por hash logo acima.
                if (preencherHash) porTelefone.TelefoneHash ??= ClienteOtp.CalcularTelefoneHash(candidatos[0]);
                return porTelefone;
            }
        }

        return null;
    }

    /// <summary>
    /// Como o ERP pode ter gravado o número: E.164 (<c>+5511997573992</c>), com o DDI sem <c>+</c>
    /// (<c>5511997573992</c>, que é como o VO <c>Telefone</c> guarda o digitado) e nacional
    /// (<c>11997573992</c>, a forma sem máscara mais comum).
    /// </summary>
    private static IEnumerable<string> GrafiasDoCadastro(string e164)
    {
        yield return e164;
        if (!e164.StartsWith("+55", StringComparison.Ordinal)) yield break;
        yield return e164[1..];
        yield return e164[3..];
    }

    private static ClienteEntity CriarLead(Guid empresaId, string telefoneE164, string? nomePerfil)
    {
        var nome = string.IsNullOrWhiteSpace(nomePerfil) ? NomePadraoLead : nomePerfil.Trim();
        if (nome.Length > NomeTamanhoMaximo)
            nome = nome[..NomeTamanhoMaximo];

        var cliente = ClienteEntity.Criar(empresaId, nome);
        cliente.Telefone = telefoneE164;
        // Mesmo hash do OTP: quando o lead entrar no storefront, o login cai neste cadastro.
        cliente.TelefoneHash = ClienteOtp.CalcularTelefoneHash(telefoneE164);
        cliente.Telefones.Add(new ClienteTelefone
        {
            Id = Guid.NewGuid(),
            ClienteId = cliente.Id,
            Tipo = "celular",
            Numero = telefoneE164,
            Whatsapp = true,
            Principal = true,
            CriadoEm = cliente.CriadoEm,
            AlteradoEm = cliente.CriadoEm
        });
        return cliente;
    }
}
