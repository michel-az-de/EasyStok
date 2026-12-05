using EasyStock.Domain.Entities;
using EasyStock.Domain.Entities.Storefront;
using EasyStock.Domain.Enums;
using EasyStock.Domain.Exceptions;
using EasyStock.Domain.ValueObjects;
using FluentAssertions;

namespace EasyStock.Domain.Tests.Entities.Storefront;

/// <summary>
/// Testes da entity <see cref="CardapioItem"/>.
///
/// CardapioItem é a ponte entre <see cref="EasyStock.Domain.Entities.Storefront.Storefront"/>
/// e <see cref="Produto"/> (ERP). Cada item adiciona metadata pública
/// (foto, descrição, tag, filtros) e pode sobrescrever o preço do produto.
///
/// Cobertura: factory + invariantes (tag enum + FiltrosJson) + transições
/// (visível/disponível) + preço efetivo (override OR fallback) + ordem fracionária.
///
/// TDD red phase: todos os cenários abaixo devem FALHAR até a entity ser
/// implementada na green phase.
/// </summary>
public class CardapioItemTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(5)]
    public void TrocarCapaGaleria_SubstituiSomenteAPrimeira_EConservaPrecoEProduto(int quantidade)
    {
        var item = NovoItemValido();
        var produtoId = item.ProdutoId;
        var preco = item.PrecoEfetivo();
        var fotos = Enumerable.Range(1, quantidade).Select(n => $"https://exemplo.test/{n}.webp").ToList();
        foreach (var foto in fotos) item.AdicionarFotoGaleria(foto);

        item.SubstituirCapaGaleria("https://exemplo.test/nova.webp");
        item.SubstituirCapaGaleria("https://exemplo.test/nova.webp");

        item.FotoUrl.Should().Be("https://exemplo.test/nova.webp");
        item.ObterFotosGaleria().Should().Equal(fotos.Skip(1).Prepend(item.FotoUrl));
        item.ProdutoId.Should().Be(produtoId);
        item.PrecoEfetivo().Should().Be(preco);
    }

    // #1550: estado legado, capa gravada fora da galeria. A primeira foto não é a capa e não pode sumir.
    [Fact]
    public void TrocarCapaGaleria_CapaLegadaForaDaGaleria_NaoDescartaOPrimeiroAngulo()
    {
        var item = NovoItemValido();
        item.AdicionarFotoGaleria("https://exemplo.test/a.webp");
        item.AdicionarFotoGaleria("https://exemplo.test/b.webp");
        item.AtualizarMetadata(fotoUrl: "https://exemplo.test/capa-legada.webp");

        item.SubstituirCapaGaleria("https://exemplo.test/nova.webp");

        item.FotoUrl.Should().Be("https://exemplo.test/nova.webp");
        item.ObterFotosGaleria().Should().Equal(
            "https://exemplo.test/nova.webp", "https://exemplo.test/a.webp", "https://exemplo.test/b.webp");
    }

    [Fact]
    public void TrocarCapaGaleria_CapaLegadaComGaleriaCheia_RecusaSemPerderFoto()
    {
        var item = NovoItemValido();
        var fotos = Enumerable.Range(1, 5).Select(n => $"https://exemplo.test/{n}.webp").ToList();
        foreach (var foto in fotos) item.AdicionarFotoGaleria(foto);
        item.AtualizarMetadata(fotoUrl: "https://exemplo.test/capa-legada.webp");
        item.GaleriaSemVagaParaNovaCapa.Should().BeTrue();

        var trocar = () => item.SubstituirCapaGaleria("https://exemplo.test/nova.webp");

        trocar.Should().Throw<RegraDeDominioVioladaException>().WithMessage("*limite de 5 fotos*");
        item.FotoUrl.Should().Be("https://exemplo.test/capa-legada.webp");
        item.ObterFotosGaleria().Should().Equal(fotos);
        // Promover a capa uma foto que já está na galeria não aumenta a contagem.
        item.SubstituirCapaGaleria(fotos[2]);
        item.ObterFotosGaleria().Should().BeEquivalentTo(fotos).And.StartWith(fotos[2]);
    }

    [Theory]
    [InlineData("javascript:alert(1)")]
    [InlineData("file:///etc/passwd")]
    [InlineData("")]
    public void TrocarCapaGaleria_EnderecoInvalido_NaoPerdeCapaOuAngulos(string url)
    {
        var item = NovoItemValido();
        item.AdicionarFotoGaleria("https://exemplo.test/capa.webp");
        item.AdicionarFotoGaleria("https://exemplo.test/angulo.webp");

        var trocar = () => item.SubstituirCapaGaleria(url);

        trocar.Should().Throw<RegraDeDominioVioladaException>();
        item.FotoUrl.Should().Be("https://exemplo.test/capa.webp");
        item.ObterFotosGaleria().Should().Equal("https://exemplo.test/capa.webp", "https://exemplo.test/angulo.webp");
    }

    [Fact]
    public void AdicionarAnguloPreservandoCapaLegada_ContaACapaNoLimite_ERecusaSemEscritaParcial()
    {
        var item = NovoItemValido();
        const string capa = "https://exemplo.test/capa-legada.webp";
        item.AtualizarMetadata(fotoUrl: capa);
        var invalido = () => item.AdicionarFotoGaleria("javascript:alert(1)", preservarCapa: true);
        invalido.Should().Throw<RegraDeDominioVioladaException>();
        item.ObterFotosGaleria().Should().BeEmpty();
        item.FotoUrl.Should().Be(capa);

        var angulos = Enumerable.Range(1, 4).Select(n => $"https://exemplo.test/{n}.webp").ToList();
        foreach (var angulo in angulos) item.AdicionarFotoGaleria(angulo, preservarCapa: true);
        var excedente = () => item.AdicionarFotoGaleria("https://exemplo.test/excedente.webp", preservarCapa: true);

        excedente.Should().Throw<RegraDeDominioVioladaException>();
        item.FotoUrl.Should().Be(capa);
        item.ObterFotosGaleria().Should().Equal(angulos.Prepend(capa));
    }

    [Fact]
    public void Galeria_preserva_angulos_e_define_apenas_a_primeira_como_capa()
    {
        var item = CardapioItem.CriarAvulso(Guid.NewGuid(), "Lasanha", 50m);
        item.AtualizarMetadata(fotoUrl: "https://exemplo.test/anterior.webp");
        for (var n = 1; n <= 4; n++) item.AdicionarFotoGaleria($"https://exemplo.test/{n}.webp");
        item.ObterFotosGaleria().Should().HaveCount(4);
        item.FotoUrl.Should().Be("https://exemplo.test/1.webp");
        item.PrecoEfetivo().Should().Be(50m);
        item.ProdutoId.Should().BeNull();
    }

    [Fact]
    public void Galeria_limita_cinco_fotos_sem_duplicar_url()
    {
        var item = CardapioItem.CriarAvulso(Guid.NewGuid(), "Lasanha", 50m);
        for (var n = 1; n <= 5; n++) item.AdicionarFotoGaleria($"https://exemplo.test/{n}.webp");
        item.AdicionarFotoGaleria("https://exemplo.test/1.webp");
        item.ObterFotosGaleria().Should().HaveCount(5);
        var adicionar = () => item.AdicionarFotoGaleria("https://exemplo.test/6.webp");
        adicionar.Should().Throw<RegraDeDominioVioladaException>();
    }

    [Theory]
    [InlineData("javascript:alert(1)")]
    [InlineData("file:///etc/passwd")]
    [InlineData("")]
    public void Galeria_recusa_endereco_que_nao_seja_http(string url)
    {
        var item = CardapioItem.CriarAvulso(Guid.NewGuid(), "Lasanha", 50m);
        var adicionar = () => item.AdicionarFotoGaleria(url);
        adicionar.Should().Throw<RegraDeDominioVioladaException>();
        item.ObterFotosGaleria().Should().BeEmpty();
    }

    // #3648: a galeria só crescia; com 5 fotos, trocar um ângulo ficava impossível.
    private static (CardapioItem Item, List<string> Fotos) ItemComGaleria(int quantidade)
    {
        var item = CardapioItem.CriarAvulso(Guid.NewGuid(), "Lasanha", 50m);
        var fotos = Enumerable.Range(1, quantidade).Select(n => $"https://exemplo.test/{n}.webp").ToList();
        foreach (var foto in fotos) item.AdicionarFotoGaleria(foto);
        return (item, fotos);
    }

    [Fact]
    public void RemoverFotoGaleria_Angulo_SaiDaGaleriaEConservaACapa()
    {
        var (item, fotos) = ItemComGaleria(5);

        item.RemoverFotoGaleria(fotos[3]).Should().BeTrue();

        item.ObterFotosGaleria().Should().Equal(fotos[0], fotos[1], fotos[2], fotos[4]);
        item.FotoUrl.Should().Be(fotos[0]);
        // Abriu vaga: a foto nova entra.
        item.AdicionarFotoGaleria("https://exemplo.test/nova.webp");
        item.ObterFotosGaleria().Should().HaveCount(CardapioItem.LimiteFotosGaleria);
    }

    [Fact]
    public void RemoverFotoGaleria_Capa_PromoveAProximaFoto()
    {
        var (item, fotos) = ItemComGaleria(3);

        item.RemoverFotoGaleria(fotos[0]).Should().BeTrue();

        item.FotoUrl.Should().Be(fotos[1]);
        item.ObterFotosGaleria().Should().Equal(fotos[1], fotos[2]);
    }

    [Fact]
    public void RemoverFotoGaleria_CapaLegadaForaDaGaleria_ConservaACapa()
    {
        var (item, fotos) = ItemComGaleria(3);
        item.AtualizarMetadata(fotoUrl: "https://exemplo.test/capa-legada.webp");

        item.RemoverFotoGaleria(fotos[0]).Should().BeTrue();

        item.FotoUrl.Should().Be("https://exemplo.test/capa-legada.webp");
        item.ObterFotosGaleria().Should().Equal(fotos[1], fotos[2]);
    }

    [Fact]
    public void RemoverFotoGaleria_UltimaFoto_DeixaOPratoSemFoto()
    {
        var (item, fotos) = ItemComGaleria(1);

        item.RemoverFotoGaleria(fotos[0]).Should().BeTrue();

        item.FotoUrl.Should().BeNull();
        item.ObterFotosGaleria().Should().BeEmpty();
    }

    [Fact]
    public void RemoverFotoGaleria_UrlForaDaGaleria_NaoMudaNada()
    {
        var (item, fotos) = ItemComGaleria(2);
        var alteradoEm = item.AlteradoEm;

        item.RemoverFotoGaleria("https://exemplo.test/outra.webp").Should().BeFalse();

        item.FotoUrl.Should().Be(fotos[0]);
        item.ObterFotosGaleria().Should().Equal(fotos);
        item.AlteradoEm.Should().Be(alteradoEm);
    }

    // ── Helpers ────────────────────────────────────────────────────────

    private static Produto NovoProdutoValido(decimal? precoReferencia = 25m)
    {
        return new Produto
        {
            Id = Guid.NewGuid(),
            EmpresaId = Guid.NewGuid(),
            CategoriaId = Guid.NewGuid(),
            Nome = "Capeletti de Frango",
            Tipo = TipoProduto.Alimento,
            PrecoReferencia = precoReferencia is null ? null : Dinheiro.FromDecimal(precoReferencia.Value),
            Status = StatusProduto.Ativo,
            CriadoEm = DateTime.UtcNow,
            AlteradoEm = DateTime.UtcNow,
        };
    }

    private static CardapioItem NovoItemValido(
        Guid? storefrontId = null,
        Produto? produto = null)
    {
        var prod = produto ?? NovoProdutoValido();
        var item = CardapioItem.CriarAPartirDeProduto(
            storefrontId: storefrontId ?? Guid.NewGuid(),
            produto: prod);
        // PrecoEfetivo()/Nome leem a navegacao Produto (carregada via Include em producao);
        // popular a nav no teste reflete producao e exercita o fallback PrecoReferencia.
        item.Produto = prod;
        return item;
    }

    // ── Factory: happy path ────────────────────────────────────────────

    [Fact]
    public void CriarAPartirDeProduto_define_estado_inicial_seguro()
    {
        var storefrontId = Guid.NewGuid();
        var produto = NovoProdutoValido(precoReferencia: 25m);

        var item = CardapioItem.CriarAPartirDeProduto(storefrontId, produto);

        item.Id.Should().NotBeEmpty();
        item.StorefrontId.Should().Be(storefrontId);
        item.ProdutoId.Should().Be(produto.Id);

        item.Visivel.Should().BeFalse(
            "Baba aprova manualmente cada item depois de importar — default oculto");
        item.Disponivel.Should().BeTrue("disponível por default — fica esgotado só via MarcarEsgotado()");

        item.PrecoStorefront.Should().BeNull("sem override inicial — usa PrecoReferencia do Produto");
        item.Tag.Should().BeNull();
        item.FiltrosJson.Should().Be("[]", "default vazio mas JSON array válido");

        item.CriadoEm.Should().BeCloseTo(DateTime.UtcNow, TimeSpan.FromSeconds(2));
        item.AlteradoEm.Should().BeCloseTo(DateTime.UtcNow, TimeSpan.FromSeconds(2));
    }

    [Fact]
    public void CriarAPartirDeProduto_rejeita_storefront_id_vazio()
    {
        var produto = NovoProdutoValido();

        var act = () => CardapioItem.CriarAPartirDeProduto(Guid.Empty, produto);

        act.Should().Throw<RegraDeDominioVioladaException>()
            .WithMessage("*Storefront*");
    }

    [Fact]
    public void CriarAPartirDeProduto_rejeita_produto_null()
    {
        var act = () => CardapioItem.CriarAPartirDeProduto(Guid.NewGuid(), produto: null!);

        act.Should().Throw<RegraDeDominioVioladaException>()
            .WithMessage("*Produto*");
    }

    [Fact]
    public void CriarAPartirDeProduto_rejeita_produto_sem_id()
    {
        var produto = NovoProdutoValido();
        produto.Id = Guid.Empty;

        var act = () => CardapioItem.CriarAPartirDeProduto(Guid.NewGuid(), produto);

        act.Should().Throw<RegraDeDominioVioladaException>()
            .WithMessage("*Produto*");
    }

    // ── PrecoEfetivo (override OR fallback Produto OR 0) ───────────────

    [Fact]
    public void PrecoEfetivo_usa_PrecoStorefront_quando_override_definido()
    {
        var produto = NovoProdutoValido(precoReferencia: 25m);
        var item = NovoItemValido(produto: produto);
        item.AtualizarMetadata(precoStorefront: 19.90m);

        item.PrecoEfetivo().Should().Be(19.90m,
            "override do storefront tem prioridade sobre preço de referência do produto");
    }

    [Fact]
    public void PrecoEfetivo_usa_PrecoReferencia_quando_sem_override()
    {
        var produto = NovoProdutoValido(precoReferencia: 25m);
        var item = NovoItemValido(produto: produto);

        item.PrecoEfetivo().Should().Be(25m);
    }

    [Fact]
    public void PrecoEfetivo_retorna_zero_quando_sem_override_e_produto_sem_preco_referencia()
    {
        var produto = NovoProdutoValido(precoReferencia: null);
        var item = NovoItemValido(produto: produto);

        item.PrecoEfetivo().Should().Be(0m, "produto sem preço base é caso de borda, mas não pode crashar");
    }

    // ── Visibilidade ──────────────────────────────────────────────────

    [Fact]
    public void TornarVisivel_altera_estado_e_atualiza_data()
    {
        var item = NovoItemValido();
        var antes = item.AlteradoEm;
        Thread.Sleep(10);

        item.TornarVisivel();

        item.Visivel.Should().BeTrue();
        item.AlteradoEm.Should().BeAfter(antes);
    }

    [Fact]
    public void Ocultar_eh_idempotente()
    {
        var item = NovoItemValido();
        // já está oculto por default
        var antes = item.AlteradoEm;
        Thread.Sleep(10);

        item.Ocultar();

        item.Visivel.Should().BeFalse();
        item.AlteradoEm.Should().Be(antes, "ocultar item já oculto não modifica timestamps");
    }

    // ── Disponibilidade ───────────────────────────────────────────────

    [Fact]
    public void MarcarEsgotado_torna_indisponivel_e_atualiza_data()
    {
        var item = NovoItemValido();
        var antes = item.AlteradoEm;
        Thread.Sleep(10);

        item.MarcarEsgotado();

        item.Disponivel.Should().BeFalse();
        item.AlteradoEm.Should().BeAfter(antes);
    }

    [Fact]
    public void MarcarDisponivel_apos_esgotado_volta_disponivel()
    {
        var item = NovoItemValido();
        item.MarcarEsgotado();
        item.Disponivel.Should().BeFalse();

        Thread.Sleep(10);
        item.MarcarDisponivel();

        item.Disponivel.Should().BeTrue();
    }

    // ── Tag (enum string) ─────────────────────────────────────────────

    [Theory]
    [InlineData("assinatura")]
    [InlineData("novo")]
    [InlineData("vegetariano")]
    public void AtualizarMetadata_aceita_tags_permitidas(string tag)
    {
        var item = NovoItemValido();

        var act = () => item.AtualizarMetadata(tag: tag);

        act.Should().NotThrow();
        item.Tag.Should().Be(tag);
    }

    [Theory]
    [InlineData("destaque")] // não está na lista
    [InlineData("vegano")]   // typo proibido — só vegetariano
    [InlineData("foo bar")]  // qualquer outro lixo
    public void AtualizarMetadata_rejeita_tag_fora_da_lista_permitida(string tag)
    {
        var item = NovoItemValido();

        var act = () => item.AtualizarMetadata(tag: tag);

        act.Should().Throw<RegraDeDominioVioladaException>()
            .WithMessage("*Tag*");
    }

    [Fact]
    public void AtualizarMetadata_normaliza_tag_para_lowercase()
    {
        var item = NovoItemValido();

        item.AtualizarMetadata(tag: "ASSINATURA");

        item.Tag.Should().Be("assinatura", "entity normaliza tag para lowercase antes de validar");
    }

    [Fact]
    public void LimparTag_remove_tag_e_atualiza_data()
    {
        var item = NovoItemValido();
        item.AtualizarMetadata(tag: "assinatura");
        item.Tag.Should().Be("assinatura");
        var antes = item.AlteradoEm;
        Thread.Sleep(10);

        item.LimparTag();

        item.Tag.Should().BeNull();
        item.AlteradoEm.Should().BeAfter(antes);
    }

    // ── FiltrosJson ───────────────────────────────────────────────────

    [Fact]
    public void AtualizarMetadata_aceita_filtros_json_array_vazio()
    {
        var item = NovoItemValido();

        var act = () => item.AtualizarMetadata(filtrosJson: "[]");

        act.Should().NotThrow();
        item.FiltrosJson.Should().Be("[]");
    }

    [Fact]
    public void AtualizarMetadata_aceita_filtros_json_array_de_strings()
    {
        var item = NovoItemValido();

        item.AtualizarMetadata(filtrosJson: "[\"sem-gluten\",\"vegano\"]");

        item.FiltrosJson.Should().Be("[\"sem-gluten\",\"vegano\"]");
    }

    [Theory]
    [InlineData("not-json")]
    [InlineData("{\"key\":\"value\"}")]          // objeto, não array
    [InlineData("[1, 2, 3]")]                    // array, mas de números
    [InlineData("[\"ok\", 42]")]                 // array misto
    public void AtualizarMetadata_rejeita_filtros_json_invalido(string filtros)
    {
        var item = NovoItemValido();

        var act = () => item.AtualizarMetadata(filtrosJson: filtros);

        act.Should().Throw<RegraDeDominioVioladaException>()
            .WithMessage("*Filtros*");
    }

    // ── DefinirOrdem (double pra inserir entre 2 sem renumerar) ────────

    [Fact]
    public void DefinirOrdem_aceita_valor_fracionario()
    {
        var item = NovoItemValido();

        item.DefinirOrdem(1.5);

        item.OrdemExibicao.Should().Be(1.5);
    }

    [Fact]
    public void DefinirOrdem_permite_inserir_entre_dois_sem_renumerar()
    {
        // Cenário: tenho ordens 1.0 e 2.0 e quero inserir no meio. Posso usar 1.5
        // sem mexer nos outros. Esse é o motivo de OrdemExibicao ser double.
        var item = NovoItemValido();
        item.DefinirOrdem(1.0);
        var antes = item.AlteradoEm;
        Thread.Sleep(10);

        item.DefinirOrdem(1.5);

        item.OrdemExibicao.Should().Be(1.5);
        item.AlteradoEm.Should().BeAfter(antes);
    }

    [Fact]
    public void DefinirOrdem_rejeita_valor_negativo()
    {
        var item = NovoItemValido();

        var act = () => item.DefinirOrdem(-0.1);

        act.Should().Throw<RegraDeDominioVioladaException>();
    }

    // ── AtualizarMetadata bulk ────────────────────────────────────────

    [Fact]
    public void AtualizarMetadata_atualiza_todos_campos_opcionais_e_marca_data()
    {
        var item = NovoItemValido();
        var antes = item.AlteradoEm;
        Thread.Sleep(10);

        item.AtualizarMetadata(
            descricaoPublica: "Massa fresca recheada com frango caipira desfiado.",
            ingredientes: "Farinha 00, ovo caipira, frango caipira, sal.",
            alergenos: "Glúten, ovo.",
            sugestaoMolho: "Molho de tomate fresco com manjericão.",
            tempoPreparo: "3 minutos",
            fotoUrl: "https://cdn.example.com/capeletti.jpg",
            precoStorefront: 22.50m,
            tag: "assinatura",
            filtrosJson: "[\"recheado\",\"caipira\"]",
            pesoExibicao: "500g");

        item.DescricaoPublica.Should().Be("Massa fresca recheada com frango caipira desfiado.");
        item.Ingredientes.Should().Be("Farinha 00, ovo caipira, frango caipira, sal.");
        item.Alergenos.Should().Be("Glúten, ovo.");
        item.SugestaoMolho.Should().Be("Molho de tomate fresco com manjericão.");
        item.TempoPreparo.Should().Be("3 minutos");
        item.FotoUrl.Should().Be("https://cdn.example.com/capeletti.jpg");
        item.PrecoStorefront.Should().Be(22.50m);
        item.Tag.Should().Be("assinatura");
        item.FiltrosJson.Should().Be("[\"recheado\",\"caipira\"]");
        item.PesoExibicao.Should().Be("500g");
        item.AlteradoEm.Should().BeAfter(antes);
    }

    [Fact]
    public void AtualizarMetadata_rejeita_descricao_publica_maior_que_240()
    {
        var item = NovoItemValido();

        var act = () => item.AtualizarMetadata(descricaoPublica: new string('a', 241));

        act.Should().Throw<RegraDeDominioVioladaException>();
    }

    [Fact]
    public void AtualizarMetadata_rejeita_preco_storefront_negativo()
    {
        var item = NovoItemValido();

        var act = () => item.AtualizarMetadata(precoStorefront: -1m);

        act.Should().Throw<RegraDeDominioVioladaException>();
    }

    // #2002 comanda-05: o cadastro recusa preço R$ 0 (CriarAvulso); a edição gravava R$ 0,00 e o site mostrava o prato de graça.
    [Fact]
    public void AtualizarMetadata_rejeita_preco_storefront_zero()
    {
        var item = NovoItemValido();

        var act = () => item.AtualizarMetadata(precoStorefront: 0m);

        act.Should().Throw<RegraDeDominioVioladaException>().WithMessage("*maior que zero*");
    }

    // #3477: 0,001 passava na checagem e era gravado como R$ 0,00.
    [Fact]
    public void Preco_que_arredonda_para_zero_e_recusado_ao_criar_e_ao_editar()
    {
        var item = NovoItemValido();
        var anterior = item.PrecoStorefront;

        var criar = () => CardapioItem.CriarAvulso(Guid.NewGuid(), "Lasanha", 0.001m);
        var editar = () => item.AtualizarMetadata(precoStorefront: 0.001m);

        criar.Should().Throw<RegraDeDominioVioladaException>().WithMessage("*positivo*");
        editar.Should().Throw<RegraDeDominioVioladaException>().WithMessage("*maior que zero*");
        item.PrecoStorefront.Should().Be(anterior);
    }

    [Fact]
    public void Edicao_grava_o_preco_com_2_casas()
    {
        var item = NovoItemValido();

        item.AtualizarMetadata(precoStorefront: 28.005m);

        item.PrecoStorefront.Should().Be(28.01m);
    }

    // #2002 comanda-06: pedido_itens.Nome cabe 150 e o nome do prato aceitava 200; o INSERT do pedido estourava.
    [Fact]
    public void Nome_do_item_vai_ate_150_caracteres_o_teto_do_nome_no_pedido()
    {
        var noTeto = new string('a', 150);
        var passou = CardapioItem.CriarAvulso(Guid.NewGuid(), noTeto, 10m);
        passou.AtualizarMetadata(nomePublico: noTeto);

        var criar = () => CardapioItem.CriarAvulso(Guid.NewGuid(), new string('a', 151), 10m);
        var editar = () => passou.AtualizarMetadata(nomePublico: new string('a', 151));

        criar.Should().Throw<RegraDeDominioVioladaException>().WithMessage("*150*");
        editar.Should().Throw<RegraDeDominioVioladaException>().WithMessage("*150*");
    }

    // ── CriarAvulso: item sem vínculo com ERP (ADR-0031) ──────────────

    [Fact]
    public void CriarAvulso_sucesso_ProdutoId_nulo()
    {
        var item = CardapioItem.CriarAvulso(
            storefrontId: Guid.NewGuid(),
            nome: "Lasanha Bolonhesa",
            precoEmReais: 35.00m,
            categoria: "Lasanhas");

        item.ProdutoId.Should().BeNull("item avulso não tem vínculo com produto do ERP");
        item.NomePublico.Should().Be("lasanha bolonhesa", "armazenado em lowercase");
        item.CategoriaTexto.Should().Be("lasanhas", "armazenado em lowercase");
        item.PrecoStorefront.Should().Be(35.00m, "preço é obrigatório para avulso");
        item.Visivel.Should().BeFalse("safe default — tenant publica manualmente");
        item.Disponivel.Should().BeTrue("disponível por padrão");
        item.FiltrosJson.Should().Be("[]");
    }

    // #1991-5: o nome guardado em minúsculas chegava assim ao cliente, à comanda e ao Mercado Pago. O nome efetivo é o
    // da vitrine; o que já tem maiúscula (nome de Produto) fica como está.
    [Theory]
    [InlineData("Lasanha Bolonhesa Clássica", "Lasanha Bolonhesa Clássica")]
    [InlineData("talharim 500 g", "Talharim 500 g")]
    [InlineData("pão de alho", "Pão de Alho")]
    public void NomeEfetivo_ComoNaVitrine(string cadastrado, string esperado)
    {
        var item = CardapioItem.CriarAvulso(storefrontId: Guid.NewGuid(), nome: cadastrado, precoEmReais: 35.00m);

        item.NomeEfetivo().Should().Be(esperado);
    }

    [Fact]
    public void CriarAvulso_nome_nulo_throws()
    {
        var act = () => CardapioItem.CriarAvulso(
            storefrontId: Guid.NewGuid(),
            nome: null!,
            precoEmReais: 35.00m);

        act.Should().Throw<RegraDeDominioVioladaException>()
            .WithMessage("*Nome*");
    }

    [Fact]
    public void CriarAvulso_nome_whitespace_throws()
    {
        var act = () => CardapioItem.CriarAvulso(
            storefrontId: Guid.NewGuid(),
            nome: "   ",
            precoEmReais: 35.00m);

        act.Should().Throw<RegraDeDominioVioladaException>()
            .WithMessage("*Nome*");
    }

    [Fact]
    public void CriarAvulso_preco_zero_throws()
    {
        var act = () => CardapioItem.CriarAvulso(
            storefrontId: Guid.NewGuid(),
            nome: "Lasanha",
            precoEmReais: 0m);

        act.Should().Throw<RegraDeDominioVioladaException>()
            .WithMessage("*Preço*positivo*");
    }

    [Fact]
    public void CriarAvulso_preco_negativo_throws()
    {
        var act = () => CardapioItem.CriarAvulso(
            storefrontId: Guid.NewGuid(),
            nome: "Lasanha",
            precoEmReais: -1m);

        act.Should().Throw<RegraDeDominioVioladaException>()
            .WithMessage("*Preço*positivo*");
    }

    [Fact]
    public void CriarAvulso_sem_categoria_categoria_texto_null()
    {
        var item = CardapioItem.CriarAvulso(
            storefrontId: Guid.NewGuid(),
            nome: "Capeletti",
            precoEmReais: 28.00m);

        item.CategoriaTexto.Should().BeNull();
        item.NomePublico.Should().Be("capeletti");
    }

    [Fact]
    public void CriarAPartirDeProduto_backward_compat_com_produto_existente()
    {
        // Garante que a factory original (modo vinculado) não regrediu
        var produto = NovoProdutoValido();
        var item = CardapioItem.CriarAPartirDeProduto(Guid.NewGuid(), produto);
        item.Produto = produto;

        item.ProdutoId.Should().Be(produto.Id);
        item.NomePublico.Should().BeNull("vinculado não preenche NomePublico por padrão");
        item.CategoriaTexto.Should().BeNull("vinculado não preenche CategoriaTexto por padrão");
        item.PrecoEfetivo().Should().Be(produto.PrecoReferencia!.Valor);
    }

    /// <summary>
    /// Unit-pinning: fixa a conversão R$→centavos na camada de domínio.
    /// PrecoEfetivo() retorna decimal em R$, não centavos.
    /// A conversão ×100 acontece na projeção do DTO (ListarCardapioPublicoUseCase).
    /// </summary>
    [Fact]
    public void PrecoEfetivo_avulso_retorna_decimal_em_reais_nao_centavos()
    {
        var item = CardapioItem.CriarAvulso(
            storefrontId: Guid.NewGuid(),
            nome: "Lasanha",
            precoEmReais: 35.00m);

        // PrecoEfetivo = 35.00m (R$), NÃO 3500 (centavos)
        item.PrecoEfetivo().Should().Be(35.00m,
            "domínio armazena e retorna em R$; centavos são responsabilidade do DTO");
    }

    // ── S15: linha de produto e tempo de preparo numérico ─────────────

    [Fact]
    public void LinhaPadraoParaServir()
    {
        var item = CardapioItem.CriarAvulso(Guid.NewGuid(), "Lasanha", 35m);

        item.Linha.Should().Be(EasyStock.Domain.Enums.Storefront.LinhaProduto.ParaServir);
        item.TempoPreparoMinutos.Should().BeNull("null = usa o TempoPreparoPadraoMinutos da configuração");
        item.InstrucaoFinalizacao.Should().BeNull();
    }

    [Fact]
    public void DefinirPreparo_AplicaCamposENullNaoMexe()
    {
        var item = CardapioItem.CriarAvulso(Guid.NewGuid(), "Nhoque congelado", 30m);

        item.DefinirPreparo(EasyStock.Domain.Enums.Storefront.LinhaProduto.PrepararEmCasa, 45, "Forno 200 graus por 25 min");
        item.DefinirPreparo(null, null, null);

        item.Linha.Should().Be(EasyStock.Domain.Enums.Storefront.LinhaProduto.PrepararEmCasa);
        item.TempoPreparoMinutos.Should().Be(45);
        item.InstrucaoFinalizacao.Should().Be("Forno 200 graus por 25 min");
    }

    [Fact]
    public void DefinirPreparo_TempoNaoPositivo_Lanca()
    {
        var item = CardapioItem.CriarAvulso(Guid.NewGuid(), "Lasanha", 35m);

        var act = () => item.DefinirPreparo(null, 0, null);

        act.Should().Throw<RegraDeDominioVioladaException>();
    }

    // M1.2 (#1482, US-029): a novidade guarda o prazo e limpa com null (o console calcula quando some).
    [Fact]
    public void Novidade_GuardaOPrazo_ELimpaComNull()
    {
        var item = CardapioItem.CriarAvulso(Guid.NewGuid(), "Torta", 60m);
        item.DefinirNovidade(new DateOnly(2026, 10, 20));

        item.NovidadeAte.Should().Be(new DateOnly(2026, 10, 20));
        item.DefinirNovidade(null);
        item.NovidadeAte.Should().BeNull();
    }

    // M1.2 (#1482, D-M1-07): arquivar não mexe no site nem no dia, e repor volta.
    [Fact]
    public void Arquivar_NaoMexeNoSiteNemNoDia_ERepoeVolta()
    {
        var item = CardapioItem.CriarAvulso(Guid.NewGuid(), "Torta", 60m);
        item.TornarVisivel();

        item.Arquivar(new DateTime(2026, 10, 8, 12, 0, 0, DateTimeKind.Utc));
        item.EstaArquivado.Should().BeTrue();
        item.Visivel.Should().BeTrue();
        item.Disponivel.Should().BeTrue();

        item.Repor();
        item.EstaArquivado.Should().BeFalse();
    }
}
