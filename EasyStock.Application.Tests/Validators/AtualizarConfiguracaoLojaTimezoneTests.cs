using EasyStock.Application.UseCases.ConfiguracoesLoja;
using EasyStock.Application.Validators;

namespace EasyStock.Application.Tests.Validators;

/// <summary>atend-operacao-4 (#3768): o fuso da configuracao so e aceito se for um identificador de fuso valido.</summary>
public class AtualizarConfiguracaoLojaTimezoneTests
{
    private static AtualizarConfiguracaoLojaCommand Comando(string? timezone) => new(
        Guid.NewGuid(), Guid.NewGuid(), null, null, null, null, null, null, null, null, null, null, timezone);

    [Theory]
    [InlineData("Foo/Bar")]
    [InlineData("nao e fuso")]
    public void Recusa_fuso_invalido_com_erro_de_validacao(string timezone)
    {
        var resultado = new AtualizarConfiguracaoLojaCommandValidator().Validate(Comando(timezone));

        resultado.IsValid.Should().BeFalse();
        resultado.Errors.Should().ContainSingle(e => e.PropertyName == nameof(AtualizarConfiguracaoLojaCommand.Timezone));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("America/Sao_Paulo")]
    [InlineData("UTC")]
    public void Aceita_fuso_valido_ou_ausente(string? timezone)
    {
        new AtualizarConfiguracaoLojaCommandValidator().Validate(Comando(timezone)).IsValid.Should().BeTrue();
    }
}
