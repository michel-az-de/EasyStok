using EasyStock.Application.Common;
using EasyStock.Application.DependencyInjection;
using EasyStock.Application.Ports.Output;
using EasyStock.Application.Ports.Output.Atendimento;
using EasyStock.Application.Ports.Output.Notifications;
using EasyStock.Application.Ports.Output.Persistence;
using EasyStock.Application.Ports.Output.Persistence.Atendimento;
using EasyStock.Application.Ports.Output.Persistence.Storefront;
using EasyStock.Application.Services.Notifications;
using EasyStock.Application.UseCases.AlterarAgendamentoPedido;
using EasyStock.Application.UseCases.Atendimento.Lembretes;
using EasyStock.Application.UseCases.AtualizarStatusPedido;
using EasyStock.Application.UseCases.CancelarPedido;
using EasyStock.Application.UseCases.Common;
using EasyStock.Application.UseCases.CriarPedido;
using EasyStock.Application.UseCases.RegistrarPagamentoPedido;
using EasyStock.Domain.Entities;
using EasyStock.Domain.Entities.Atendimento;
using EasyStock.Domain.Entities.Mobile;
using EasyStock.Domain.Entities.Notifications;
using EasyStock.Domain.Entities.Storefront;
using EasyStock.Domain.Enums;
using EasyStock.Domain.Enums.Notifications;
using EasyStock.Domain.Exceptions.Storefront;
using EasyStock.Infra.Postgre.Data;
using EasyStock.Infra.Postgre.DependencyInjection;
using EasyStock.Infra.Postgre.IntegrationTests.Notifications;
using EasyStock.Infra.Postgre.Notifications.Agendamento;
using EasyStock.Infra.Postgre.Repositories.Atendimento;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Npgsql;
using NSubstitute;
using StorefrontEntity = EasyStock.Domain.Entities.Storefront.Storefront;

namespace EasyStock.Infra.Postgre.IntegrationTests.Storefront;

/// <summary>Bateria negativa do agendamento em Postgres real. Cada teste afirma o comportamento CORRETO.</summary>
[Collection("PostgreSqlTestCollection")]
public sealed class NegAgendamentoPostgresTests(PostgreSqlDatabaseFixture fixture)
{
    private readonly IOperacaoEventPublisher _eventos = Substitute.For<IOperacaoEventPublisher>();

    // ── Passado, limite e horizonte ─────────────────────────────────

    [SkippableTheory]
    [InlineData(-1)]
    [InlineData(0)]
    public async Task N05_criar_pedido_com_agenda_no_passado_nao_grava(int minutos)
    {
        var c = await PrepararAsync(pedidos: 0);
        await using var provider = Provider();
        await FluentActions.Invoking(() => CriarAsync(provider, c.Empresa, DateTime.UtcNow.AddMinutes(minutos)))
            .Should().ThrowAsync<UseCaseValidationException>().WithMessage("*futuro*");
        await using var db = Db(c.Empresa);
        (await db.Pedidos.CountAsync(p => p.EmpresaId == c.Empresa)).Should().Be(0);
    }

    [SkippableFact]
    public async Task N08_criar_pedido_para_2099_e_recusado()
    {
        var c = await PrepararAsync(pedidos: 0);
        await using var provider = Provider();
        await FluentActions.Invoking(() => CriarAsync(provider, c.Empresa, new DateTime(2099, 1, 1, 15, 0, 0, DateTimeKind.Utc)))
            .Should().ThrowAsync<UseCaseValidationException>("data de 2099 e erro de digitacao (M-03)");
    }

    [SkippableTheory]
    [InlineData(-1, false)]
    [InlineData(15, false)]
    [InlineData(14, true)]
    public async Task N09_horizonte_de_14_dias(int dias, bool aceita)
    {
        var c = await PrepararAsync();
        var data = HorarioBrasil.DataOperacional(DateTime.UtcNow).AddDays(dias);
        var janela = JanelaEntrega.Criar(c.Antiga.StorefrontId, (int)data.DayOfWeek, new(22, 0), new(23, 0), 5, "Noite");
        await using (var db = Db(c.Empresa)) { db.JanelasEntrega.Add(janela); await db.SaveChangesAsync(); }
        await using var provider = Provider();
        var acao = () => TrocarAsync(provider, new(c.Empresa, c.Pedidos[0], janela.Id, data));
        if (aceita) (await acao())!.Alterado.Should().BeTrue();
        else
        {
            await acao.Should().ThrowAsync<UseCaseValidationException>();
            await PreservadoAsync(c, c.Pedidos[0]);
        }
    }

    [SkippableTheory]
    [InlineData(16, 30)]
    [InlineData(14, 55)]
    public async Task N10_janela_encerrada_ou_abaixo_do_prazo_e_indisponivel(int hora, int minuto)
    {
        var c = await PrepararAsync();
        await using var provider = Provider(new DateTimeOffset(HorarioBrasil.InstanteUtc(c.DataNova, new(hora, minuto))));
        await FluentActions.Invoking(() => TrocarAsync(provider, new(c.Empresa, c.Pedidos[0], c.Nova.Id, c.DataNova)))
            .Should().ThrowAsync<UseCaseValidationException>().WithMessage("Janela indisponível*");
        await PreservadoAsync(c, c.Pedidos[0]);
    }

    [SkippableTheory]
    [InlineData("dia_incorreto")]
    [InlineData("bloqueada")]
    [InlineData("inativa")]
    public async Task N11_dia_errado_bloqueado_ou_inativa(string caso)
    {
        var c = await PrepararAsync();
        var data = caso == "dia_incorreto" ? c.DataNova.AddDays(1) : c.DataNova;
        await using (var db = Db(c.Empresa))
        {
            if (caso == "bloqueada") db.BloqueiosEntrega.Add(BloqueioEntrega.Criar(c.Nova.StorefrontId, data, "Fechado", c.Nova.Id));
            if (caso == "inativa") (await db.JanelasEntrega.SingleAsync(j => j.Id == c.Nova.Id)).Desativar();
            await db.SaveChangesAsync();
        }
        await using var provider = Provider();
        await FluentActions.Invoking(() => TrocarAsync(provider, new(c.Empresa, c.Pedidos[0], c.Nova.Id, data)))
            .Should().ThrowAsync<UseCaseValidationException>().WithMessage("Janela indisponível*");
        await PreservadoAsync(c, c.Pedidos[0]);
    }

    [SkippableTheory]
    [InlineData(3, 1)]
    [InlineData(0, 60)]
    public async Task N13_listagem_com_fim_antes_do_inicio_ou_61_dias_e_recusada(int de, int ate)
    {
        var c = await PrepararAsync();
        await using var provider = Provider();
        await using var scope = Escopo(provider, c.Empresa);
        var hoje = HorarioBrasil.DataOperacional(DateTime.UtcNow);
        await FluentActions.Invoking(() => scope.ServiceProvider.GetRequiredService<TrocarJanelaPedidoUseCase>()
                .ListarAsync(c.Empresa, c.Pedidos[0], hoje.AddDays(de), hoje.AddDays(ate)))
            .Should().ThrowAsync<UseCaseValidationException>();
    }

    // ── Lotacao e concorrencia ──────────────────────────────────────

    [SkippableFact]
    public async Task N14_N30_janela_lotada_preserva_o_perdedor_e_reenvio_nao_duplica()
    {
        var c = await PrepararAsync();
        await using var provider = Provider();
        var cmd = new TrocarJanelaPedidoCommand(c.Empresa, c.Pedidos[0], c.Nova.Id, c.DataNova);
        (await TrocarAsync(provider, cmd))!.Alterado.Should().BeTrue();
        (await TrocarAsync(provider, cmd))!.Alterado.Should().BeFalse();
        await FluentActions.Invoking(() => TrocarAsync(provider, cmd with { PedidoId = c.Pedidos[1] }))
            .Should().ThrowAsync<JanelaSemVagasException>();
        await PreservadoAsync(c, c.Pedidos[1]);
        await using var db = Db(c.Empresa);
        (await db.VagasOcupadas.CountAsync(v => v.PedidoId == c.Pedidos[0])).Should().Be(2);
        (await db.Set<PedidoEvento>().CountAsync(e => e.PedidoId == c.Pedidos[0])).Should().Be(1);
    }

    [SkippableFact]
    public async Task N16_vinte_ocupacoes_em_paralelo_capacidade_um()
    {
        var c = await PrepararAsync(pedidos: 20, comVaga: false);
        await using var provider = Provider();
        var erros = await Task.WhenAll(c.Pedidos.Select(id => Task.Run(() => Record.ExceptionAsync(
            () => OcuparAsync(provider, c.Empresa, c.Nova.Id, c.DataNova, id)))));
        erros.Count(e => e is null).Should().Be(1);
        erros.Count(e => e is JanelaSemVagasException).Should().Be(19, string.Join(" | ", erros.Where(e => e is not null).Select(e => e!.GetType().Name).Distinct()));
        await using var db = Db(c.Empresa);
        (await db.VagasOcupadas.CountAsync(v => v.JanelaEntregaId == c.Nova.Id && v.LiberadoEm == null)).Should().Be(1);
    }

    [SkippableFact]
    public async Task N17_ocupacao_do_checkout_e_troca_disputam_a_ultima_vaga()
    {
        for (var i = 0; i < 5; i++)
        {
            var c = await PrepararAsync();
            await using var provider = Provider();
            Guid novo;
            await using (var db = Db(c.Empresa))
            {
                var p = Pedido.Criar(c.Empresa);
                db.Pedidos.Add(p);
                await db.SaveChangesAsync();
                novo = p.Id;
            }
            var troca = Task.Run(() => Record.ExceptionAsync(() => TrocarAsync(provider, new(c.Empresa, c.Pedidos[0], c.Nova.Id, c.DataNova))));
            var checkout = Task.Run(() => Record.ExceptionAsync(() => OcuparAsync(provider, c.Empresa, c.Nova.Id, c.DataNova, novo)));
            var erros = await Task.WhenAll(troca, checkout);
            erros.Count(e => e is null).Should().Be(1);
            erros.Single(e => e is not null).Should().BeOfType<JanelaSemVagasException>();
            if (erros[0] is not null) await PreservadoAsync(c, c.Pedidos[0]);
        }
    }

    [SkippableFact]
    public async Task N18_troca_cruzada_entre_janelas_cheias_recusa_os_dois_sem_deadlock()
    {
        for (var i = 0; i < 5; i++)
        {
            var c = await PrepararAsync(capAntiga: 1, comVaga: false);
            await using var provider = Provider();
            await TrocarAsync(provider, new(c.Empresa, c.Pedidos[0], c.Antiga.Id, c.DataAntiga));
            await TrocarAsync(provider, new(c.Empresa, c.Pedidos[1], c.Nova.Id, c.DataNova));
            var a = Task.Run(() => Record.ExceptionAsync(() => TrocarAsync(provider, new(c.Empresa, c.Pedidos[0], c.Nova.Id, c.DataNova))));
            var b = Task.Run(() => Record.ExceptionAsync(() => TrocarAsync(provider, new(c.Empresa, c.Pedidos[1], c.Antiga.Id, c.DataAntiga))));
            var erros = await Task.WhenAll(a, b).WaitAsync(TimeSpan.FromSeconds(30));
            erros.Should().AllSatisfy(e => e.Should().BeOfType<JanelaSemVagasException>($"iteracao {i}"));
            await using var db = Db(c.Empresa);
            var ativas = await db.VagasOcupadas.Where(v => c.Pedidos.Contains(v.PedidoId) && v.LiberadoEm == null).ToListAsync();
            ativas.Should().ContainSingle(v => v.PedidoId == c.Pedidos[0] && v.JanelaEntregaId == c.Antiga.Id);
            ativas.Should().ContainSingle(v => v.PedidoId == c.Pedidos[1] && v.JanelaEntregaId == c.Nova.Id);
        }
    }

    [SkippableFact]
    public async Task N19_mesmo_pedido_duas_trocas_em_paralelo_fica_com_uma_vaga()
    {
        for (var i = 0; i < 5; i++)
        {
            var c = await PrepararAsync();
            var terceira = JanelaEntrega.Criar(c.Nova.StorefrontId, (int)c.DataNova.DayOfWeek, new(18, 0), new(19, 0), 5, "Noite");
            await using (var db = Db(c.Empresa)) { db.JanelasEntrega.Add(terceira); await db.SaveChangesAsync(); }
            await using var provider = Provider();
            await Task.WhenAll(
                Task.Run(() => Record.ExceptionAsync(() => TrocarAsync(provider, new(c.Empresa, c.Pedidos[0], c.Nova.Id, c.DataNova)))),
                Task.Run(() => Record.ExceptionAsync(() => TrocarAsync(provider, new(c.Empresa, c.Pedidos[0], terceira.Id, c.DataNova)))));
            await InvarianteI1Async(c.Empresa, c.Pedidos[0], exigeVaga: true);
        }
    }

    [SkippableFact]
    public async Task N20_pedido_com_vaga_os_dois_caminhos_em_paralelo()
    {
        for (var i = 0; i < 5; i++)
        {
            var c = await PrepararAsync();
            await using var provider = Provider();
            var alterar = Task.Run(() => Record.ExceptionAsync(() => AlterarAsync(provider, c.Empresa, c.Pedidos[0], DateTime.UtcNow.AddDays(6))));
            var troca = Task.Run(() => Record.ExceptionAsync(() => TrocarAsync(provider, new(c.Empresa, c.Pedidos[0], c.Nova.Id, c.DataNova))));
            var erros = await Task.WhenAll(alterar, troca);
            erros[0].Should().BeOfType<UseCaseValidationException>().Which.Message.Should().Contain("troca de janela");
            erros[1].Should().BeNull();
            await InvarianteI1Async(c.Empresa, c.Pedidos[0], exigeVaga: true);
        }
    }

    [SkippableTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task N21_pedido_sem_vaga_os_dois_caminhos_nas_duas_ordens_mantem_I1(bool agendamentoPrimeiro)
    {
        for (var i = 0; i < 8; i++)
        {
            var c = await PrepararAsync(comVaga: false);
            await using var provider = Provider();
            Func<Task> alterar = () => AlterarAsync(provider, c.Empresa, c.Pedidos[0], DateTime.UtcNow.AddDays(6));
            Func<Task> troca = () => TrocarAsync(provider, new(c.Empresa, c.Pedidos[0], c.Nova.Id, c.DataNova));
            var primeira = Task.Run(() => Record.ExceptionAsync(agendamentoPrimeiro ? alterar : troca));
            var segunda = Task.Run(() => Record.ExceptionAsync(agendamentoPrimeiro ? troca : alterar));
            var erros = await Task.WhenAll(primeira, segunda);
            erros[agendamentoPrimeiro ? 1 : 0].Should().BeNull("a troca de janela deve concluir em qualquer ordem");
            await InvarianteI1Async(c.Empresa, c.Pedidos[0], exigeVaga: true);
        }
    }

    [SkippableFact]
    public async Task N22_cancelar_e_trocar_em_paralelo_nunca_deixa_cancelado_com_vaga()
    {
        var violacoes = new List<string>();
        for (var i = 0; i < 12; i++)
        {
            var c = await PrepararAsync();
            await using var provider = Provider();
            Func<Task> cancelar = () => CancelarAsync(provider, c.Empresa, c.Pedidos[0]);
            Func<Task> troca = () => TrocarAsync(provider, new(c.Empresa, c.Pedidos[0], c.Nova.Id, c.DataNova));
            var primeira = Task.Run(() => Record.ExceptionAsync(i % 2 == 0 ? cancelar : troca));
            var segunda = Task.Run(() => Record.ExceptionAsync(i % 2 == 0 ? troca : cancelar));
            var erros = await Task.WhenAll(primeira, segunda);
            await using var db = Db(c.Empresa);
            var status = (await db.Pedidos.SingleAsync(p => p.Id == c.Pedidos[0])).Status;
            var ativas = await db.VagasOcupadas.CountAsync(v => v.PedidoId == c.Pedidos[0] && v.LiberadoEm == null);
            var erro = string.Join("/", erros.Select(e => e?.GetType().Name ?? "ok"));
            if (status == "cancelado" && ativas > 0) violacoes.Add($"it{i}: cancelado com {ativas} vaga ({erro})");
            if (status != "cancelado") violacoes.Add($"it{i}: cancelamento perdido, status {status} ({erro})");
        }
        violacoes.Should().BeEmpty();
    }

    // ── Status ──────────────────────────────────────────────────────

    [SkippableTheory]
    [InlineData("entregue")]
    [InlineData("cancelado")]
    public async Task N24_pedido_finalizado_recusa_nos_dois_caminhos(string status)
    {
        var c = await PrepararAsync(comVaga: false);
        await MudarAsync(c, c.Pedidos[0], p => p.Status = status);
        await using var provider = Provider();
        await FluentActions.Invoking(() => TrocarAsync(provider, new(c.Empresa, c.Pedidos[0], c.Nova.Id, c.DataNova)))
            .Should().ThrowAsync<UseCaseValidationException>();
        await FluentActions.Invoking(() => AlterarAsync(provider, c.Empresa, c.Pedidos[0], DateTime.UtcNow.AddDays(6)))
            .Should().ThrowAsync<UseCaseValidationException>();
        await using var db = Db(c.Empresa);
        (await db.Pedidos.SingleAsync(p => p.Id == c.Pedidos[0])).AgendadoParaEm
            .Should().Be(HorarioBrasil.InstanteUtc(c.DataAntiga, c.Antiga.HoraInicio));
        (await db.VagasOcupadas.CountAsync(v => v.PedidoId == c.Pedidos[0])).Should().Be(0);
    }

    [SkippableFact]
    public async Task N25_pedido_pronto_troca_para_janela_dentro_do_prazo_de_preparo()
    {
        var c = await PrepararAsync();
        await MudarAsync(c, c.Pedidos[0], p => p.Status = "pronto");
        await using var provider = Provider(new DateTimeOffset(HorarioBrasil.InstanteUtc(c.DataNova, new(14, 55))));
        (await TrocarAsync(provider, new(c.Empresa, c.Pedidos[0], c.Nova.Id, c.DataNova)))!.Alterado
            .Should().BeTrue("pedido pronto nao precisa de prazo de preparo (M-06)");
    }

    [SkippableTheory]
    [InlineData("agendamento")]
    [InlineData("janela")]
    public async Task N31_reagendar_pedido_pago_nao_muda_dinheiro_nem_status(string caminho)
    {
        var c = await PrepararAsync(pedidos: 0);
        await using var provider = Provider();
        var id = (await CriarAsync(provider, c.Empresa, DateTime.UtcNow.AddDays(5))).Id;
        await using (var scope = Escopo(provider, c.Empresa))
            await scope.ServiceProvider.GetRequiredService<RegistrarPagamentoPedidoUseCase>()
                .ExecuteAsync(new RegistrarPagamentoPedidoCommand(c.Empresa, id, "pix", 100m));
        var antes = await FotoAsync(c.Empresa, id);
        antes.Pago.Should().Be(100m, "precondicao: pago integralmente");
        if (caminho == "agendamento") await AlterarAsync(provider, c.Empresa, id, DateTime.UtcNow.AddDays(1));
        else (await TrocarAsync(provider, new(c.Empresa, id, c.Nova.Id, c.DataNova)))!.Alterado.Should().BeTrue();
        (await FotoAsync(c.Empresa, id)).Should().Be(antes);
    }

    [SkippableTheory]
    [InlineData("agendamento")]
    [InlineData("janela")]
    public async Task N34_B02_reagendar_zera_a_confirmacao_do_cliente(string caminho)
    {
        var c = await PrepararAsync(comVaga: caminho == "janela");
        await MudarAsync(c, c.Pedidos[0], p => p.ConfirmarPeloCliente(DateTime.UtcNow));
        await using var provider = Provider();
        if (caminho == "agendamento") await AlterarAsync(provider, c.Empresa, c.Pedidos[0], DateTime.UtcNow.AddDays(6));
        else (await TrocarAsync(provider, new(c.Empresa, c.Pedidos[0], c.Nova.Id, c.DataNova)))!.Alterado.Should().BeTrue();
        await using var scope = Escopo(provider, c.Empresa);
        var vigia = await scope.ServiceProvider.GetRequiredService<IVigiaOperacaoQuery>()
            .ListarEncomendasAsync(c.Empresa, DateTime.UtcNow, DateTime.UtcNow.AddDays(10), 50, default);
        await using var db = Db(c.Empresa);
        var pedido = await db.Pedidos.SingleAsync(p => p.Id == c.Pedidos[0]);
        pedido.ConfirmadoPeloClienteEm.Should().BeNull(
            $"a confirmacao valia para a data antiga; o vigia ve confirmado={vigia.Any(e => e.PedidoId == pedido.Id && e.ConfirmadoPeloClienteEm != null)}");
        vigia.Should().ContainSingle(e => e.PedidoId == pedido.Id && e.ConfirmadoPeloClienteEm == null);
    }

    // ── Cancelar e entregar liberam vaga ────────────────────────────

    [SkippableFact]
    public async Task N35_cancelar_libera_a_vaga_uma_unica_vez()
    {
        var c = await PrepararAsync();
        await using var provider = Provider();
        await CancelarAsync(provider, c.Empresa, c.Pedidos[0]);
        VagaOcupada primeira;
        await using (var db = Db(c.Empresa))
            primeira = await db.VagasOcupadas.AsNoTracking().SingleAsync(v => v.PedidoId == c.Pedidos[0]);
        primeira.LiberadoEm.Should().NotBeNull();
        await CancelarAsync(provider, c.Empresa, c.Pedidos[0]);
        await using var depois = Db(c.Empresa);
        var segunda = await depois.VagasOcupadas.AsNoTracking().SingleAsync(v => v.PedidoId == c.Pedidos[0]);
        segunda.LiberadoEm.Should().Be(primeira.LiberadoEm);
        segunda.MotivoLiberacao.Should().Be(primeira.MotivoLiberacao);
    }

    [SkippableFact]
    public async Task N36_entregar_libera_capacidade_e_desfazer_nao_estoura()
    {
        var c = await PrepararAsync(capAntiga: 1, comVaga: false);
        await using var provider = Provider();
        await OcuparAsync(provider, c.Empresa, c.Antiga.Id, c.DataAntiga, c.Pedidos[0]);
        await FluentActions.Invoking(() => OcuparAsync(provider, c.Empresa, c.Antiga.Id, c.DataAntiga, c.Pedidos[1]))
            .Should().ThrowAsync<JanelaSemVagasException>("precondicao: janela cheia");
        await MudarAsync(c, c.Pedidos[0], p => p.Status = "entregue");
        await OcuparAsync(provider, c.Empresa, c.Antiga.Id, c.DataAntiga, c.Pedidos[1]);
        var desfazer = await Record.ExceptionAsync(async () =>
        {
            await using var scope = Escopo(provider, c.Empresa);
            await scope.ServiceProvider.GetRequiredService<AtualizarStatusPedidoUseCase>().ExecuteAsync(
                new AtualizarStatusPedidoCommand(c.Empresa, c.Pedidos[0], "pronto", NivelSolicitante: NivelAcesso.Admin));
        });
        await using var db = Db(c.Empresa);
        var ocupam = await db.VagasOcupadas.CountAsync(v => v.JanelaEntregaId == c.Antiga.Id && v.LiberadoEm == null
            && db.Pedidos.Any(p => p.Id == v.PedidoId && p.Status != "entregue"));
        ocupam.Should().BeLessThanOrEqualTo(1, $"capacidade 1; desfazer a entrega devolveu {desfazer?.GetType().Name ?? "sucesso"}: {desfazer?.Message}");
    }

    [SkippableFact]
    public async Task N43_B09_commit_apos_falha_na_troca_nao_grava_a_data_nova()
    {
        var c = await PrepararAsync();
        await using var provider = Provider(falharAviso: true);
        await using (var scope = Escopo(provider, c.Empresa))
        {
            var troca = scope.ServiceProvider.GetRequiredService<TrocarJanelaPedidoUseCase>();
            await FluentActions.Invoking(() => troca.ExecuteAsync(new(c.Empresa, c.Pedidos[0], c.Nova.Id, c.DataNova, true)))
                .Should().ThrowAsync<InvalidOperationException>().WithMessage("Falha controlada ao gravar aviso");
            // Mesma forma do catch de ConfirmarAlteracaoComandaUseCase.TrocarDataAsync: nova transacao e commit no mesmo contexto.
            var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            await uow.ExecuteInTransactionSemRetryAsync(async _ => { await uow.CommitAsync(); return true; });
        }
        await PreservadoAsync(c, c.Pedidos[0]);
    }

    // ── Lembretes e push ────────────────────────────────────────────

    [SkippableFact]
    public async Task N41_B07_lembrete_renasce_quando_a_data_volta_para_A()
    {
        var (empresa, pedido, a) = await SemearLembreteAsync();
        var vesperaA = HorarioBrasil.InstanteUtc(HorarioBrasil.DataOperacional(a).AddDays(-1), new(9, 0));
        await AvaliarAsync(vesperaA);
        (await AbertosAsync(pedido)).Should().ContainSingle("precondicao: lembrete de vespera de A");
        await ReagendarDiretoAsync(empresa, pedido, a.AddDays(8));
        await AvaliarAsync(vesperaA.AddMinutes(5));
        (await AbertosAsync(pedido)).Should().BeEmpty("precondicao: ao mudar para B o lembrete de A fecha");
        await ReagendarDiretoAsync(empresa, pedido, a);
        await AvaliarAsync(vesperaA.AddMinutes(10));
        (await AbertosAsync(pedido)).Should().ContainSingle("voltou para A na propria vespera: o lembrete deve renascer");
    }

    [SkippableFact]
    public async Task N41_B07_troca_de_hora_no_mesmo_dia_atualiza_o_texto()
    {
        var (empresa, pedido, a) = await SemearLembreteAsync();
        var vesperaA = HorarioBrasil.InstanteUtc(HorarioBrasil.DataOperacional(a).AddDays(-1), new(9, 0));
        await AvaliarAsync(vesperaA);
        (await AbertosAsync(pedido)).Should().ContainSingle().Which.Texto.Should().Contain("14:00");
        await ReagendarDiretoAsync(empresa, pedido, a.AddHours(4));
        await AvaliarAsync(vesperaA.AddMinutes(5));
        (await AbertosAsync(pedido)).Should().ContainSingle().Which.Texto.Should().Contain("18:00", "a entrega passou para 18:00");
    }

    [SkippableFact]
    public async Task N40_B04_push_nao_avisa_a_data_antiga()
    {
        var (motor, empresa) = await PushCenarioAsync(TimeSpan.FromMinutes(30), TimeSpan.FromDays(3));
        (await motor.LerEventosDaEmpresaAsync(empresa)).Select(e => e.Tipo)
            .Should().NotContain(TipoEventoNotificacao.PedidoAgendadoEm1Hora, "o pedido foi para daqui a 3 dias");
    }

    [SkippableFact]
    public async Task N40_B04_push_avisa_a_data_nova()
    {
        var (motor, empresa) = await PushCenarioAsync(TimeSpan.FromDays(3), TimeSpan.FromMinutes(30));
        (await motor.LerEventosDaEmpresaAsync(empresa)).Select(e => e.Tipo)
            .Should().Contain(TipoEventoNotificacao.PedidoAgendadoEm1Hora, "o pedido foi trazido para daqui a 30 min");
    }

    // ── RLS ─────────────────────────────────────────────────────────

    [SkippableFact]
    public async Task N45_RLS_outro_tenant_nao_le_pedido_nem_janela()
    {
        var a = await PrepararAsync();
        var b = await PrepararAsync();
        await using (var proprio = await RlsAsync(a.Empresa))
        {
            (await proprio.Pedidos.IgnoreQueryFilters().CountAsync(p => p.Id == a.Pedidos[0])).Should().Be(1, "controle positivo");
            (await proprio.JanelasEntrega.IgnoreQueryFilters().CountAsync(j => j.Id == a.Antiga.Id)).Should().Be(1, "controle positivo");
        }
        await using var db = await RlsAsync(b.Empresa);
        (await db.Pedidos.IgnoreQueryFilters().CountAsync(p => p.Id == a.Pedidos[0])).Should().Be(0);
        (await db.JanelasEntrega.IgnoreQueryFilters().CountAsync(j => j.Id == a.Antiga.Id)).Should().Be(0);
    }

    [SkippableFact]
    public async Task N44_B05_RLS_outro_tenant_nao_le_vaga()
    {
        var a = await PrepararAsync();
        var b = await PrepararAsync();
        await using var db = await RlsAsync(b.Empresa);
        (await db.VagasOcupadas.IgnoreQueryFilters().CountAsync(v => v.PedidoId == a.Pedidos[0]))
            .Should().Be(0, "a vaga e da empresa A");
    }

    [SkippableFact]
    public async Task N44_B05_RLS_outro_tenant_nao_altera_vaga()
    {
        var a = await PrepararAsync();
        var b = await PrepararAsync();
        await using var db = await RlsAsync(b.Empresa);
        var afetadas = await db.VagasOcupadas.IgnoreQueryFilters().Where(v => v.PedidoId == a.Pedidos[0])
            .ExecuteUpdateAsync(s => s.SetProperty(v => v.LiberadoEm, DateTime.UtcNow));
        afetadas.Should().Be(0, "a vaga e da empresa A");
    }

    [SkippableFact]
    public async Task N44_B05_RLS_outro_tenant_nao_insere_vaga()
    {
        var a = await PrepararAsync(comVaga: false);
        var b = await PrepararAsync();
        await using var db = await RlsAsync(b.Empresa);
        db.VagasOcupadas.Add(VagaOcupada.Ocupar(a.Antiga.Id, a.DataAntiga, a.Pedidos[0]));
        await FluentActions.Invoking(() => db.SaveChangesAsync())
            .Should().ThrowAsync<DbUpdateException>("insert em vaga de outra empresa deve ser negado");
    }

    [SkippableTheory]
    [InlineData("pedidos")]
    [InlineData("janela_entrega")]
    [InlineData("vaga_ocupada")]
    [InlineData("bloqueio_entrega")]
    public async Task N44_B05_RLS_tabela_tem_politica(string tabela)
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL unavailable");
        await using var conexao = new NpgsqlConnection(fixture.ConnectionString);
        await conexao.OpenAsync();
        await using var cmd = new NpgsqlCommand(
            "SELECT (SELECT count(*) FROM pg_policies WHERE schemaname='public' AND tablename=@t)::text || ' politicas, rls=' || relrowsecurity::text FROM pg_class WHERE oid = to_regclass('public.' || @t)", conexao);
        cmd.Parameters.AddWithValue("t", tabela);
        var resumo = (string?)await cmd.ExecuteScalarAsync();
        resumo.Should().NotBeNull("a tabela existe").And.NotStartWith("0 politicas", $"{tabela} precisa de politica por tenant");
    }

    // ── Apoio ───────────────────────────────────────────────────────

    private async Task<(MotorNotificacoesSuporte, Guid)> PushCenarioAsync(TimeSpan antiga, TimeSpan nova)
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL unavailable");
        var motor = new MotorNotificacoesSuporte(fixture);
        var empresa = await motor.SemearEmpresaAsync();
        var dataAntiga = DateTime.UtcNow + antiga;
        var mobileId = $"ord-{Guid.NewGuid():N}";
        var pedido = Pedido.Criar(empresa);
        pedido.AgendadoParaEm = dataAntiga;
        pedido.MobileOrderId = mobileId;
        await using (var db = Db(empresa))
        {
            db.Pedidos.Add(pedido);
            db.Set<Order>().Add(new Order
            {
                Id = mobileId, ClientSnapshotName = "Maria", Status = "aguardando",
                EmpresaId = empresa, ScheduledDeliveryAt = dataAntiga, ErpPedidoId = pedido.Id
            });
            await db.SaveChangesAsync();
        }
        await using (var api = Provider())
            (await AlterarRetornandoAsync(api, empresa, pedido.Id, DateTime.UtcNow + nova)).Should().BeTrue("precondicao: reagendado no ERP");
        await using var worker = motor.ConstruirProviderDoWorker(papelRls: true);
        await new LembretesPedidoAgendadoTick(worker, NullLogger<LembretesPedidoAgendadoTick>.Instance).ExecutarAsync(CancellationToken.None);
        return (motor, empresa);
    }

    private async Task<(Guid Empresa, Guid Pedido, DateTime A)> SemearLembreteAsync()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL unavailable");
        var casa = Empresa.Criar("Neg lembrete " + Guid.NewGuid().ToString("N")[..6], null);
        var a = HorarioBrasil.InstanteUtc(new DateOnly(2026, 12, 10), new(14, 0));
        var pedido = new Pedido
        {
            Id = Guid.NewGuid(), EmpresaId = casa.Id, Status = "aguardando", ClienteNome = "Fulana",
            AgendadoParaEm = a, Total = EasyStock.Domain.ValueObjects.Dinheiro.Zero, CriadoEm = a.AddDays(-5), AlteradoEm = a.AddDays(-5),
        };
        var expediente = ExpedienteLoja.CriarPadrao(casa.Id);
        var abre = new TimeOnly(8, 0);
        var fecha = new TimeOnly(20, 0);
        expediente.DefinirHorarios([new(0, abre, fecha), new(1, abre, fecha), new(2, abre, fecha), new(3, abre, fecha),
            new(4, abre, fecha), new(5, abre, fecha), new(6, abre, fecha)]);
        await using var db = fixture.CreateDbContext();
        using var bypass = db.UseRowLevelSecurityBypass();
        db.Empresas.Add(casa);
        db.Pedidos.Add(pedido);
        db.Add(expediente);
        await db.SaveChangesAsync();
        return (casa.Id, pedido.Id, a);
    }

    private async Task AvaliarAsync(DateTime instante)
    {
        await using var db = fixture.CreateDbContext();
        using var bypass = db.UseRowLevelSecurityBypass();
        await new AvaliarLembretesUseCase(new LembreteRepository(db), new CandidatosLembreteQuery(db),
            Substitute.For<INotificadorService>(), Substitute.For<IOperacaoEventPublisher>(), db,
            new Relogio(new DateTimeOffset(instante, TimeSpan.Zero)), Options.Create(new PrazosOptions()),
            new EasyStock.Infra.Postgre.Repositories.NotificacaoRepository(db)).ExecuteAsync();
    }

    private async Task<List<Lembrete>> AbertosAsync(Guid pedidoId)
    {
        await using var db = fixture.CreateDbContext();
        using var bypass = db.UseRowLevelSecurityBypass();
        var todos = await db.Lembretes.IgnoreQueryFilters().AsNoTracking().Where(l => l.PedidoId == pedidoId).ToListAsync();
        return todos.Where(l => l.EstaAberto && l.Referencia!.Contains(":vespera:")).ToList();
    }

    private async Task ReagendarDiretoAsync(Guid empresa, Guid pedidoId, DateTime data)
    {
        await using var db = Db(empresa);
        (await db.Pedidos.SingleAsync(p => p.Id == pedidoId)).AgendadoParaEm = data;
        await db.SaveChangesAsync();
    }

    private async Task<EasyStockDbContext> RlsAsync(Guid empresa)
    {
        var db = fixture.CreateRlsClientDbContext();
        await db.Database.OpenConnectionAsync();
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT set_config('app.empresa_id', {empresa.ToString()}, false)");
        db.SetMobileTenantContext(empresa);
        return db;
    }

    private EasyStockDbContext Db(Guid empresa)
    {
        var db = fixture.CreateDbContext();
        db.SetMobileTenantContext(empresa);
        return db;
    }

    private async Task<Cenario> PrepararAsync(int capAntiga = 2, int capNova = 1, bool comVaga = true, int pedidos = 2)
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL unavailable");
        var empresa = Guid.NewGuid();
        var dataAntiga = HorarioBrasil.DataOperacional(DateTime.UtcNow).AddDays(2);
        var dataNova = dataAntiga.AddDays(1);
        var sf = StorefrontEntity.Criar(empresa, $"neg-{Guid.NewGuid():N}", "Neg agendamento", 0);
        sf.Ativar();
        var antiga = JanelaEntrega.Criar(sf.Id, (int)dataAntiga.DayOfWeek, new(12, 0), new(13, 0), capAntiga, "Almoço");
        var nova = JanelaEntrega.Criar(sf.Id, (int)dataNova.DayOfWeek, new(15, 0), new(16, 0), capNova, "Tarde");
        await using var db = Db(empresa);
        db.Empresas.Add(new Empresa { Id = empresa, Nome = "Neg", Documento = empresa.ToString("N")[..14], CriadoEm = DateTime.UtcNow, AlteradoEm = DateTime.UtcNow });
        db.Storefronts.Add(sf);
        db.JanelasEntrega.AddRange(antiga, nova);
        var lista = Enumerable.Range(0, pedidos).Select(_ => Pedido.Criar(empresa)).ToArray();
        foreach (var p in lista)
        {
            p.ClienteTelefone = "5511999998888";
            p.AgendadoParaEm = HorarioBrasil.InstanteUtc(dataAntiga, antiga.HoraInicio);
            db.Pedidos.Add(p);
            if (comVaga) db.VagasOcupadas.Add(VagaOcupada.Ocupar(antiga.Id, dataAntiga, p.Id));
        }
        await db.SaveChangesAsync();
        return new(empresa, antiga, nova, dataAntiga, dataNova, lista.Select(p => p.Id).ToArray());
    }

    private async Task PreservadoAsync(Cenario c, Guid pedidoId)
    {
        await using var db = Db(c.Empresa);
        (await db.Pedidos.SingleAsync(p => p.Id == pedidoId)).AgendadoParaEm
            .Should().Be(HorarioBrasil.InstanteUtc(c.DataAntiga, c.Antiga.HoraInicio), "a data anterior deve ficar intacta");
        var vaga = await db.VagasOcupadas.SingleAsync(v => v.PedidoId == pedidoId && v.LiberadoEm == null);
        vaga.JanelaEntregaId.Should().Be(c.Antiga.Id);
        (await db.Set<PedidoEvento>().CountAsync(e => e.PedidoId == pedidoId)).Should().Be(0);
    }

    private async Task InvarianteI1Async(Guid empresa, Guid pedidoId, bool exigeVaga)
    {
        await using var db = Db(empresa);
        var ativas = await db.VagasOcupadas.Where(v => v.PedidoId == pedidoId && v.LiberadoEm == null).ToListAsync();
        if (exigeVaga) ativas.Should().ContainSingle();
        foreach (var vaga in ativas)
        {
            var janela = await db.JanelasEntrega.SingleAsync(j => j.Id == vaga.JanelaEntregaId);
            (await db.Pedidos.SingleAsync(p => p.Id == pedidoId)).AgendadoParaEm
                .Should().Be(HorarioBrasil.InstanteUtc(vaga.DataEntrega, janela.HoraInicio), "I1: agenda igual a da vaga");
        }
    }

    private async Task MudarAsync(Cenario c, Guid pedidoId, Action<Pedido> mudanca)
    {
        await using var db = Db(c.Empresa);
        mudanca(await db.Pedidos.SingleAsync(p => p.Id == pedidoId));
        await db.SaveChangesAsync();
    }

    private async Task<Foto> FotoAsync(Guid empresa, Guid pedidoId)
    {
        await using var db = Db(empresa);
        var p = await db.Pedidos.Include(x => x.Pagamentos).SingleAsync(x => x.Id == pedidoId);
        var cobrancas = await db.Set<EasyStock.Domain.Entities.Pagamentos.CobrancaPedido>().IgnoreQueryFilters()
            .Where(x => x.PedidoId == pedidoId).Select(x => x.Status).ToListAsync();
        return new(p.Total.Valor, p.TotalPago, p.Status, string.Join(",", cobrancas));
    }

    private ServiceProvider Provider(DateTimeOffset? agora = null, bool falharAviso = false)
    {
        var config = new ConfigurationBuilder().Build();
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(config);
        services.AddLogging();
        services.AddHttpContextAccessor();
        services.AddSingleton(Substitute.For<ICurrentUserAccessor>());
        services.AddMemoryCache();
        services.AddSingleton(Substitute.For<ICacheService>());
        services.AddEasyStockPostgreInfrastructure(fixture.ConnectionString, config);
        services.AddEasyStockApplication();
        services.AddSingleton(Substitute.For<IRendererTemplate>());
        services.AddSingleton(Substitute.For<EasyStock.Application.Ports.Output.Pagamentos.IMercadoPagoClient>());
        services.AddSingleton(Substitute.For<EasyStock.Application.Ports.Output.Lookup.IRotaClient>());
        services.AddSingleton(Substitute.For<EasyStock.Application.Ports.Output.Lookup.ICepLookupClient>());
        services.AddSingleton(Substitute.For<EasyStock.Application.Ports.Output.Lookup.IGeocodingClient>());
        if (falharAviso)
        {
            var repositorio = Substitute.For<IEventoNotificacaoRepository>();
            repositorio.AddAsync(Arg.Any<EventoNotificacao>(), Arg.Any<CancellationToken>())
                .Returns(Task.FromException(new InvalidOperationException("Falha controlada ao gravar aviso")));
            services.AddSingleton(repositorio);
        }
        if (agora is { } instante) services.AddSingleton<TimeProvider>(new Relogio(instante));
        services.AddSingleton(_eventos);
        return services.BuildServiceProvider();
    }

    private static AsyncServiceScope Escopo(ServiceProvider provider, Guid empresa)
    {
        var scope = provider.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<EasyStockDbContext>().SetMobileTenantContext(empresa);
        return scope;
    }

    private static async Task<TrocarJanelaPedidoResult?> TrocarAsync(ServiceProvider provider, TrocarJanelaPedidoCommand cmd)
    {
        await using var scope = Escopo(provider, cmd.EmpresaId);
        return await scope.ServiceProvider.GetRequiredService<TrocarJanelaPedidoUseCase>().ExecuteAsync(cmd);
    }

    private static async Task AlterarAsync(ServiceProvider provider, Guid empresa, Guid pedido, DateTime data) =>
        await AlterarRetornandoAsync(provider, empresa, pedido, data);

    private static async Task<bool> AlterarRetornandoAsync(ServiceProvider provider, Guid empresa, Guid pedido, DateTime data)
    {
        await using var scope = Escopo(provider, empresa);
        return await scope.ServiceProvider.GetRequiredService<AlterarAgendamentoPedidoUseCase>()
            .ExecuteAsync(new(empresa, pedido, data)) is not null;
    }

    private static async Task CancelarAsync(ServiceProvider provider, Guid empresa, Guid pedido)
    {
        await using var scope = Escopo(provider, empresa);
        await scope.ServiceProvider.GetRequiredService<CancelarPedidoUseCase>()
            .ExecuteAsync(new CancelarPedidoCommand(empresa, pedido, NivelSolicitante: NivelAcesso.Admin));
    }

    private static async Task<EasyStock.Application.UseCases.Pedidos.PedidoResult> CriarAsync(ServiceProvider provider, Guid empresa, DateTime agenda)
    {
        await using var scope = Escopo(provider, empresa);
        return (await scope.ServiceProvider.GetRequiredService<CriarPedidoUseCase>().ExecuteAsync(new CriarPedidoCommand(
            EmpresaId: empresa, ClienteNomeAdHoc: "Neg", AgendadoParaEm: agenda,
            Itens: [new CriarPedidoItemInput(Nome: "Marmita", Quantidade: 1, PrecoUnitario: 100m, ProdutoId: null, Emoji: null, Unidade: "un", Observacao: null)])))!;
    }

    private static async Task OcuparAsync(ServiceProvider provider, Guid empresa, Guid janela, DateOnly data, Guid pedido)
    {
        await using var scope = Escopo(provider, empresa);
        var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var vagas = scope.ServiceProvider.GetRequiredService<IVagaOcupadaRepository>();
        await uow.ExecuteInTransactionSemRetryAsync(async ct =>
        {
            await vagas.OcuparAsync(janela, data, pedido, ct);
            await uow.CommitAsync();
            return true;
        });
    }

    private sealed record Cenario(Guid Empresa, JanelaEntrega Antiga, JanelaEntrega Nova, DateOnly DataAntiga, DateOnly DataNova, Guid[] Pedidos);
    private sealed record Foto(decimal Total, decimal Pago, string Status, string Cobrancas);
    private sealed class Relogio(DateTimeOffset agora) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => agora;
    }
}
