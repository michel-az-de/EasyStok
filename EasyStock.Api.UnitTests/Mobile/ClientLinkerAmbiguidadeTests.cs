using EasyStock.Api.Mobile.Services.Linkers;
using EasyStock.Application.Ports.Output;
using EasyStock.Domain.Entities;
using EasyStock.Domain.Entities.Mobile;
using EasyStock.Infra.Postgre.Data;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace EasyStock.Api.UnitTests.Mobile;

/// <summary>
/// #3760: mobile-sync-4 (telefone repetido escolhia um Cliente do ERP qualquer e trocava o documento dele) e
/// mobile-sync-5 (homonimos sem telefone eram fundidos no mesmo Cliente do ERP).
/// </summary>
public sealed class ClientLinkerAmbiguidadeTests : IDisposable
{
    private readonly EasyStockDbContext _db;
    private readonly Guid _empresaId = Guid.NewGuid();

    public ClientLinkerAmbiguidadeTests()
    {
        var currentUser = Substitute.For<ICurrentUserAccessor>();
        currentUser.IsAuthenticated.Returns(true);
        currentUser.EmpresaId.Returns(_empresaId);
        _db = new EasyStockDbContext(
            new DbContextOptionsBuilder<EasyStockDbContext>().UseInMemoryDatabase($"linker-ambig-{Guid.NewGuid()}").Options,
            currentUser);
    }

    public void Dispose() => _db.Dispose();

    private Cliente Erp(string nome, string? telefone, string? doc = null)
    {
        var c = Cliente.Criar(_empresaId, nome);
        c.Telefone = telefone;
        c.Documento = doc;
        _db.Add(c);
        return c;
    }

    private Client App(string id, string nome, string? telefone)
    {
        var c = new Client { Id = id, Name = nome, Phone = telefone, EmpresaId = _empresaId, LastOrder = DateTime.UtcNow };
        _db.Add(c);
        return c;
    }

    private async Task Vincular(IReadOnlyDictionary<string, string>? docs, params string[] ids)
    {
        await _db.SaveChangesAsync();
        await new ClientLinker(_db, NullLogger<ClientLinker>.Instance).ExecuteAsync(ids, _empresaId, docs);
        await _db.SaveChangesAsync();
    }

    [Fact]
    public async Task TelefoneDeCasa_DoisClientesDoErp_VinculaAoDeMesmoNome()
    {
        Erp("Pai", "1133334444");
        var mae = Erp("Mae", "1133334444");
        var app = App("c-1", "mae", "1133334444");
        await Vincular(null, "c-1");

        app.ErpClienteId.Should().Be(mae.Id);
    }

    [Fact]
    public async Task TelefoneDeCasa_NomeNaoDecide_NaoEscolheUmQualquer()
    {
        var pai = Erp("Pai", "1133334444");
        var mae = Erp("Mae", "1133334444");
        var app = App("c-1", "Filho", "1133334444");
        await Vincular(null, "c-1");

        app.ErpClienteId.Should().NotBeNull().And.NotBe(pai.Id).And.NotBe(mae.Id);
    }

    [Fact]
    public async Task DocumentoDoApp_NaoSobrescreveODocumentoQueOErpJaTem()
    {
        var erp = Erp("Mae", "1133334444", doc: "11144477735");
        App("c-1", "Mae", "1133334444");
        await Vincular(new Dictionary<string, string> { ["c-1"] = "52998224725" }, "c-1");

        (await _db.Set<Cliente>().IgnoreQueryFilters().SingleAsync(c => c.Id == erp.Id))
            .Documento.Should().Be("11144477735");
    }

    [Fact]
    public async Task HomonimosSemTelefone_NaoSaoFundidosNoMesmoClienteDoErp()
    {
        Erp("Maria", null);
        var a = App("c-1", "Maria", null);
        var b = App("c-2", "Maria", null);
        await Vincular(null, "c-1", "c-2");

        a.ErpClienteId.Should().NotBeNull();
        b.ErpClienteId.Should().NotBeNull();
        b.ErpClienteId.Should().NotBe(a.ErpClienteId!.Value);
    }

}
