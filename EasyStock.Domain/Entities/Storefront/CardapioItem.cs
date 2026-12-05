using System.Text.Json;
using EasyStock.Domain.Enums.Storefront;

namespace EasyStock.Domain.Entities.Storefront;

/// <summary>
/// Item de cardápio público de um <see cref="Storefront"/>.
/// Suporta dois modos que coexistem no mesmo storefront:
///
/// <list type="bullet">
/// <item><term>Avulso</term>
/// <description>Sem <see cref="ProdutoId"/>. Nome e preço são próprios do item
/// (<see cref="NomePublico"/> obrigatório, <see cref="PrecoStorefront"/> obrigatório).
/// Útil para tenants sem ERP (ex: Casa da Baba adicionando "Lasanha Bolonhesa").</description></item>
/// <item><term>Vinculado</term>
/// <description>Com <see cref="ProdutoId"/> (FK para Produto do ERP).
/// <see cref="NomePublico"/> e <see cref="PrecoStorefront"/> são overrides opcionais;
/// quando null, herda de <c>Produto.Nome</c> e <c>Produto.PrecoReferencia</c>.</description></item>
/// </list>
///
/// <para>
/// <strong>Invariante de banco</strong>: CHECK constraint garante
/// <c>produto_id IS NOT NULL OR nome_publico IS NOT NULL</c>.
/// </para>
///
/// <para>
/// <strong>Default oculto</strong>: <see cref="Visivel"/> = false ao criar.
/// Tenant publica manualmente — evita itens sem foto/descrição revisados irem ao ar.
/// </para>
///
/// <para>
/// <strong>OrdemExibicao é double</strong> deliberadamente — permite inserir
/// entre 1.0 e 2.0 usando 1.5 sem renumerar a lista inteira.
/// </para>
/// </summary>
public class CardapioItem
{
    /// <summary>Tags públicas permitidas (filtros visuais na UI).</summary>
    private static readonly HashSet<string> TagsPermitidas =
        new(StringComparer.Ordinal) { "assinatura", "novo", "vegetariano" };

    public Guid Id { get; private set; }
    public Guid StorefrontId { get; private set; }

    /// <summary>
    /// FK para Produto do ERP. Null = item avulso (sem vínculo com ERP).
    /// Invariante: <see cref="NomePublico"/> obrigatório quando null.
    /// </summary>
    public Guid? ProdutoId { get; private set; }

    /// <summary>
    /// Nome exibido no cardápio público. Armazenado em lowercase.
    /// Obrigatório para itens avulsos (<see cref="ProdutoId"/> = null).
    /// Para vinculados: override de <c>Produto.Nome</c> quando presente.
    /// </summary>
    public string? NomePublico { get; private set; }

    /// <summary>
    /// Categoria de exibição no cardápio. Armazenada em lowercase.
    /// Para avulsos: categoria livre do tenant.
    /// Para vinculados: override de <c>Produto.Categoria.Nome</c> quando presente.
    /// </summary>
    public string? CategoriaTexto { get; private set; }

    /// <summary>
    /// FK opcional para <see cref="CardapioSecao"/> (ADR-0035). Null = item sem seção.
    /// Quando presente, é a 1ª fonte de <see cref="CategoriaEfetiva"/> (antes de
    /// <see cref="CategoriaTexto"/> e de <c>Produto.Categoria.Nome</c>).
    /// </summary>
    public Guid? SecaoId { get; private set; }

    public bool Visivel { get; private set; }
    public bool Disponivel { get; private set; }

    /// <summary>
    /// Ordem de exibição em <see langword="double"/> intencionalmente — inserir
    /// entre 1.0 e 2.0 usando 1.5 evita renumerar todos os itens vizinhos.
    /// </summary>
    public double OrdemExibicao { get; private set; }

    public string? DescricaoPublica { get; private set; }
    public string? Ingredientes { get; private set; }
    public string? Alergenos { get; private set; }
    public string? SugestaoMolho { get; private set; }
    public string? TempoPreparo { get; private set; }

    /// <summary>Linha do item (S15, US-024). Default <see cref="LinhaProduto.ParaServir"/>.</summary>
    public LinhaProduto Linha { get; private set; } = LinhaProduto.ParaServir;

    /// <summary>Conservação até o cliente (S53): separa congelado de refrigerado na comanda. Default ambiente.</summary>
    public ConservacaoProduto Conservacao { get; private set; } = ConservacaoProduto.Ambiente;

    /// <summary>
    /// Preparo em minutos (S15, RN-06). Null = usa <c>ConfiguracaoAtendimento.TempoPreparoPadraoMinutos</c>.
    /// <see cref="TempoPreparo"/> continua sendo só o texto de exibição.
    /// </summary>
    public int? TempoPreparoMinutos { get; private set; }

    /// <summary>Como o cliente finaliza em casa (RN-18). Faz sentido na linha <see cref="LinhaProduto.PrepararEmCasa"/>.</summary>
    public string? InstrucaoFinalizacao { get; private set; }
    public string? FotoUrl { get; private set; }
    public string FotosJson { get; private set; } = "[]";

    /// <summary>#2002 comanda-06: o nome vira <c>pedido_itens.Nome</c> (150); com mais que isso o INSERT do pedido estourava.</summary>
    public const int LimiteNome = 150;

    public const int LimiteFotosGaleria = 5;
    public const string MensagemLimiteFotos = "O item já possui o limite de 5 fotos.";

    public IReadOnlyList<string> ObterFotosGaleria() =>
        JsonSerializer.Deserialize<string[]>(FotosJson) ?? [];

    /// <summary>
    /// Legado: capa gravada fora da galeria. Trocar a capa por uma foto nova não tem quem substituir e
    /// precisa de uma vaga; com a galeria cheia, a troca é recusada em vez de descartar um ângulo.
    /// </summary>
    public bool GaleriaSemVagaParaNovaCapa =>
        ObterFotosGaleria() is { Count: >= LimiteFotosGaleria } fotos && fotos[0] != FotoUrl;

    public void AdicionarFotoGaleria(string url, bool preservarCapa = false)
    {
        ValidarUrlFoto(url);
        var fotos = ObterFotosGaleria().ToList();
        if (preservarCapa && fotos.Count == 0 && !string.IsNullOrWhiteSpace(FotoUrl))
            fotos.Add(FotoUrl);
        if (fotos.Contains(url)) return;
        if (fotos.Count >= LimiteFotosGaleria)
            throw new RegraDeDominioVioladaException(MensagemLimiteFotos);
        fotos.Add(url);
        FotosJson = JsonSerializer.Serialize(fotos);
        if (fotos.Count == 1) FotoUrl = url;
        AlteradoEm = DateTime.UtcNow;
    }

    public void SubstituirCapaGaleria(string url)
    {
        ValidarUrlFoto(url);
        // A primeira foto só é a capa antiga quando coincide com FotoUrl. No legado (capa fora da galeria)
        // ela é um ângulo e fica: a capa nova entra na frente, respeitando o limite.
        var atuais = ObterFotosGaleria();
        var fotos = atuais.Skip(atuais.Count > 0 && atuais[0] == FotoUrl ? 1 : 0).Where(f => f != url).Prepend(url).ToList();
        if (fotos.Count > LimiteFotosGaleria)
            throw new RegraDeDominioVioladaException(MensagemLimiteFotos);
        FotosJson = JsonSerializer.Serialize(fotos);
        FotoUrl = url;
        AlteradoEm = DateTime.UtcNow;
    }

    /// <summary>
    /// #3648: tira uma foto da galeria. Se ela era a capa, a próxima assume (sem próxima, o prato fica sem foto).
    /// No legado (capa fora da galeria) a capa fica. URL que não está na galeria não muda nada.
    /// </summary>
    /// <returns><c>true</c> se a foto saiu.</returns>
    public bool RemoverFotoGaleria(string url)
    {
        var fotos = ObterFotosGaleria().ToList();
        if (!fotos.Remove(url)) return false;
        FotosJson = JsonSerializer.Serialize(fotos);
        if (FotoUrl == url) FotoUrl = fotos.FirstOrDefault();
        AlteradoEm = DateTime.UtcNow;
        return true;
    }

    private static void ValidarUrlFoto(string url)
    {
        ValidarTamanho(url, max: 500, nome: "URL da foto");
        if (!url.StartsWith("/files/", StringComparison.Ordinal) &&
            (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
             (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp)))
            throw new RegraDeDominioVioladaException("URL da foto inválida.");
    }

    /// <summary>Override do preço do <see cref="Produto"/>. Null = usa <c>Produto.PrecoReferencia</c>.</summary>
    public decimal? PrecoStorefront { get; private set; }

    /// <summary>Tag (assinatura, novo, vegetariano). Null = sem tag.</summary>
    public string? Tag { get; private set; }

    /// <summary>
    /// Tirado do cardápio (M1.2, D-M1-07). Diferente de <see cref="Visivel"/> (só o site): arquivado
    /// sai do site, da comanda e do agente, mas continua achável por pedido antigo e pode voltar.
    /// </summary>
    public DateTime? ArquivadoEm { get; private set; }

    /// <summary>Item novo ainda não confirmado pela dona (M1.2, RN-15, D-M1-08): o agente não oferece.</summary>
    public bool EmValidacao { get; private set; }

    /// <summary>Novidade até esta data, inclusive (M1.2, US-029). Depois some sozinha.</summary>
    public DateOnly? NovidadeAte { get; private set; }

    public bool EstaArquivado => ArquivadoEm.HasValue;

    /// <summary>
    /// A categoria do prato está escondida (M1.3, #1483): esconde os pratos dela do site e da comanda. É regra de venda,
    /// não só de listagem: o checkout também recusa (#2002). Precisa da <see cref="Secao"/> carregada.
    /// </summary>
    public bool EmSecaoOculta => Secao is { Visivel: false };

    /// <summary>
    /// #2018 (comanda-09): a ÚNICA regra de "o prato pode ser vendido agora": visível, não arquivado, marcado como
    /// disponível, com ao menos uma porção à venda (<see cref="TemDisponibilidade"/>) e fora de categoria escondida
    /// (<see cref="EmSecaoOculta"/>, que precisa da <see cref="Secao"/> carregada; sem ela, não barra). A listagem do site e
    /// da comanda, o checkout, o agente e o aviso de interesse chamam isto.
    /// </summary>
    public bool EstaOfertado() => Visivel && !EstaArquivado && Disponivel && TemDisponibilidade() && !EmSecaoOculta;

    /// <summary>
    /// Há disponibilidade para venda: item sem opções segue <see cref="Disponivel"/>;
    /// item guarda-chuva precisa de ao menos uma opção disponível. Parte de <see cref="EstaOfertado"/>.
    /// </summary>
    public bool TemDisponibilidade() => !TemVariacoes() || Variacoes.Any(v => v.Disponivel);

    /// <summary>
    /// Liga o prato avulso a um produto do estoque (M2.2, D-M1-01: o que a casa produz é vinculado).
    /// O nome e o preço do cardápio continuam os do item. Prato já vinculado não troca de produto.
    /// </summary>
    public void VincularProduto(Guid produtoId)
    {
        if (produtoId == Guid.Empty)
            throw new RegraDeDominioVioladaException("Produto deve ter Id válido.");
        if (ProdutoId == produtoId) return;
        if (ProdutoId.HasValue)
            throw new RegraDeDominioVioladaException("O prato já está ligado a outro produto do estoque.");
        ProdutoId = produtoId;
        AlteradoEm = DateTime.UtcNow;
    }

    public void Arquivar(DateTime agora)
    {
        if (EstaArquivado) return;
        ArquivadoEm = agora;
        AlteradoEm = agora;
    }

    public void Repor()
    {
        if (!EstaArquivado) return;
        ArquivadoEm = null;
        AlteradoEm = DateTime.UtcNow;
    }

    public void MarcarEmValidacao()
    {
        if (EmValidacao) return;
        EmValidacao = true;
        AlteradoEm = DateTime.UtcNow;
    }

    public void ConfirmarValidacao()
    {
        if (!EmValidacao) return;
        EmValidacao = false;
        AlteradoEm = DateTime.UtcNow;
    }

    public void DefinirNovidade(DateOnly? ate)
    {
        if (NovidadeAte == ate) return;
        NovidadeAte = ate;
        AlteradoEm = DateTime.UtcNow;
    }

    /// <summary>JSON array de strings, ex: <c>["sem-gluten","vegano"]</c>. Default <c>"[]"</c>.</summary>
    public string FiltrosJson { get; private set; } = "[]";

    /// <summary>Peso para exibição (ex: "500g"). Não usado em cálculo de frete.</summary>
    public string? PesoExibicao { get; private set; }

    public DateTime CriadoEm { get; private set; }
    public DateTime AlteradoEm { get; private set; }

    /// <summary>Navegação para Produto. EF carrega via <c>Include</c>.</summary>
    public Produto? Produto { get; set; }

    /// <summary>Navegação para a seção do cardápio (ADR-0035). EF carrega via <c>Include</c>.</summary>
    public CardapioSecao? Secao { get; set; }

    /// <summary>
    /// Opções selecionáveis do item guarda-chuva (ADR-0035). Vazio = item de preço único
    /// (comportamento legado preservado). EF carrega via <c>Include</c>.
    /// </summary>
    public ICollection<CardapioItemVariacao> Variacoes { get; private set; } = new List<CardapioItemVariacao>();

    // EF Core ctor sem parâmetros
    private CardapioItem() { }

    /// <summary>
    /// Factory: cria item <strong>avulso</strong> sem vínculo com Produto do ERP.
    /// Útil para tenants que não usam inventário (ex: Casa da Baba).
    /// </summary>
    /// <param name="storefrontId">Storefront onde o item será exibido.</param>
    /// <param name="nome">Nome exibido no cardápio. Armazenado em lowercase.</param>
    /// <param name="precoEmReais">Preço em R$ (decimal, ex: 35.00m). Deve ser positivo.</param>
    /// <param name="categoria">Categoria opcional. Armazenada em lowercase.</param>
    public static CardapioItem CriarAvulso(
        Guid storefrontId,
        string nome,
        decimal precoEmReais,
        string? categoria = null)
    {
        if (storefrontId == Guid.Empty)
            throw new RegraDeDominioVioladaException("StorefrontId é obrigatório.");

        if (string.IsNullOrWhiteSpace(nome))
            throw new RegraDeDominioVioladaException("Nome é obrigatório para item avulso.");

        ValidarTamanho(nome, max: LimiteNome, nome: "Nome do item");

        // BUG-010: moeda com no máximo 2 casas (a coluna decimal(10,2) arredonda; tornamos explícito).
        // #3477: arredonda antes de validar; senão 0,001 passava e era gravado como R$ 0,00.
        precoEmReais = Math.Round(precoEmReais, 2, MidpointRounding.AwayFromZero);

        if (precoEmReais <= 0m)
            throw new RegraDeDominioVioladaException(
                // BUG-011: :C com cultura invariante imprime '¤'/formato contábil EN — usa R$ + número simples.
                $"Preço deve ser positivo (recebido: R$ {precoEmReais:0.00}).");

        // BUG-004: teto p/ não estourar a coluna decimal(10,2) (erro técnico vazado ao cliente).
        if (precoEmReais > 999_999.99m)
            throw new RegraDeDominioVioladaException(
                "Preço acima do limite permitido (máximo R$ 999.999,99).");

        if (categoria is not null)
            ValidarTamanho(categoria, max: 100, nome: "Categoria");

        var agora = DateTime.UtcNow;
        return new CardapioItem
        {
            Id = Guid.NewGuid(),
            StorefrontId = storefrontId,
            ProdutoId = null,                                            // avulso
            NomePublico = nome.Trim().ToLowerInvariant(),
            CategoriaTexto = categoria?.Trim().ToLowerInvariant(),
            PrecoStorefront = precoEmReais,
            Visivel = false,         // safe default — tenant publica manualmente
            Disponivel = true,
            OrdemExibicao = 0,
            FiltrosJson = "[]",
            CriadoEm = agora,
            AlteradoEm = agora,
        };
    }

    /// <summary>
    /// Factory: cria item <strong>vinculado</strong> a Produto existente do ERP.
    /// Defaults seguros: <see cref="Visivel"/>=false, <see cref="Disponivel"/>=true.
    /// </summary>
    public static CardapioItem CriarAPartirDeProduto(Guid storefrontId, Produto produto)
    {
        if (storefrontId == Guid.Empty)
            throw new RegraDeDominioVioladaException("StorefrontId é obrigatório.");

        if (produto is null)
            throw new RegraDeDominioVioladaException("Produto é obrigatório.");

        if (produto.Id == Guid.Empty)
            throw new RegraDeDominioVioladaException("Produto deve ter Id válido.");

        var agora = DateTime.UtcNow;
        return new CardapioItem
        {
            Id = Guid.NewGuid(),
            StorefrontId = storefrontId,
            ProdutoId = produto.Id,
            Visivel = false,         // safe default — tenant publica manualmente
            Disponivel = true,
            OrdemExibicao = 0,
            FiltrosJson = "[]",
            CriadoEm = agora,
            AlteradoEm = agora,
        };
    }

    /// <summary>
    /// Nome efetivo: <see cref="NomePublico"/> override OU <c>Produto.Nome</c>.
    /// Retorna null apenas se avulso sem NomePublico (estado inválido — CHECK no banco evita).
    /// #1991-5: como na vitrine (<see cref="NomeDeExibicao"/>): o <see cref="NomePublico"/> guardado em minúsculas
    /// chegava assim ao cliente, à comanda, ao pedido e ao Mercado Pago.
    /// </summary>
    public string? NomeEfetivo() => NomeDeExibicao.De(NomePublico ?? Produto?.Nome);

    /// <summary>
    /// Categoria efetiva (ADR-0035): <see cref="Secao"/>.Nome OU <see cref="CategoriaTexto"/> override
    /// OU <c>Produto.Categoria.Nome</c>. Itens sem seção mantêm o comportamento anterior.
    /// </summary>
    public string? CategoriaEfetiva() => Secao?.Nome ?? CategoriaTexto ?? Produto?.Categoria?.Nome;

    public const string PendenciaSemFoto = "SemFoto";
    public const string PendenciaSemCategoria = "SemCategoria";
    public const string PendenciaSemDescricao = "SemDescricao";
    public const string PendenciaDescricaoCurta = "DescricaoCurta";
    /// <summary>Abaixo disso a descrição não diz o que vem no prato (#1808).</summary>
    public const int DescricaoMinimaCaracteres = 40;

    /// <summary>
    /// #1808: o que falta para o prato se apresentar bem no site. A seção conta mesmo sem estar
    /// carregada (<see cref="SecaoId"/>), para a consulta sem Include não acusar falta de categoria.
    /// </summary>
    public IReadOnlyList<string> PendenciasDeApresentacao()
    {
        var pendencias = new List<string>(3);
        if (string.IsNullOrWhiteSpace(FotoUrl)) pendencias.Add(PendenciaSemFoto);
        if (SecaoId is null && string.IsNullOrWhiteSpace(CategoriaEfetiva())) pendencias.Add(PendenciaSemCategoria);
        if (string.IsNullOrWhiteSpace(DescricaoPublica)) pendencias.Add(PendenciaSemDescricao);
        else if (DescricaoPublica.Trim().Length < DescricaoMinimaCaracteres) pendencias.Add(PendenciaDescricaoCurta);
        return pendencias;
    }

    /// <summary>
    /// Preço efetivo: <see cref="PrecoStorefront"/> override OU
    /// <c>Produto.PrecoReferencia</c> OU zero (caso de borda, produto sem preço).
    /// </summary>
    public decimal PrecoEfetivo()
    {
        if (PrecoStorefront.HasValue)
            return PrecoStorefront.Value;

        if (Produto?.PrecoReferencia is not null)
            return Produto.PrecoReferencia.Valor;

        return 0m;
    }

    public void TornarVisivel()
    {
        if (Visivel) return;
        Visivel = true;
        AlteradoEm = DateTime.UtcNow;
    }

    public void Ocultar()
    {
        if (!Visivel) return;
        Visivel = false;
        AlteradoEm = DateTime.UtcNow;
    }

    public void MarcarEsgotado()
    {
        if (!Disponivel) return;
        Disponivel = false;
        AlteradoEm = DateTime.UtcNow;
    }

    public void MarcarDisponivel()
    {
        if (Disponivel) return;
        Disponivel = true;
        AlteradoEm = DateTime.UtcNow;
    }

    public void DefinirOrdem(double ordem)
    {
        if (ordem < 0)
            throw new RegraDeDominioVioladaException(
                $"Ordem de exibição não pode ser negativa (recebido: {ordem}).");

        if (Math.Abs(OrdemExibicao - ordem) < double.Epsilon) return; // idempotente
        OrdemExibicao = ordem;
        AlteradoEm = DateTime.UtcNow;
    }

    /// <summary>
    /// Atualiza metadata opcional em bulk. Cada parâmetro <c>null</c> deixa o campo
    /// inalterado — exceto <paramref name="tag"/>, que pode ser explicitamente
    /// limpo via "" (string vazia) ou via reset semantics (não suportado aqui — use sentinel).
    /// </summary>
    public void AtualizarMetadata(
        string? nomePublico = null,
        string? categoriaTexto = null,
        string? descricaoPublica = null,
        string? ingredientes = null,
        string? alergenos = null,
        string? sugestaoMolho = null,
        string? tempoPreparo = null,
        string? fotoUrl = null,
        decimal? precoStorefront = null,
        string? tag = null,
        string? filtrosJson = null,
        string? pesoExibicao = null)
    {
        if (nomePublico is not null)
        {
            if (string.IsNullOrWhiteSpace(nomePublico))
                throw new RegraDeDominioVioladaException("Nome não pode ser vazio.");
            ValidarTamanho(nomePublico, max: LimiteNome, nome: "Nome do item");
            NomePublico = nomePublico.Trim().ToLowerInvariant();
        }

        if (categoriaTexto is not null)
        {
            ValidarTamanho(categoriaTexto, max: 100, nome: "Categoria");
            CategoriaTexto = string.IsNullOrWhiteSpace(categoriaTexto)
                ? null
                : categoriaTexto.Trim().ToLowerInvariant();
        }

        if (descricaoPublica is not null)
        {
            ValidarTamanho(descricaoPublica, max: 240, nome: "Descrição pública");
            DescricaoPublica = descricaoPublica.Trim();
        }

        if (ingredientes is not null)
        {
            ValidarTamanho(ingredientes, max: 500, nome: "Ingredientes");
            Ingredientes = ingredientes.Trim();
        }

        if (alergenos is not null)
        {
            ValidarTamanho(alergenos, max: 200, nome: "Alergênicos");
            Alergenos = alergenos.Trim();
        }

        if (sugestaoMolho is not null)
        {
            ValidarTamanho(sugestaoMolho, max: 200, nome: "Sugestão de molho");
            SugestaoMolho = sugestaoMolho.Trim();
        }

        if (tempoPreparo is not null)
        {
            ValidarTamanho(tempoPreparo, max: 50, nome: "Tempo de preparo");
            TempoPreparo = tempoPreparo.Trim();
        }

        if (fotoUrl is not null)
        {
            ValidarTamanho(fotoUrl, max: 500, nome: "URL da foto");
            FotoUrl = fotoUrl.Trim();
        }

        if (precoStorefront.HasValue)
        {
            if (precoStorefront.Value < 0m)
                throw new RegraDeDominioVioladaException(
                    // BUG-011: evita '¤'/formato contábil EN do :C com cultura invariante.
                    $"Preço do storefront não pode ser negativo (recebido: R$ {precoStorefront.Value:0.00}).");
            // #2002 comanda-05: como no cadastro (CriarAvulso), o preço gravado vale mais que zero.
            // #3477: o que vale é o arredondado, o que a coluna grava.
            var preco = Math.Round(precoStorefront.Value, 2, MidpointRounding.AwayFromZero);
            if (preco == 0m)
                throw new RegraDeDominioVioladaException("Preço do storefront deve ser maior que zero.");
            if (preco > 999_999.99m)
                throw new RegraDeDominioVioladaException(
                    "Preço acima do limite permitido (máximo R$ 999.999,99).");
            PrecoStorefront = preco;
        }

        // null = "não tocar" (consistente com outros params). Use LimparTag() para remover.
        if (tag is not null)
        {
            var tagNormalizada = tag.Trim().ToLowerInvariant();
            if (!TagsPermitidas.Contains(tagNormalizada))
                throw new RegraDeDominioVioladaException(
                    $"Tag inválida: '{tag}'. Permitidas: {string.Join(", ", TagsPermitidas)}.");
            Tag = tagNormalizada;
        }

        if (filtrosJson is not null)
        {
            ValidarFiltrosJson(filtrosJson);
            FiltrosJson = filtrosJson;
        }

        if (pesoExibicao is not null)
        {
            ValidarTamanho(pesoExibicao, max: 50, nome: "Peso de exibição");
            PesoExibicao = pesoExibicao.Trim();
        }

        AlteradoEm = DateTime.UtcNow;
    }

    /// <summary>
    /// Define linha, preparo numérico e instrução de finalização (S15). Cada parâmetro null deixa o
    /// campo como está; instrução vazia limpa.
    /// </summary>
    public void DefinirConservacao(ConservacaoProduto conservacao)
    {
        if (!Enum.IsDefined(conservacao))
            throw new RegraDeDominioVioladaException($"Conservação inválida: {(int)conservacao}.");
        if (Conservacao == conservacao) return;
        Conservacao = conservacao;
        AlteradoEm = DateTime.UtcNow;
    }

    public void DefinirPreparo(LinhaProduto? linha, int? tempoPreparoMinutos, string? instrucaoFinalizacao)
    {
        if (linha.HasValue)
        {
            if (!Enum.IsDefined(linha.Value))
                throw new RegraDeDominioVioladaException($"Linha de produto inválida: {(int)linha.Value}.");
            Linha = linha.Value;
        }

        if (tempoPreparoMinutos.HasValue)
        {
            if (tempoPreparoMinutos.Value is <= 0 or > 1440)
                throw new RegraDeDominioVioladaException(
                    $"Tempo de preparo deve ficar entre 1 e 1440 minutos (recebido: {tempoPreparoMinutos.Value}).");
            TempoPreparoMinutos = tempoPreparoMinutos.Value;
        }

        if (instrucaoFinalizacao is not null)
        {
            ValidarTamanho(instrucaoFinalizacao, max: 500, nome: "Instrução de finalização");
            InstrucaoFinalizacao = string.IsNullOrWhiteSpace(instrucaoFinalizacao) ? null : instrucaoFinalizacao.Trim();
        }

        AlteradoEm = DateTime.UtcNow;
    }

    /// <summary>Remove a tag (sem efeito se já não tinha tag).</summary>
    public void LimparTag()
    {
        if (Tag is null) return;
        Tag = null;
        AlteradoEm = DateTime.UtcNow;
    }

    // ── Item guarda-chuva: opções / variações (ADR-0035) ────────────────

    /// <summary>True se o item tem ao menos uma opção (item guarda-chuva).</summary>
    public bool TemVariacoes() => Variacoes.Count > 0;

    /// <summary>
    /// Opção exibida como "padrão" no card: a marcada <see cref="CardapioItemVariacao.EhPadrao"/>
    /// (se disponível); senão a mais barata disponível; senão a mais barata absoluta (todas esgotadas);
    /// senão null (item sem opções). Determinística (desempate por ordem → id).
    /// </summary>
    public CardapioItemVariacao? VariacaoPadrao()
    {
        if (Variacoes.Count == 0) return null;

        var padrao = Variacoes.FirstOrDefault(v => v.EhPadrao && v.Disponivel);
        if (padrao is not null) return padrao;

        var disponiveis = Variacoes.Where(v => v.Disponivel).ToList();
        var pool = disponiveis.Count > 0 ? disponiveis : Variacoes;

        return pool
            .OrderBy(v => v.PrecoStorefront)
            .ThenBy(v => v.OrdemExibicao)
            .ThenBy(v => v.Id)
            .First();
    }

    /// <summary>
    /// Preço "a partir de": preço da <see cref="VariacaoPadrao"/> quando há opções;
    /// senão <see cref="PrecoEfetivo"/> (item de preço único — comportamento legado).
    /// </summary>
    public decimal PrecoAPartirDe() => VariacaoPadrao()?.PrecoStorefront ?? PrecoEfetivo();

    /// <summary>
    /// M1.4b (#1531): a porção que o pedido vai cobrar. Prato sem porções devolve null (vale o preço do
    /// item). Com porções, vale a pedida ou, sem nenhuma informada, a <see cref="VariacaoPadrao"/>
    /// (site e agente ainda não escolhem porção). Porção de outro prato ou esgotada recusa.
    /// <paramref name="exigirDisponivel"/> false (#2002): a porção esgotada que o pedido já reservou segue na alteração.
    /// </summary>
    public CardapioItemVariacao? PorcaoParaVenda(Guid? variacaoId, bool exigirDisponivel = true)
    {
        var nome = NomeEfetivo() is { Length: > 0 } n ? n : "O item";
        if (!TemVariacoes())
            return variacaoId is null ? null : throw new RegraDeDominioVioladaException($"{nome} não tem essa porção.");

        var porcao = variacaoId is { } id ? Variacoes.FirstOrDefault(v => v.Id == id) : VariacaoPadrao();
        if (porcao is null)
            throw new RegraDeDominioVioladaException($"{nome} não tem essa porção.");
        if (exigirDisponivel && !porcao.Disponivel)
            throw new RegraDeDominioVioladaException($"{nome} {porcao.Rotulo} está esgotado agora.");
        return porcao;
    }

    /// <summary>Associa/desassocia a seção do item (null = sem seção).</summary>
    public void DefinirSecao(Guid? secaoId)
    {
        if (SecaoId == secaoId) return;
        SecaoId = secaoId;
        AlteradoEm = DateTime.UtcNow;
    }

    /// <summary>Adiciona uma opção. Se vier marcada como padrão, zera o padrão das irmãs (≤1 por item).</summary>
    public void AdicionarVariacao(CardapioItemVariacao variacao)
    {
        if (variacao is null)
            throw new RegraDeDominioVioladaException("Variação é obrigatória.");

        if (variacao.EhPadrao)
            foreach (var v in Variacoes) v.DefinirPadrao(false);

        Variacoes.Add(variacao);
        AlteradoEm = DateTime.UtcNow;
    }

    /// <summary>Remove uma opção pelo Id (no-op se não existir).</summary>
    public void RemoverVariacao(Guid variacaoId)
    {
        var alvo = Variacoes.FirstOrDefault(v => v.Id == variacaoId);
        if (alvo is null) return;
        Variacoes.Remove(alvo);
        AlteradoEm = DateTime.UtcNow;
    }

    /// <summary>
    /// Define a opção padrão garantindo a invariante ≤1 por item (zera as demais).
    /// Sem índice de banco — a unicidade do padrão é responsabilidade do agregado (ADR-0035).
    /// </summary>
    public void DefinirVariacaoPadrao(Guid variacaoId)
    {
        var alvo = Variacoes.FirstOrDefault(v => v.Id == variacaoId)
            ?? throw new RegraDeDominioVioladaException("Variação não pertence a este item.");

        foreach (var v in Variacoes)
            v.DefinirPadrao(v.Id == alvo.Id);

        AlteradoEm = DateTime.UtcNow;
    }

    // ── Validações privadas ────────────────────────────────────────────

    private static void ValidarTamanho(string valor, int max, string nome)
    {
        if (valor.Length > max)
            throw new RegraDeDominioVioladaException(
                $"{nome} não pode exceder {max} caracteres (recebido: {valor.Length}).");
    }

    private static void ValidarFiltrosJson(string filtros)
    {
        try
        {
            using var doc = JsonDocument.Parse(filtros);
            if (doc.RootElement.ValueKind != JsonValueKind.Array)
                throw new RegraDeDominioVioladaException(
                    "FiltrosJson deve ser um array JSON (ex: [\"sem-gluten\"]).");

            foreach (var el in doc.RootElement.EnumerateArray())
            {
                if (el.ValueKind != JsonValueKind.String)
                    throw new RegraDeDominioVioladaException(
                        "FiltrosJson deve conter apenas strings.");
            }
        }
        catch (JsonException ex)
        {
            throw new RegraDeDominioVioladaException(
                $"FiltrosJson inválido: {ex.Message}", ex);
        }
    }
}
