using EasyStock.Application.Services.Pedidos;
using EasyStock.Application.UseCases.Pedidos;
using EasyStock.Domain.Sales;
using ClienteEntity = EasyStock.Domain.Entities.Cliente;
using PedidoEntity = EasyStock.Domain.Entities.Pedido;

namespace EasyStock.Application.UseCases.CriarPedido;

public sealed record CriarPedidoItemInput(
    [property: Required][property: MaxLength(150)] string Nome,
    decimal Quantidade,
    decimal PrecoUnitario,
    Guid? ProdutoId = null,
    [property: MaxLength(16)] string? Emoji = null,
    [property: MaxLength(32)] string? Unidade = null,
    string? Observacao = null);

public sealed record CriarPedidoCommand(
    [property: Required] Guid EmpresaId,
    Guid? LojaId = null,
    Guid? ClienteId = null,
    [property: MaxLength(150)] string? ClienteNomeAdHoc = null,
    [property: MaxLength(32)]  string? ClienteAptAdHoc = null,
    [property: MaxLength(32)]  string? ClienteTelefoneAdHoc = null,
    string? Observacoes = null,
    [property: MaxLength(20)] string? Origem = "web",
    [property: MaxLength(64)] string? MobileOrderId = null,
    IReadOnlyList<CriarPedidoItemInput>? Itens = null,
    Guid? CriadoPorUserId = null,
    [property: MaxLength(120)] string? CriadoPorNome = null,
    // F5 — agendamento (MVP). NULL = pedido pra agora.
    DateTime? AgendadoParaEm = null,
    // #2813 (B7): data em que o aparelho fez o pedido. NULL = a do servidor (pedido criado no console).
    DateTime? CriadoEmOriginal = null,
    // #409: por onde a cliente pediu. NULL = não informado.
    [property: MaxLength(20)] string? Canal = null);

/// <summary>
/// Cria um novo pedido (encomenda) — Onda P2. Se <see cref="ClienteId"/>
/// foi informado, snapshot dos dados é copiado do <see cref="Cliente"/>;
/// senão, snapshot vem dos campos *AdHoc (pedido balcão/anônimo).
///
/// Se houver clienteId válido, atualiza <see cref="Cliente.OrderCount"/>
/// e <see cref="Cliente.LastOrderAt"/> (paridade com app mobile).
/// </summary>
public class CriarPedidoUseCase(
    IPedidoRepository pedidoRepo,
    IClienteRepository clienteRepo,
    IProdutoRepository produtoRepo,
    IUnitOfWork uow,
    ILogger<CriarPedidoUseCase> logger,
    CalculadoraInicioPrevistoPedido inicioPrevisto,
    EnderecoEntregaPedido enderecoEntrega,
    ILojaRepository lojaRepo)
{
    public async Task<PedidoResult> ExecuteAsync(CriarPedidoCommand cmd)
    {
        UseCaseGuards.EnsureEmpresaId(cmd.EmpresaId);

        // Postgres 'timestamp with time zone' exige UTC; a data agendada vem do cliente
        // com Kind=Unspecified e o Npgsql rejeita no save. Normaliza para UTC.
        var agendadoParaEm = DataUtc.ParaUtcOpcional(cmd.AgendadoParaEm);

        // F5 — agendamento precisa ser no futuro. PWA valida client-side, mas
        // API publica e SyncController nao validam — espelha a checagem aqui
        // pra impedir pedido agendado pro passado (worker ignoraria silenciosamente
        // via filtro de status, mas dado corrompido fica registrado).
        if (agendadoParaEm.HasValue && agendadoParaEm.Value <= DateTime.UtcNow)
            throw new UseCaseValidationException("Data agendada precisa ser no futuro.");

        // Pedido sem itens é permitido (operador pode adicionar depois via
        // AdicionarItemPedido), mas se itens vieram, todos devem ser válidos.
        if (cmd.Itens != null && cmd.Itens.Count > 0)
        {
            foreach (var i in cmd.Itens)
            {
                if (i.Quantidade <= 0)
                    throw new UseCaseValidationException("Item com quantidade <= 0 não é permitido.");
                if (string.IsNullOrWhiteSpace(i.Nome))
                    throw new UseCaseValidationException("Item sem nome não é permitido.");
                // PED-01: item de pedido (produto/avulso) deve ter preço > 0 — impede pedido
                // "grátis" entregue com Total R$0. O frete grátis (R$0) é item de sistema do
                // checkout storefront (IniciarCheckoutUseCase), que não passa por aqui.
                if (i.PrecoUnitario <= 0)
                    throw new UseCaseValidationException("Item de pedido deve ter preço maior que zero.");
            }
        }

        // Resolve cliente (se informado) — snapshot vem dele.
        ClienteEntity? cliente = null;
        if (cmd.ClienteId.HasValue && cmd.ClienteId.Value != Guid.Empty)
        {
            cliente = await clienteRepo.GetByIdAsync(cmd.EmpresaId, cmd.ClienteId.Value);
            if (cliente is null || cliente.EmpresaId != cmd.EmpresaId)
                throw new UseCaseValidationException("Cliente não encontrado nesta empresa.");
        }

        // #1623-b: loja inexistente dava 500 pela FK; loja de outra empresa era gravada e o pedido seguia até Entregue sem
        // baixar estoque. Como na entrada de estoque, a loja precisa ser da empresa.
        var lojaId = cmd.LojaId == Guid.Empty ? null : cmd.LojaId;
        if (lojaId is { } loja && await lojaRepo.GetByIdAsync(cmd.EmpresaId, loja) is null)
            throw new UseCaseValidationException("Loja não encontrada nesta empresa.");

        var pedido = PedidoEntity.Criar(cmd.EmpresaId, cliente, lojaId, cmd.Origem ?? "web");
        // #2813 (B7): pedido feito sem internet no aparelho e sincronizado depois mantem a data em que foi feito
        // (dia do relatorio, "ultimo pedido" do cliente). Data no futuro = relogio errado do aparelho: vale a do
        // servidor. AlteradoEm segue sendo o da gravacao, que e o que o pull incremental dos outros aparelhos le.
        if (DataUtc.ParaUtcOpcional(cmd.CriadoEmOriginal) is { } feitoEm && feitoEm <= DateTime.UtcNow)
            pedido.CriadoEm = feitoEm;
        // Snapshot ad-hoc (sobrescreve quando cliente é null)
        if (cliente == null)
        {
            pedido.ClienteNome = cmd.ClienteNomeAdHoc;
            pedido.ClienteApt = cmd.ClienteAptAdHoc;
            pedido.ClienteTelefone = cmd.ClienteTelefoneAdHoc;
        }
        pedido.Observacoes = cmd.Observacoes;
        pedido.MobileOrderId = cmd.MobileOrderId;
        pedido.Canal = CanalDoPedido.Normalizar(cmd.Canal);
        pedido.AgendadoParaEm = agendadoParaEm;
        if (cliente is not null && pedido.Origem != "balcao")
            await enderecoEntrega.RegistrarAsync(pedido, DadosEnderecoEntrega.De(cliente));

        // Adiciona itens.
        if (cmd.Itens != null)
        {
            foreach (var input in cmd.Itens)
            {
                // Quantidade ja foi validada no loop de pre-validacao acima (mesma colecao cmd.Itens);
                // o segundo check era dead-code com mensagem divergente.

                // Valida que o ProdutoId, se informado, pertence à mesma empresa.
                // Sem isso, item pode referenciar produto de outro tenant via FK direta.
                if (input.ProdutoId.HasValue && input.ProdutoId.Value != Guid.Empty)
                {
                    var produto = await produtoRepo.GetByIdAsync(cmd.EmpresaId, input.ProdutoId.Value);
                    if (produto is null)
                        throw new UseCaseValidationException("Produto do item não pertence a esta empresa.");
                    // BUG-03 (QA v1.10 #674, refs #561): bloqueia produto inativo na criacao do pedido.
                    if (produto.Status != StatusProduto.Ativo)
                        throw new UseCaseValidationException("Produto inativo não pode ser adicionado ao pedido. Reative-o ou escolha outro produto.");
                }

                var item = new PedidoItem
                {
                    Id = Guid.NewGuid(),
                    PedidoId = pedido.Id,
                    ProdutoId = input.ProdutoId,
                    Nome = input.Nome.Trim(),
                    Emoji = input.Emoji,
                    Unidade = input.Unidade,
                    Quantidade = input.Quantidade,
                    PrecoUnitario = input.PrecoUnitario,
                    Observacao = input.Observacao,
                    CriadoEm = DateTime.UtcNow
                };
                item.RecalcularSubtotal();
                pedido.Itens.Add(item);
            }
        }

        pedido.RecalcularTotal();

        // Trail de auditoria — evento de criação.
        pedido.Eventos.Add(new PedidoEvento
        {
            Id = Guid.NewGuid(),
            PedidoId = pedido.Id,
            Tipo = PedidoEvento.TipoCriado,
            StatusNovo = pedido.Status,
            UsuarioId = cmd.CriadoPorUserId,
            UsuarioNome = cmd.CriadoPorNome,
            Origem = cmd.Origem,
            OcorridoEm = DateTime.UtcNow,
            Detalhes = $"{pedido.Itens.Count} item(s), total {pedido.Total.Valor.ToString("C", Cultura.PtBr)}"
        });

        await pedidoRepo.AddAsync(pedido);

        // Atualiza métricas do cliente (paridade com app: OrderCount + LastOrderAt).
        if (cliente != null)
        {
            cliente.RegistrarPedido(pedido.CriadoEm);
            await clienteRepo.UpdateAsync(cliente);
        }
        else if (!string.IsNullOrWhiteSpace(cmd.ClienteNomeAdHoc))
        {
            // Pedido balcão: tenta associar ao cliente cadastrado com o mesmo nome.
            var matches = await clienteRepo.SearchAsync(cmd.EmpresaId, cmd.ClienteNomeAdHoc, maxResults: 1);
            var encontrado = matches.FirstOrDefault(c =>
                string.Equals(c.Nome, cmd.ClienteNomeAdHoc, StringComparison.OrdinalIgnoreCase));
            // SearchAsync e somente leitura; o sync pode ja ter este cliente rastreado pelo ClientLinker.
            var clienteAdHoc = encontrado is null ? null
                : await clienteRepo.GetByIdAsync(cmd.EmpresaId, encontrado.Id);
            if (clienteAdHoc != null)
            {
                clienteAdHoc.RegistrarPedido(pedido.CriadoEm);
                await clienteRepo.UpdateAsync(clienteAdHoc);
            }
        }

        await uow.CommitAsync();

        // #1230: o pedido nasce na fila (Aguardando). Com agendamento, ganha início previsto; a leitura da
        // janela e dos itens vai ao banco, por isso depois do commit. O agregado segue rastreado desde o
        // AddAsync, então o segundo commit grava só a coluna nova. Sem agendamento (balcão, para já) e recém-
        // criado (sem vaga), não há janela: pula a consulta.
        if (pedido.AgendadoParaEm is not null)
        {
            var antes = pedido.InicioPrevistoEm;
            await inicioPrevisto.AplicarNaFilaAsync(pedido);
            if (pedido.InicioPrevistoEm != antes)
                await uow.CommitAsync();
        }

        logger.LogInformation("Pedido {Id} criado (cliente={ClienteId}, total={Total}, origem={Origem}).",
            pedido.Id, pedido.ClienteId, pedido.Total, pedido.Origem);

        return Map(pedido);
    }

    internal static PedidoResult Map(PedidoEntity p) => new(
        p.Id, p.EmpresaId, p.LojaId, p.ClienteId,
        p.ClienteNome, p.ClienteApt, p.ClienteTelefone,
        p.Status, p.Total, p.TotalPago,
        p.Observacoes, p.Origem, p.MobileOrderId, p.VendaId,
        p.Itens.Count,
        p.CriadoEm, p.AlteradoEm, p.EntreguEm, p.CanceladoEm,
        p.AgendadoParaEm, p.NumeroDoDia, p.DataNumero,
        p.AReceberPelosPagamentos, p.EnderecoEntrega, Desconto: p.Desconto);
}
