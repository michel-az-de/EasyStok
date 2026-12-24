using EasyStock.Application.Ports.Output.Persistence.Atendimento;
using EasyStock.Domain.Entities;
using EasyStock.Domain.Entities.Atendimento;
using EasyStock.Domain.Enums.Atendimento;
using EasyStock.Domain.Sales;
using EasyStock.Domain.ValueObjects;
using EasyStock.Infra.Postgre.Data;
using EasyStock.Infra.Postgre.Repositories.Atendimento;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;

namespace EasyStock.Infra.Postgre.IntegrationTests.Repositories;

/// <summary>
/// #2096: as leituras da vigia da operação no Postgres real, com RLS ligada como no job (tenant fixado, sem bypass), e o
/// documento dos avisos na configuração do atendimento.
/// </summary>
public class VigiaOperacaoQueryIntegrationTests(PostgreSqlDatabaseFixture fixture)
    : IClassFixture<PostgreSqlDatabaseFixture>
{
    private static readonly DateTime Agora = new(2026, 10, 27, 15, 0, 0, DateTimeKind.Utc);

    private async Task<EasyStockDbContext> ComTenantAsync(Guid empresaId)
    {
        var db = fixture.CreateRlsClientDbContext();
        await db.Database.OpenConnectionAsync();
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT set_config('app.empresa_id', {empresaId.ToString()}, false)");
        db.SetMobileTenantContext(empresaId);
        return db;
    }

    private static Pedido NovoPedido(Guid empresaId, string status, string? endereco, DateTime? agendado = null) => new()
    {
        Id = Guid.NewGuid(), EmpresaId = empresaId, Status = status, ClienteNome = "Maria Souza",
        EnderecoEntrega = endereco, AgendadoParaEm = agendado, Total = Dinheiro.Zero,
        CriadoEm = Agora.AddHours(-2), AlteradoEm = Agora.AddHours(-2),
    };

    private static PedidoEvento Pronto(Pedido p, DateTime quando) => new()
    {
        Id = Guid.NewGuid(), PedidoId = p.Id, Tipo = "status", StatusAntigo = StatusPedidoMapper.Preparando,
        StatusNovo = StatusPedidoMapper.Pronto, OcorridoEm = quando,
    };

    [SkippableFact]
    public async Task ProntoSemEntregadorIgnoraRetiradaViagemComEntregadorEOutraEmpresa()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL indisponível");
        var casa = Empresa.Criar("Vigia pronto", null);
        var outra = Empresa.Criar("Vigia pronto outra", null);
        var parado = NovoPedido(casa.Id, StatusPedidoMapper.Pronto, "Rua A, 1");
        var semEntregador = NovoPedido(casa.Id, StatusPedidoMapper.Pronto, "Rua B, 2");
        var comEntregador = NovoPedido(casa.Id, StatusPedidoMapper.Pronto, "Rua C, 3");
        var retirada = NovoPedido(casa.Id, StatusPedidoMapper.Pronto, null);
        var recente = NovoPedido(casa.Id, StatusPedidoMapper.Pronto, "Rua D, 4");
        var preparando = NovoPedido(casa.Id, StatusPedidoMapper.Preparando, "Rua E, 5");
        var esquecido = NovoPedido(casa.Id, StatusPedidoMapper.Pronto, "Rua G, 7");
        var deFora = NovoPedido(outra.Id, StatusPedidoMapper.Pronto, "Rua F, 6");

        var entregador = Entregador.Criar(casa.Id, "Zé", TipoEntregador.Motoboy, EmpresaEntregador.Propria, null, null, null, Agora);
        var viagemCom = Viagem.Criar(casa.Id, Agora.AddMinutes(-30));
        viagemCom.IncluirParada(comEntregador.Id, clienteBloqueado: false);
        viagemCom.DefinirEntregador(entregador);
        var viagemSem = Viagem.Criar(casa.Id, Agora.AddMinutes(-30));
        viagemSem.IncluirParada(semEntregador.Id, clienteBloqueado: false);

        await using (var db = fixture.CreateDbContext())
        {
            db.Empresas.AddRange(casa, outra);
            db.Pedidos.AddRange(parado, semEntregador, comEntregador, retirada, recente, preparando, deFora, esquecido);
            db.Set<PedidoEvento>().AddRange(
                Pronto(parado, Agora.AddMinutes(-40)), Pronto(semEntregador, Agora.AddMinutes(-25)),
                Pronto(comEntregador, Agora.AddMinutes(-40)), Pronto(retirada, Agora.AddMinutes(-40)),
                Pronto(recente, Agora.AddMinutes(-5)), Pronto(deFora, Agora.AddMinutes(-40)),
                Pronto(esquecido, Agora.AddDays(-3)));
            db.Entregadores.Add(entregador);
            db.Viagens.AddRange(viagemCom, viagemSem);
            await db.SaveChangesAsync();
        }

        await using var leitura = await ComTenantAsync(casa.Id);
        var lista = await new VigiaOperacaoQuery(leitura)
            .ListarProntosSemEntregadorAsync(casa.Id, Agora.AddHours(-24), Agora.AddMinutes(-15), 50);

        // Mais novos primeiro; o pronto de 3 dias atrás fica fora da janela.
        lista.Select(p => p.PedidoId).Should().Equal(semEntregador.Id, parado.Id);
        lista[1].ProntoDesde.Should().BeCloseTo(Agora.AddMinutes(-40), TimeSpan.FromSeconds(1));
        lista[1].ClienteNome.Should().Be("Maria Souza");
    }

    [SkippableFact]
    public async Task EncomendasLeemAConfirmacaoEIgnoramFinalizadas()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL indisponível");
        var casa = Empresa.Criar("Vigia encomendas", null);
        var confirmada = NovoPedido(casa.Id, StatusPedidoMapper.Aguardando, "Rua A", Agora.AddHours(3));
        confirmada.ConfirmarPeloCliente(Agora.AddHours(-1));
        var semConfirmacao = NovoPedido(casa.Id, StatusPedidoMapper.Aguardando, "Rua B", Agora.AddHours(5));
        var cancelada = NovoPedido(casa.Id, StatusPedidoMapper.Cancelado, "Rua C", Agora.AddHours(4));
        var longe = NovoPedido(casa.Id, StatusPedidoMapper.Aguardando, "Rua D", Agora.AddDays(3));
        var passada = NovoPedido(casa.Id, StatusPedidoMapper.Aguardando, "Rua E", Agora.AddHours(-1));
        var naoPaga = NovoPedido(casa.Id, StatusPedidoMapper.AguardandoPagamento, "Rua F", Agora.AddHours(2));
        var naoAprovada = NovoPedido(casa.Id, StatusPedidoMapper.AguardandoAprovacaoBaba, "Rua G", Agora.AddHours(2));
        var semAceite = NovoPedido(casa.Id, StatusPedidoMapper.AguardandoAceiteCanal, "Rua H", Agora.AddHours(2));
        await using (var db = fixture.CreateDbContext())
        {
            db.Empresas.Add(casa);
            db.Pedidos.AddRange(confirmada, semConfirmacao, cancelada, longe, passada, naoPaga, naoAprovada, semAceite);
            await db.SaveChangesAsync();
        }

        await using var leitura = await ComTenantAsync(casa.Id);
        var lista = await new VigiaOperacaoQuery(leitura).ListarEncomendasAsync(casa.Id, Agora, Agora.AddHours(24), 50);
        // Não paga, não aprovada e sem aceite do canal ficam de fora.

        lista.Select(e => e.PedidoId).Should().Equal(confirmada.Id, semConfirmacao.Id);
        lista[0].ConfirmadoPeloClienteEm.Should().BeCloseTo(Agora.AddHours(-1), TimeSpan.FromSeconds(1));
        lista[1].ConfirmadoPeloClienteEm.Should().BeNull();
        lista[1].CriadoEm.Should().BeCloseTo(Agora.AddHours(-2), TimeSpan.FromSeconds(1));
    }

    [SkippableFact]
    public async Task InterruptorDaLojaLidoSemTenantNosJobsEntreEmpresas()
    {
        // CaixaEsquecidoJob roda sem tenant: o filtro global zerava a leitura e o aviso desligado saía.
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL indisponível");
        var casa = Empresa.Criar("Avisos sem tenant", null);
        var configuracao = ConfiguracaoAtendimento.CriarPadrao(casa.Id);
        configuracao.DefinirAvisos(new AvisosOperacao { ClienteSemResposta = false, CaixaEsquecido = false });
        await using (var db = fixture.CreateDbContext())
        {
            db.Empresas.Add(casa);
            db.ConfiguracoesAtendimento.Add(configuracao);
            await db.SaveChangesAsync();
        }

        await using var semTenant = fixture.CreateDbContext();
        using var _ = semTenant.UseRowLevelSecurityBypass();
        var repositorio = new ConfiguracaoAtendimentoRepository(semTenant);
        var avisos = await repositorio.ObterAvisosAsync(casa.Id);

        avisos.Ligado(CodigosAviso.ClienteSemResposta).Should().BeFalse();
        avisos.Ligado(CodigosAviso.CaixaEsquecido).Should().BeFalse();
        (await repositorio.ObterAvisosAsync(Guid.NewGuid())).Should().Be(AvisosOperacao.Padrao, "sem registro, o padrão");
        // A leitura completa continua presa ao tenant do contexto.
        (await repositorio.GetByEmpresaIdAsync(casa.Id)).Should().BeNull();
    }

    [SkippableFact]
    public async Task FreezerContaEtiquetasSemBaixaDoLoteFinalizado()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL indisponível");
        var casa = Empresa.Criar("Vigia freezer", null);
        var vencendo = LoteCom(casa.Id, "VF-1", Agora.AddDays(-3), Agora.AddDays(1), ["pendente", "conferida", "consumida"]);
        var parado = LoteCom(casa.Id, "VF-2", Agora.AddDays(-20), Agora.AddDays(90), ["impressa"]);
        var tudoConsumido = LoteCom(casa.Id, "VF-3", Agora.AddDays(-20), Agora.AddDays(1), ["consumida"]);
        var emProducao = LoteCom(casa.Id, "VF-4", Agora.AddDays(-20), Agora.AddDays(1), ["pendente"], finalizar: false);
        var novo = LoteCom(casa.Id, "VF-5", Agora.AddDays(-1), Agora.AddDays(30), ["pendente"]);
        await using (var db = fixture.CreateDbContext())
        {
            db.Empresas.Add(casa);
            db.Lotes.AddRange(vencendo, parado, tudoConsumido, emProducao, novo);
            await db.SaveChangesAsync();
        }

        await using var leitura = await ComTenantAsync(casa.Id);
        var lista = await new VigiaOperacaoQuery(leitura)
            .ListarFreezerParaConferirAsync(casa.Id, Agora.AddDays(2), Agora.AddDays(-10), 50);

        lista.Should().HaveCount(2);
        lista.Should().ContainSingle(i => i.CodigoLote == "VF-1" && i.Unidades == 2);
        lista.Should().ContainSingle(i => i.CodigoLote == "VF-2" && i.Unidades == 1);
    }

    [SkippableFact]
    public async Task AvisosGravamELinhaAntigaLeOPadrao()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL indisponível");
        var gravada = Empresa.Criar("Avisos gravados", null);
        var antiga = Empresa.Criar("Avisos linha antiga", null);
        var configuracao = ConfiguracaoAtendimento.CriarPadrao(gravada.Id);
        configuracao.DefinirAvisos(new AvisosOperacao { ProntoSemEntregadorMinutos = 0, ReclamacaoCliente = false });
        await using (var db = fixture.CreateDbContext())
        {
            db.Empresas.AddRange(gravada, antiga);
            db.ConfiguracoesAtendimento.AddRange(configuracao, ConfiguracaoAtendimento.CriarPadrao(antiga.Id));
            await db.SaveChangesAsync();
            // Linha de antes da migração: o documento ficou no padrão do banco.
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE configuracoes_atendimento SET avisos_operacao = '{{}}'::jsonb WHERE \"EmpresaId\" = {antiga.Id}");
        }

        await using var leitura = fixture.CreateDbContext();
        var lidas = await leitura.ConfiguracoesAtendimento.IgnoreQueryFilters().AsNoTracking()
            .Where(c => c.EmpresaId == gravada.Id || c.EmpresaId == antiga.Id).ToListAsync();

        lidas.Single(c => c.EmpresaId == gravada.Id).Avisos.Should().Be(
            AvisosOperacao.Padrao with { ProntoSemEntregadorMinutos = 0, ReclamacaoCliente = false });
        lidas.Single(c => c.EmpresaId == antiga.Id).Avisos.Should().Be(AvisosOperacao.Padrao);
    }

    private static Lote LoteCom(Guid empresaId, string codigo, DateTime producao, DateTime expira, string[] etiquetas,
        bool finalizar = true)
    {
        var lote = Lote.Criar(empresaId, codigo, producao);
        var item = new LoteItem
        {
            Id = Guid.NewGuid(), LoteId = lote.Id, Nome = $"Item {codigo}", Quantidade = etiquetas.Length,
            ExpiraEm = expira, CriadoEm = producao,
        };
        lote.Itens.Add(item);
        for (var i = 0; i < etiquetas.Length; i++)
            lote.Etiquetas.Add(new LoteEtiqueta
            {
                Id = Guid.NewGuid(), LoteId = lote.Id, LoteItemId = item.Id, Sequencial = i + 1,
                Codigo = $"{codigo}-{i + 1}", Status = etiquetas[i], CriadoEm = producao,
            });
        if (finalizar) lote.Finalizar();
        return lote;
    }

    // #2836: pedido aberto com o retrato do cadastro; finalizado, antigo e de outra empresa ficam de fora.
    [SkippableFact]
    public async Task PedidosAbertosTrazemOCadastroLigado()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL indisponível");
        var casa = Empresa.Criar("Vigia cadastro", null);
        var outra = Empresa.Criar("Vigia cadastro outra", null);
        var cliente = Cliente.Criar(casa.Id, "Maria Souza");
        // Telefone só na lista de telefones, como nos cadastros feitos pela tela Cadastros.
        cliente.Telefones.Add(new ClienteTelefone { Id = Guid.NewGuid(), ClienteId = cliente.Id, Numero = "+5511999998888" });
        var comCliente = NovoPedido(casa.Id, StatusPedidoMapper.Aguardando, "Rua A, 1");
        comCliente.ClienteId = cliente.Id;
        var semCliente = NovoPedido(casa.Id, StatusPedidoMapper.Preparando, null);
        semCliente.CriadoEm = Agora.AddHours(-1);
        var entregue = NovoPedido(casa.Id, StatusPedidoMapper.Entregue, "Rua B, 2");
        var antigo = NovoPedido(casa.Id, StatusPedidoMapper.Aguardando, "Rua C, 3");
        antigo.CriadoEm = Agora.AddDays(-5);
        var deFora = NovoPedido(outra.Id, StatusPedidoMapper.Aguardando, "Rua D, 4");
        await using (var db = fixture.CreateDbContext())
        {
            db.Empresas.AddRange(casa, outra);
            db.Clientes.Add(cliente);
            db.Pedidos.AddRange(comCliente, semCliente, entregue, antigo, deFora);
            await db.SaveChangesAsync();
        }

        await using var leitura = await ComTenantAsync(casa.Id);
        var lista = await new VigiaOperacaoQuery(leitura).ListarPedidosAbertosComClienteAsync(casa.Id, Agora.AddDays(-3), 50);

        lista.Select(p => p.PedidoId).Should().Equal(semCliente.Id, comCliente.Id);
        lista[0].ClienteId.Should().BeNull();
        lista[1].NomeCadastro.Should().Be("Maria Souza");
        lista[1].TelefoneCadastro.Should().Be("+5511999998888");
        lista[1].FotoChave.Should().BeNull();
        lista[1].EnderecoEntrega.Should().Be("Rua A, 1");
        lista[1].EnderecoConfirmadoEm.Should().BeNull();
    }

    // #4048: corte do pedido parado = 00:00 de Brasília de hoje.
    private static readonly DateTime Corte = new(2026, 10, 27, 3, 0, 0, DateTimeKind.Utc);

    private static Pedido Desde(Guid empresaId, string status, DateTime alteradoEm, DateTime? agendado = null)
    {
        var pedido = NovoPedido(empresaId, status, null, agendado);
        pedido.CriadoEm = pedido.AlteradoEm = alteradoEm;
        return pedido;
    }

    private static PedidoEvento Mudou(Pedido p, string status, DateTime quando) => new()
    {
        Id = Guid.NewGuid(), PedidoId = p.Id, Tipo = "status", StatusNovo = status, OcorridoEm = quando,
    };

    [SkippableFact]
    public async Task PedidoParadoContaOsDeAntesDeHojeSemHorarioMarcado()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL indisponível");
        var casa = Empresa.Criar("Vigia parado", null);
        var outra = Empresa.Criar("Vigia parado outra", null);
        var ontem = Agora.AddDays(-1);

        // Entram: sem evento (vale AlteradoEm), com evento do status atual (vale OcorridoEm) e os demais status.
        var semEvento = Desde(casa.Id, StatusPedidoMapper.Aguardando, ontem);
        var comEvento = Desde(casa.Id, StatusPedidoMapper.Preparando, Agora);
        var aprovado = Desde(casa.Id, StatusPedidoMapper.AprovadoBaba, ontem);
        var pronto = Desde(casa.Id, StatusPedidoMapper.Pronto, ontem);
        var saiu = Desde(casa.Id, StatusPedidoMapper.SaiuParaEntrega, ontem);

        // Ficam de fora.
        var mudouHoje = Desde(casa.Id, StatusPedidoMapper.Preparando, ontem);
        var retomado = Desde(casa.Id, StatusPedidoMapper.Preparando, Agora);
        var noCorte = Desde(casa.Id, StatusPedidoMapper.Aguardando, Corte);
        var agendado = Desde(casa.Id, StatusPedidoMapper.Aguardando, ontem, Agora.AddDays(2));
        var entregue = Desde(casa.Id, StatusPedidoMapper.Entregue, ontem);
        var cancelado = Desde(casa.Id, StatusPedidoMapper.Cancelado, ontem);
        var naoPago = Desde(casa.Id, StatusPedidoMapper.AguardandoPagamento, ontem);
        var deFora = Desde(outra.Id, StatusPedidoMapper.Aguardando, Agora.AddDays(-30));

        await using (var db = fixture.CreateDbContext())
        {
            db.Empresas.AddRange(casa, outra);
            db.Pedidos.AddRange(semEvento, comEvento, aprovado, pronto, saiu, mudouHoje, retomado, noCorte, agendado,
                entregue, cancelado, naoPago, deFora);
            db.Set<PedidoEvento>().AddRange(
                Mudou(comEvento, StatusPedidoMapper.Aguardando, Agora.AddDays(-5)),
                Mudou(comEvento, StatusPedidoMapper.Preparando, Agora.AddDays(-4)),
                Mudou(mudouHoje, StatusPedidoMapper.Preparando, Agora.AddHours(-1)),
                Mudou(retomado, StatusPedidoMapper.Cancelado, Agora.AddDays(-3)));
            await db.SaveChangesAsync();
        }

        await using var leitura = await ComTenantAsync(casa.Id);
        var parados = await new VigiaOperacaoQuery(leitura).ContarPedidosParadosAsync(casa.Id, Corte);

        parados.Total.Should().Be(5);
        parados.MaisAntigoDesdeUtc.Should().BeCloseTo(Agora.AddDays(-4), TimeSpan.FromSeconds(1));
    }

    [SkippableFact]
    public async Task EventoSemMudancaDeEtapaNaoReiniciaORelogioDoPedidoParado()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL indisponível");
        var casa = Empresa.Criar("Vigia parado sem mudança", null);
        var ontem = Agora.AddDays(-1);
        var pedido = Desde(casa.Id, StatusPedidoMapper.Pronto, Agora);
        // Remover ou desfazer pagamento grava evento de hoje com a mesma etapa nos dois lados.
        var semMudanca = Pronto(pedido, Agora.AddHours(-1));
        semMudanca.StatusAntigo = StatusPedidoMapper.Pronto;

        await using (var db = fixture.CreateDbContext())
        {
            db.Empresas.Add(casa);
            db.Pedidos.Add(pedido);
            db.Set<PedidoEvento>().AddRange(Pronto(pedido, ontem), semMudanca);
            await db.SaveChangesAsync();
        }

        await using var leitura = await ComTenantAsync(casa.Id);
        var parados = await new VigiaOperacaoQuery(leitura).ContarPedidosParadosAsync(casa.Id, Corte);

        parados.Total.Should().Be(1);
        parados.MaisAntigoDesdeUtc.Should().BeCloseTo(ontem, TimeSpan.FromSeconds(1));
    }

    [SkippableFact]
    public async Task EventoDeCriacaoContaComoMudancaDeEtapa()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL indisponível");
        var casa = Empresa.Criar("Vigia parado criação", null);
        var ontem = Agora.AddDays(-1);
        // AlteradoEm de hoje: só o evento de criação (StatusAntigo nulo) coloca o pedido entre os parados.
        var pedido = Desde(casa.Id, StatusPedidoMapper.Aguardando, Agora);

        await using (var db = fixture.CreateDbContext())
        {
            db.Empresas.Add(casa);
            db.Pedidos.Add(pedido);
            db.Set<PedidoEvento>().Add(Mudou(pedido, StatusPedidoMapper.Aguardando, ontem));
            await db.SaveChangesAsync();
        }

        await using var leitura = await ComTenantAsync(casa.Id);
        var parados = await new VigiaOperacaoQuery(leitura).ContarPedidosParadosAsync(casa.Id, Corte);

        parados.Total.Should().Be(1);
        parados.MaisAntigoDesdeUtc.Should().BeCloseTo(ontem, TimeSpan.FromSeconds(1));
    }

    [SkippableFact]
    public async Task PedidoParadoNaoTemTetoNaContagemEDevolveZeroSemPedidos()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL indisponível");
        var casa = Empresa.Criar("Vigia parado 51", null);
        var vazia = Empresa.Criar("Vigia parado vazia", null);
        await using (var db = fixture.CreateDbContext())
        {
            db.Empresas.AddRange(casa, vazia);
            db.Pedidos.AddRange(Enumerable.Range(1, 51)
                .Select(i => Desde(casa.Id, StatusPedidoMapper.Aguardando, Corte.AddHours(-i))));
            await db.SaveChangesAsync();
        }

        await using var leitura = await ComTenantAsync(casa.Id);
        var parados = await new VigiaOperacaoQuery(leitura).ContarPedidosParadosAsync(casa.Id, Corte);
        parados.Total.Should().Be(51);
        parados.MaisAntigoDesdeUtc.Should().BeCloseTo(Corte.AddHours(-51), TimeSpan.FromSeconds(1));

        await using var leituraVazia = await ComTenantAsync(vazia.Id);
        (await new VigiaOperacaoQuery(leituraVazia).ContarPedidosParadosAsync(vazia.Id, Corte))
            .Should().Be(new PedidosParados(0, null));
    }

    [SkippableFact]
    public async Task SituacaoDoCaixaIgnoraEstornoEOutraEmpresa()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL indisponível");
        var semMovimento = Empresa.Criar("Vigia caixa vazio", null);
        var fechada = Empresa.Criar("Vigia caixa fechado", null);
        var aberta = Empresa.Criar("Vigia caixa aberto", null);

        var estornada = MovimentoCaixa.Criar(fechada.Id, "abertura", 10m, Agora.AddHours(-1));
        estornada.Estornar(null, null, "engano");

        await using (var db = fixture.CreateDbContext())
        {
            db.Empresas.AddRange(semMovimento, fechada, aberta);
            db.MovimentosCaixa.AddRange(
                MovimentoCaixa.Criar(fechada.Id, "abertura", 10m, Agora.AddDays(-5)),
                MovimentoCaixa.Criar(fechada.Id, "fechamento", 10m, Agora.AddDays(-5).AddHours(8)),
                MovimentoCaixa.Criar(fechada.Id, "abertura", 10m, Agora.AddDays(-3)),
                MovimentoCaixa.Criar(fechada.Id, "fechamento", 10m, Agora.AddDays(-2)),
                estornada,
                MovimentoCaixa.Criar(aberta.Id, "abertura", 10m, Agora.AddHours(-3)));
            await db.SaveChangesAsync();
        }

        async Task<SituacaoDoCaixa> Situacao(Guid empresaId)
        {
            await using var leitura = await ComTenantAsync(empresaId);
            return await new VigiaOperacaoQuery(leitura).ObterSituacaoDoCaixaAsync(empresaId);
        }

        (await Situacao(semMovimento.Id)).Should().Be(new SituacaoDoCaixa(false, null));

        var semSessao = await Situacao(fechada.Id);
        semSessao.SessaoAberta.Should().BeFalse();
        semSessao.UltimaAberturaUtc.Should().BeCloseTo(Agora.AddDays(-3), TimeSpan.FromSeconds(1));

        var comSessao = await Situacao(aberta.Id);
        comSessao.SessaoAberta.Should().BeTrue();
        comSessao.UltimaAberturaUtc.Should().BeCloseTo(Agora.AddHours(-3), TimeSpan.FromSeconds(1));
    }

    [SkippableFact]
    public async Task PedidosEmAndamentoContamComESemHorario()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL indisponível");
        var casa = Empresa.Criar("Vigia andamento", null);
        var outra = Empresa.Criar("Vigia andamento outra", null);
        await using (var db = fixture.CreateDbContext())
        {
            db.Empresas.AddRange(casa, outra);
            db.Pedidos.AddRange(
                Desde(casa.Id, StatusPedidoMapper.Aguardando, Agora),
                Desde(casa.Id, StatusPedidoMapper.AprovadoBaba, Agora, Agora.AddDays(2)),
                Desde(casa.Id, StatusPedidoMapper.Preparando, Agora.AddDays(-2)),
                Desde(casa.Id, StatusPedidoMapper.Pronto, Agora),
                Desde(casa.Id, StatusPedidoMapper.SaiuParaEntrega, Agora),
                Desde(casa.Id, StatusPedidoMapper.Entregue, Agora),
                Desde(casa.Id, StatusPedidoMapper.Cancelado, Agora),
                Desde(casa.Id, StatusPedidoMapper.AguardandoPagamento, Agora),
                Desde(outra.Id, StatusPedidoMapper.Aguardando, Agora));
            await db.SaveChangesAsync();
        }

        await using var leitura = await ComTenantAsync(casa.Id);
        (await new VigiaOperacaoQuery(leitura).ContarPedidosEmAndamentoAsync(casa.Id)).Should().Be(5);
    }
}
