using EasyStock.Application.Services.Atendimento;
using EasyStock.Application.Services.Atendimento.Ferramentas;

namespace EasyStock.Application.Tests.Services.Atendimento.Ferramentas;

/// <summary>#3681 (R06): a descrição das ferramentas de equipe não manda o Assistente avisar o cliente; o sistema manda a mensagem.</summary>
public class EscalarParaDonaFerramentaTests
{
    [Fact]
    public void Descricao_NaoMandaAvisarOCliente()
    {
        var descricao = new EscalarParaDonaFerramenta(Substitute.For<IEscaladorConversa>()).Descricao;

        descricao.Should().NotContain("avise o cliente").And.NotContain("frase curta").And.Contain("sistema");
    }
}
