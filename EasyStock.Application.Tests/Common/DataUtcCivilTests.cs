namespace EasyStock.Application.Tests.Common;

/// <summary>#4058: data civil (validade) vira meia-noite UTC do dia.</summary>
public class DataUtcCivilTests
{
    private static DateTime Utc(int ano, int mes, int dia, int h = 0, int m = 0, int s = 0) =>
        new(ano, mes, dia, h, m, s, DateTimeKind.Utc);

    [Theory]
    [InlineData(0)]
    [InlineData(15)] // sem fuso vale o dia escrito, com ou sem hora
    public void Sem_fuso_grava_o_dia_escrito(int hora)
    {
        var civil = DataUtc.ParaDataCivilUtc(new DateTime(2026, 12, 31, hora, 0, 0, DateTimeKind.Unspecified));

        civil.Should().Be(Utc(2026, 12, 31));
        civil.Kind.Should().Be(DateTimeKind.Utc);
    }

    [Fact]
    public void Meia_noite_utc_preserva_o_dia()
    {
        DataUtc.ParaDataCivilUtc(Utc(2026, 12, 31)).Should().Be(Utc(2026, 12, 31));
    }

    [Theory]
    [InlineData("2026-12-31T03:00:00Z")]
    [InlineData("2027-01-01T02:59:59Z")]
    public void Instante_com_hora_grava_o_dia_de_Brasilia(string instante)
    {
        var utc = DateTime.Parse(instante).ToUniversalTime();

        DataUtc.ParaDataCivilUtc(utc).Should().Be(Utc(2026, 12, 31));
    }

    [Fact]
    public void Local_grava_o_dia_de_Brasilia_do_instante()
    {
        var local = Utc(2027, 1, 1, 2, 59, 59).ToLocalTime();

        DataUtc.ParaDataCivilUtc(local).Should().Be(Utc(2026, 12, 31));
    }
}
