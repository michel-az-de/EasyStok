using EasyStock.Application.Common;
using EasyStock.Domain.Defaults;

namespace EasyStock.Application.Tests.Common;

public class HorarioBrasilTests
{
    // 2026-06-10T02:30Z = 2026-06-09 23:30 BRT (janela noturna 21h-23h59).
    private static readonly DateTime NoiteUtc = new(2026, 6, 10, 2, 30, 0, DateTimeKind.Utc);

    [Fact]
    public void DataOperacional_na_janela_noturna_fica_no_dia_de_Brasilia()
    {
        HorarioBrasil.DataOperacional(NoiteUtc).Should().Be(new DateOnly(2026, 6, 9));
    }

    [Fact]
    public void DataOperacional_apos_meia_noite_de_Brasilia_vira_o_dia()
    {
        // 2026-06-10T03:30Z = 2026-06-10 00:30 BRT.
        var depois = new DateTime(2026, 6, 10, 3, 30, 0, DateTimeKind.Utc);
        HorarioBrasil.DataOperacional(depois).Should().Be(new DateOnly(2026, 6, 10));
    }

    [Fact]
    public void JanelaDiaUtc_da_o_intervalo_UTC_real_do_dia_civil_de_Brasilia()
    {
        var (ini, fim) = HorarioBrasil.JanelaDiaUtc(new DateOnly(2026, 6, 9));
        ini.Should().Be(new DateTime(2026, 6, 9, 3, 0, 0, DateTimeKind.Utc));
        fim.Should().Be(new DateTime(2026, 6, 10, 3, 0, 0, DateTimeKind.Utc));
        ini.Kind.Should().Be(DateTimeKind.Utc);
        (fim - ini).Should().Be(TimeSpan.FromHours(24));
    }

    [Fact]
    public void CivilComoInstanteUtc_e_a_meia_noite_UTC_da_data()
    {
        var instante = HorarioBrasil.CivilComoInstanteUtc(new DateOnly(2026, 6, 9));
        instante.Should().Be(new DateTime(2026, 6, 9, 0, 0, 0, DateTimeKind.Utc));
        instante.Kind.Should().Be(DateTimeKind.Utc);
    }

    [Fact]
    public void Instante_e_data_civil_diferem_em_3h_e_provam_o_bug_financeiro()
    {
        var dia = new DateOnly(2026, 6, 14);
        var inicioInstante = HorarioBrasil.JanelaDiaUtc(dia).IniUtc;      // 03:00Z (coluna de instante)
        var civilComoInstante = HorarioBrasil.CivilComoInstanteUtc(dia);  // 00:00Z (coluna de data civil)
        (inicioInstante - civilComoInstante).Should().Be(TimeSpan.FromHours(3));

        // Parcela vence 14/06, gravada como DATA CIVIL (meia-noite UTC). No proprio dia 14/06:
        var parcelaVence = HorarioBrasil.CivilComoInstanteUtc(dia);
        // Referencia de DATA CIVIL (HojeInstanteUtc-equivalente): nao vencida no dia do vencimento.
        (parcelaVence < HorarioBrasil.CivilComoInstanteUtc(dia)).Should().BeFalse();
        // Usar a janela de INSTANTE (03:00Z) marcaria vencida no proprio dia: por isso NAO se
        // usa JanelaDiaUtc em coluna de data civil.
        (parcelaVence < inicioInstante).Should().BeTrue();
    }

    [Fact]
    public void Resolver_sem_iana_nem_windows_cai_no_fixo_menos_3_sem_lancar()
    {
        var (tz, fonte) = HorarioBrasil.Resolver(_ => throw new TimeZoneNotFoundException());
        fonte.Should().Be(FonteFuso.FallbackFixo);
        tz.BaseUtcOffset.Should().Be(TimeSpan.FromHours(-3));
    }

    [Fact]
    public void Resolver_so_com_windows_usa_windows()
    {
        var sentinela = TimeZoneInfo.CreateCustomTimeZone("sentinela", TimeSpan.FromHours(-3), "s", "s");
        var (tz, fonte) = HorarioBrasil.Resolver(id =>
            id == "America/Sao_Paulo" ? throw new TimeZoneNotFoundException() : sentinela);
        fonte.Should().Be(FonteFuso.Windows);
        tz.Should().BeSameAs(sentinela);
    }

    [Fact]
    public void Formatar_mostra_data_e_hora_de_Brasilia_como_o_aviso_de_seguranca_da_conta()
    {
        // #2018: os e-mails de reset de senha e troca de contato usam esta formatacao (antes, copia propria com
        // FindSystemTimeZoneById e, sem tzdata, hora em UTC).
        HorarioBrasil.Formatar(new DateTime(2026, 10, 24, 15, 30, 0, DateTimeKind.Utc)).Should().Be("24/10/2026 12:30");
        HorarioBrasil.Formatar(NoiteUtc).Should().Be("09/06/2026 23:30");
    }

    [Fact]
    public void HorarioBrasil_e_OperacionalFuso_sao_a_mesma_zona()
    {
        HorarioBrasil.ZonaId.Should().Be(EasyStock.Domain.Defaults.OperacionalFuso.Zona.Id);
        HorarioBrasil.DataOperacional(NoiteUtc).Should().Be(EasyStock.Domain.Defaults.OperacionalFuso.DataOperacional(NoiteUtc));
        HorarioBrasil.Fonte.Should().Be(EasyStock.Domain.Defaults.OperacionalFuso.Fonte);
    }

    [Fact]
    public void ZonaFixaBrasilia_e_menos_3_sem_horario_de_verao()
    {
        var fixo = HorarioBrasil.ZonaFixaBrasilia();
        fixo.BaseUtcOffset.Should().Be(TimeSpan.FromHours(-3));
        fixo.SupportsDaylightSavingTime.Should().BeFalse();
    }

    [Fact]
    public void Ambiente_de_teste_resolve_o_fuso_real_nao_degradado()
    {
        // Canario: CI/dev devem ter tzdata (Linux) ou a zona Windows. Se cair em FallbackFixo,
        // ha um problema de ambiente (imagem sem tzdata) que o startup de producao deve barrar.
        HorarioBrasil.Degradado.Should().BeFalse();
    }

    [Fact]
    public void OffsetMinutosAtual_em_Brasilia_e_menos_180()
    {
        // Brasil sem DST desde 2019: offset fixo -03:00 = -180 min.
        HorarioBrasil.OffsetMinutosAtual().Should().Be(-180);
    }

    [Fact]
    public void ZonaId_nao_e_vazio()
    {
        HorarioBrasil.ZonaId.Should().NotBeNullOrWhiteSpace();
    }

    // #3792: "ultimos N dias" sao dias civis de Brasilia, hoje incluido. Zero e negativo valem um dia.
    [Theory]
    [InlineData(30, 29)]
    [InlineData(1, 0)]
    [InlineData(0, 0)]
    public void JanelaUltimosDiasUtc_vai_da_meia_noite_do_primeiro_dia_ate_agora(int dias, int diasAntesDeHoje)
    {
        var (ini, fim) = HorarioBrasil.JanelaUltimosDiasUtc(dias);

        ini.Should().Be(HorarioBrasil.InicioRealDoDiaUtc(HorarioBrasil.DataOperacional(fim).AddDays(-diasAntesDeHoje)));
        fim.Should().BeCloseTo(DateTime.UtcNow, TimeSpan.FromMinutes(1));
        fim.Kind.Should().Be(DateTimeKind.Utc);
    }
}
