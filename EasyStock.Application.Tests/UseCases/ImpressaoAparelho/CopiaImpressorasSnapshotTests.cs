using System.Text.Json;
using EasyStock.Application.UseCases.ImpressaoAparelho;

namespace EasyStock.Application.Tests.UseCases.ImpressaoAparelho;

/// <summary>
/// #3638: o perfil de impressora de um aparelho sai do snapshot que o app já envia
/// (<c>cdb-impressoras.v2</c> dentro de <c>devices/me/backup</c>). O extrator é puro:
/// snapshot estranho, grande ou sem a chave nunca derruba a rota nem vira resposta meia-boca.
/// </summary>
public class CopiaImpressorasSnapshotTests
{
    private const string PerfilDuasImpressoras =
        """{"versao":2,"impressoras":{"AA:BB:CC:DD:EE:01":{"address":"AA:BB:CC:DD:EE:01","nome":"OIA-8381-B","linguagem":"tspl"},"AA:BB:CC:DD:EE:02":{"address":"AA:BB:CC:DD:EE:02","nome":"WTP05","linguagem":"escpos"}},"papeis":{"etiqueta":"AA:BB:CC:DD:EE:01","cupom":"AA:BB:CC:DD:EE:02"}}""";

    private static string Snapshot(string? perfilJson) =>
        JsonSerializer.Serialize(new
        {
            schema = "cdb-backup-v1",
            capturedAt = 1_764_000_000_000L,
            deviceId = "dev-abc",
            data = perfilJson is null
                ? new Dictionary<string, string> { ["cdb-theme"] = "claro" }
                : new Dictionary<string, string> { ["cdb-theme"] = "claro", ["cdb-impressoras.v2"] = perfilJson }
        });

    [Fact]
    public void SnapshotComPerfil_DevolveOPerfilEAQuantidade()
    {
        CopiaImpressorasSnapshot.TryLer(Snapshot(PerfilDuasImpressoras), out var perfil, out var quantidade)
            .Should().BeTrue();

        quantidade.Should().Be(2);
        perfil!.Value.GetProperty("impressoras").EnumerateObject().Should().HaveCount(2);
        perfil.Value.GetProperty("papeis").GetProperty("etiqueta").GetString()
            .Should().Be("AA:BB:CC:DD:EE:01", "o papel aponta para a impressora, e isso viaja junto");
    }

    [Fact]
    public void SnapshotSemAChaveDeImpressora_NaoTemPerfil()
    {
        CopiaImpressorasSnapshot.TryLer(Snapshot(null), out var perfil, out var quantidade).Should().BeFalse();
        perfil.Should().BeNull();
        quantidade.Should().Be(0);
    }

    [Fact]
    public void PerfilSemImpressoraNenhuma_NaoVale_ParaNaoOferecerCopiaVazia()
    {
        var vazio = """{"versao":2,"impressoras":{},"papeis":{"etiqueta":null,"cupom":null}}""";

        CopiaImpressorasSnapshot.TryLer(Snapshot(vazio), out var perfil, out var quantidade).Should().BeFalse();
        perfil.Should().BeNull();
        quantidade.Should().Be(0);
    }

    [Theory]
    [InlineData("")]
    [InlineData("nao é json")]
    [InlineData("[]")]
    [InlineData("""{"schema":"cdb-backup-v1"}""")]
    [InlineData("""{"data":"texto em vez de objeto"}""")]
    public void SnapshotEstranho_NaoDerruba(string snapshotJson)
    {
        CopiaImpressorasSnapshot.TryLer(snapshotJson, out var perfil, out var quantidade).Should().BeFalse();
        perfil.Should().BeNull();
        quantidade.Should().Be(0);
    }

    [Fact]
    public void PerfilNaoEObjeto_NaoVale()
    {
        CopiaImpressorasSnapshot.TryLer(Snapshot("""["AA:BB:CC:DD:EE:01"]"""), out var perfil, out _).Should().BeFalse();
        perfil.Should().BeNull();
    }

    [Fact]
    public void PerfilVindoDoBanco_DevolveOPerfilEAQuantidade()
    {
        // O repositório extrai a chave no Postgres: o que chega aqui é só o perfil, não o snapshot.
        CopiaImpressorasSnapshot.TryLerPerfil(PerfilDuasImpressoras, out var perfil, out var quantidade)
            .Should().BeTrue();

        quantidade.Should().Be(2);
        perfil!.Value.GetProperty("impressoras").EnumerateObject().Should().HaveCount(2);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("nao é json")]
    [InlineData("[]")]
    [InlineData("\"texto\"")]
    [InlineData("7")]
    [InlineData("true")]
    [InlineData("null")]
    [InlineData("""{"versao":2}""")]
    [InlineData("""{"versao":2,"impressoras":[]}""")]
    [InlineData("""{"versao":2,"impressoras":"AA:BB"}""")]
    public void PerfilEstranhoOuEscalar_NaoVale(string? perfilJson)
    {
        CopiaImpressorasSnapshot.TryLerPerfil(perfilJson, out var perfil, out var quantidade).Should().BeFalse();
        perfil.Should().BeNull();
        quantidade.Should().Be(0);
    }

    [Fact]
    public void PerfilMaiorQueOLimite_NaoVale_ParaNaoDevolverCorpoEnorme()
    {
        var gordo = """{"versao":2,"impressoras":{"AA:BB:CC:DD:EE:01":{"nome":" """
            + new string('x', CopiaImpressorasSnapshot.TamanhoMaximoPerfil)
            + """ "}}}""";

        CopiaImpressorasSnapshot.TryLer(Snapshot(gordo), out var perfil, out var quantidade).Should().BeFalse();
        perfil.Should().BeNull();
        quantidade.Should().Be(0);
    }
}
