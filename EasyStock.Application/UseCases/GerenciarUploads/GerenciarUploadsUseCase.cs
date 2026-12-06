using EasyStock.Application.Ports.Output.Persistence.Storefront;
using EasyStock.Application.Ports.Output.Storage;
using EasyStock.Application.Services.Atendimento.Audio;
using EasyStock.Application.UseCases.GerenciarProduto;
using EasyStock.Domain.Exceptions.Storefront;

namespace EasyStock.Application.UseCases.GerenciarUploads;

public sealed record UploadedFileResult(
    string Url,
    string FileName,
    string ContentType,
    long Size,
    Guid? FileId = null);

/// <summary>Imagem do console de atendimento (S07): a chave vai para a mensagem, a URL pública para a Meta.</summary>
public sealed record ImagemAtendimentoUploadResult(string StorageKey, string Url, string ContentType);

/// <summary>Áudio do console (#1444): chave e MIME para a mensagem, URL pública e nota de voz para a Meta.</summary>
public sealed record AudioAtendimentoUploadResult(string StorageKey, string Url, string ContentType, bool NotaDeVoz);

public sealed record ArteCampanhaUploadResult(string StorageKey, string Url, string ContentType);

public sealed class GerenciarUploadsUseCase(
    IFileStorage fileStorage,
    IImageProcessor imageProcessor,
    IProdutoRepository produtoRepository,
    IUsuarioRepository usuarioRepository,
    ILojaRepository lojaRepository,
    IStorefrontRepository storefrontRepository,
    ICardapioItemRepository cardapioItemRepository,
    IUnitOfWork unitOfWork,
    ICacheService? cacheService = null,
    ICardapioPublicoCache? cardapioPublico = null)
{
    private static readonly HashSet<string> AllowedImageTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "image/jpeg",
        "image/png",
        "image/webp"
    };

    public async Task<UploadedFileResult> UploadFotoProdutoAsync(Guid empresaId, Guid produtoId, string fileName, string contentType, byte[] content, CancellationToken cancellationToken = default)
    {
        ValidarImagem(fileName, contentType, content, 10 * 1024 * 1024); // aceita ate 10MB antes de otimizar

        var produto = await produtoRepository.GetByIdAsync(empresaId, produtoId)
            ?? throw new UseCaseValidationException("Produto nao encontrado.");

        var fotos = EasyStock.Application.UseCases.GerenciarProduto.Helpers.ProdutoFotosSerializer.Deserializar(produto.FotosJson).ToList();
        if (fotos.Count >= 5)
            throw new UseCaseValidationException("O produto ja possui o limite maximo de 5 fotos.");

        // Otimizar em thread de pool para não bloquear a thread async do request
        var (optimized, optContentType, optExt) = await Task.Run(
            () => imageProcessor.Optimize(content, contentType, maxSide: 1920, quality: 85),
            cancellationToken);

        var fotoId = Guid.NewGuid();
        var stored = await fileStorage.UploadAsync(
            new FileUploadRequest(
                $"produtos/{empresaId}/{produtoId}",
                $"{fotoId}{optExt}",
                optContentType,
                optimized),
            cancellationToken);

        fotos.Add(new ProdutoFotoMetadata(fotoId, stored.Url, stored.StorageKey, DateTime.UtcNow));
        produto.FotosJson = EasyStock.Application.UseCases.GerenciarProduto.Helpers.ProdutoFotosSerializer.Serializar(fotos);
        produto.AlteradoEm = DateTime.UtcNow;

        await produtoRepository.UpdateAsync(produto);
        await unitOfWork.CommitAsync();

        if (cacheService is not null)
            await cacheService.RemoveAsync(CacheKeys.ProdutoRelacionadas(empresaId, produtoId));

        return new UploadedFileResult(stored.Url, fileName, optContentType, stored.Size, fotoId);
    }

    public async Task RemoverFotoProdutoAsync(Guid empresaId, Guid produtoId, Guid fotoId, CancellationToken cancellationToken = default)
    {
        var produto = await produtoRepository.GetByIdAsync(empresaId, produtoId)
            ?? throw new UseCaseValidationException("Produto nao encontrado.");

        var fotos = EasyStock.Application.UseCases.GerenciarProduto.Helpers.ProdutoFotosSerializer.Deserializar(produto.FotosJson).ToList();
        var foto = fotos.FirstOrDefault(f => f.FotoId == fotoId)
            ?? throw new UseCaseValidationException("Foto nao encontrada.");

        // #2027: o FotosJson vem do cadastro do produto; a chave pode ser de outra empresa.
        if (StorageKeyExtractor.DoDono(foto.StorageKey, $"produtos/{empresaId}/{produtoId}/") is { } chave)
            await fileStorage.DeleteAsync(chave, cancellationToken);

        fotos.Remove(foto);
        produto.FotosJson = EasyStock.Application.UseCases.GerenciarProduto.Helpers.ProdutoFotosSerializer.Serializar(fotos);
        produto.AlteradoEm = DateTime.UtcNow;

        await produtoRepository.UpdateAsync(produto);
        await unitOfWork.CommitAsync();

        if (cacheService is not null)
            await cacheService.RemoveAsync(CacheKeys.ProdutoRelacionadas(empresaId, produtoId));
    }

    public async Task<UploadedFileResult> UploadAvatarUsuarioAsync(Guid usuarioId, string fileName, string contentType, byte[] content, CancellationToken cancellationToken = default)
    {
        ValidarImagem(fileName, contentType, content, 5 * 1024 * 1024);

        var usuario = await usuarioRepository.GetByIdAsync(usuarioId)
            ?? throw new UseCaseValidationException("Usuario nao encontrado.");

        var (optimized, optContentType, optExt) = imageProcessor.Optimize(content, contentType, maxSide: 512, quality: 80);

        var stored = await fileStorage.UploadAsync(
            new FileUploadRequest(
                $"usuarios/{usuarioId}/avatar",
                $"{Guid.NewGuid()}{optExt}",
                optContentType,
                optimized),
            cancellationToken);

        // Best-effort: remove o avatar antigo após o novo estar persistido.
        // Fica como último passo para não bloquear o upload caso a delete falhe
        // (por exemplo, se a URL antiga for externa ou estiver inacessível).
        var urlAntigo = usuario.AvatarUrl;

        usuario.AvatarUrl = stored.Url;
        usuario.AlteradoEm = DateTime.UtcNow;

        await usuarioRepository.UpdateAsync(usuario);
        await unitOfWork.CommitAsync();

        await TryDeletePreviousAsync(StorageKeyExtractor.ExtractDoDono(urlAntigo, $"usuarios/{usuarioId}/avatar/"), cancellationToken);

        return new UploadedFileResult(stored.Url, fileName, optContentType, stored.Size);
    }

    public async Task<UploadedFileResult> UploadLogoLojaAsync(Guid empresaId, Guid lojaId, string fileName, string contentType, byte[] content, CancellationToken cancellationToken = default)
    {
        ValidarImagem(fileName, contentType, content, 5 * 1024 * 1024);

        var loja = await lojaRepository.GetByIdAsync(lojaId)
            ?? throw new UseCaseValidationException("Loja nao encontrada.");

        if (loja.EmpresaId != empresaId)
            throw new UseCaseValidationException("A loja informada nao pertence a empresa.");

        var (optimized, optContentType, optExt) = imageProcessor.Optimize(content, contentType, maxSide: 512, quality: 80);

        var stored = await fileStorage.UploadAsync(
            new FileUploadRequest(
                $"lojas/{empresaId}/{lojaId}/logo",
                $"{Guid.NewGuid()}{optExt}",
                optContentType,
                optimized),
            cancellationToken);

        var logoAntigo = loja.LogoUrl;

        loja.LogoUrl = stored.Url;
        loja.AlteradoEm = DateTime.UtcNow;

        await lojaRepository.UpdateAsync(loja);
        await unitOfWork.CommitAsync();

        await TryDeletePreviousAsync(StorageKeyExtractor.ExtractDoDono(logoAntigo, $"lojas/{empresaId}/{lojaId}/logo/"), cancellationToken);

        return new UploadedFileResult(stored.Url, fileName, optContentType, stored.Size);
    }

    /// <summary>
    /// Foto de um item de cardápio da vitrine (ADR-0031). Substitui a capa ou acrescenta à
    /// galeria. A troca da capa preserva arquivos ainda referenciados pela galeria.
    /// Escopo de tenant fechado por construção: resolve o storefront pela empresa do token e
    /// busca o item via <c>GetByIdAndScopeAsync</c> (item de outra empresa → 404, não vaza).
    /// </summary>
    public async Task<UploadedFileResult> UploadFotoCardapioItemAsync(
        Guid empresaId, Guid itemId, string fileName, string contentType, byte[] content,
        CancellationToken cancellationToken = default, bool galeria = false, bool sincronizarCapaGaleria = false)
    {
        ValidarImagem(fileName, contentType, content, 6 * 1024 * 1024); // ate 6MB antes de otimizar

        var storefront = await storefrontRepository.GetByEmpresaAsync(empresaId, cancellationToken)
            ?? throw new UseCaseValidationException("Sua vitrine ainda nao foi criada.");

        var item = await cardapioItemRepository.GetByIdAndScopeAsync(storefront.Id, itemId, empresaId, cancellationToken)
            ?? throw new CardapioItemNaoEncontradoException(storefront.Id, itemId);

        if (galeria && item.ObterFotosGaleria().Count >= 5)
            throw new UseCaseValidationException("O item já possui o limite de 5 fotos.");
        // #1550: recusa antes do upload, como acima, para não deixar arquivo órfão no storage.
        if (!galeria && sincronizarCapaGaleria && item.GaleriaSemVagaParaNovaCapa)
            throw new UseCaseValidationException(EasyStock.Domain.Entities.Storefront.CardapioItem.MensagemLimiteFotos);

        var (optimized, optContentType, optExt) = await Task.Run(
            () => imageProcessor.Optimize(content, contentType, maxSide: 1920, quality: 85),
            cancellationToken);

        var stored = await fileStorage.UploadAsync(
            new FileUploadRequest(
                $"cardapios/{empresaId}/{storefront.Id}/{itemId}",
                $"{Guid.NewGuid()}{optExt}",
                optContentType,
                optimized),
            cancellationToken);

        var fotoAntiga = item.FotoUrl;
        if (galeria) item.AdicionarFotoGaleria(stored.Url, preservarCapa: sincronizarCapaGaleria);
        else if (sincronizarCapaGaleria) item.SubstituirCapaGaleria(stored.Url);
        else item.AtualizarMetadata(fotoUrl: stored.Url);

        await cardapioItemRepository.UpdateAsync(item, cancellationToken);
        await unitOfWork.CommitAsync();
        cardapioPublico?.Invalidar(storefront.Slug); // #2002: a foto nova aparece no menu público na hora.

        // Best-effort: remove a foto anterior só depois de persistir a nova.
        // Adicionar ângulos preserva a capa anterior; substituir a capa também preserva
        // qualquer arquivo que continue referenciado pela galeria.
        if (!galeria && !item.ObterFotosGaleria().Contains(fotoAntiga))
            await TryDeletePreviousAsync(StorageKeyExtractor.ExtractDaFotoDoPrato(fotoAntiga, storefront.Id, itemId), cancellationToken);

        return new UploadedFileResult(stored.Url, fileName, optContentType, stored.Size);
    }

    /// <summary>
    /// #3648: tira uma foto da galeria do prato. O arquivo fica no storage: upload e Banco de imagens gravam na
    /// mesma pasta do prato e a publicação do acervo guarda a URL da capa anterior. URL que não está na galeria
    /// não grava nada (remoção idempotente). Mesmo escopo de tenant do upload.
    /// </summary>
    public async Task RemoverFotoGaleriaCardapioItemAsync(
        Guid empresaId, Guid itemId, string url, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(url))
            throw new UseCaseValidationException("Informe a foto a remover.");

        var storefront = await storefrontRepository.GetByEmpresaAsync(empresaId, cancellationToken)
            ?? throw new UseCaseValidationException("Sua vitrine ainda nao foi criada.");

        var item = await cardapioItemRepository.GetByIdAndScopeAsync(storefront.Id, itemId, empresaId, cancellationToken)
            ?? throw new CardapioItemNaoEncontradoException(storefront.Id, itemId);

        if (!item.RemoverFotoGaleria(url)) return;

        await cardapioItemRepository.UpdateAsync(item, cancellationToken);
        await unitOfWork.CommitAsync();
        cardapioPublico?.Invalidar(storefront.Slug); // #2002: o menu público deixa de mostrar a foto na hora.
    }

    /// <summary>
    /// Imagem que a dona manda pelo console para o cliente (S07). Mesma validação e otimização das
    /// demais; fica pública porque a Meta busca a imagem pela URL (<c>image.link</c> HTTPS).
    /// Não persiste nada: quem chama grava a mensagem com a chave.
    /// </summary>
    public async Task<ImagemAtendimentoUploadResult> UploadImagemAtendimentoAsync(
        Guid empresaId, Guid conversaId, string fileName, string contentType, byte[] content,
        CancellationToken cancellationToken = default)
    {
        ValidarImagem(fileName, contentType, content, 6 * 1024 * 1024); // ate 6MB antes de otimizar

        var (optimized, optContentType, optExt) = await Task.Run(
            () => imageProcessor.Optimize(content, contentType, maxSide: 1920, quality: 85, jpeg: true),
            cancellationToken);

        // A Meta aceita JPEG/PNG como imagem, com até 5 MB. Não envia WebP se a conversão falhar.
        if (optContentType is not ("image/jpeg" or "image/png") || optimized.Length > 5 * 1024 * 1024)
            throw new UseCaseValidationException("Não foi possível preparar a imagem para o WhatsApp (JPEG/PNG de até 5 MB).");

        var stored = await fileStorage.UploadAsync(
            new FileUploadRequest(
                $"atendimento/{empresaId}/{conversaId}",
                $"{Guid.NewGuid()}{optExt}",
                optContentType,
                optimized),
            cancellationToken);

        return new ImagemAtendimentoUploadResult(stored.StorageKey, stored.Url, optContentType);
    }

    /// <summary>
    /// Áudio que a dona grava no console (#1444). <see cref="AudioParaWhatsApp"/> confere o formato pelos bytes e
    /// reempacota o WebM do Chrome em Ogg/Opus; fica público porque a Meta busca o áudio pela URL.
    /// Não persiste nada: quem chama grava a mensagem com a chave.
    /// </summary>
    public async Task<AudioAtendimentoUploadResult> UploadAudioAtendimentoAsync(
        Guid empresaId, Guid conversaId, byte[] content, CancellationToken cancellationToken = default)
    {
        var audio = AudioParaWhatsApp.Preparar(content);

        var stored = await fileStorage.UploadAsync(
            new FileUploadRequest(
                $"atendimento/{empresaId}/{conversaId}",
                $"{Guid.NewGuid()}{audio.Extensao}",
                audio.ContentType,
                audio.Conteudo),
            cancellationToken);

        return new AudioAtendimentoUploadResult(stored.StorageKey, stored.Url, audio.ContentType, audio.NotaDeVoz);
    }

    /// <summary>
    /// Arte da campanha (S28). Mesma validação e otimização das demais; pública porque a Meta busca
    /// a imagem pela URL. Não persiste nada: a URL vai em <c>imagemUrl</c> da campanha.
    /// </summary>
    public async Task<ArteCampanhaUploadResult> UploadArteCampanhaAsync(
        Guid empresaId, string fileName, string contentType, byte[] content, CancellationToken cancellationToken = default)
    {
        ValidarImagem(fileName, contentType, content, 6 * 1024 * 1024); // ate 6MB antes de otimizar

        var (optimized, optContentType, optExt) = await Task.Run(
            () => imageProcessor.Optimize(content, contentType, maxSide: 1920, quality: 85),
            cancellationToken);

        var stored = await fileStorage.UploadAsync(
            new FileUploadRequest(
                $"campanhas/{empresaId}",
                $"{Guid.NewGuid()}{optExt}",
                optContentType,
                optimized),
            cancellationToken);

        return new ArteCampanhaUploadResult(stored.StorageKey, stored.Url, optContentType);
    }

    /// <summary>
    /// Tenta remover o arquivo anterior. A chave chega já conferida contra o dono
    /// (<see cref="StorageKeyExtractor.ExtractDoDono"/>, #2027): a URL gravada pode apontar para o
    /// arquivo de outra empresa, e então nada é apagado. Qualquer falha é silenciada
    /// para não bloquear o fluxo de upload — limpeza residual pode ser feita
    /// por um job de varredura de órfãos.
    /// </summary>
    private async Task TryDeletePreviousAsync(string? storageKey, CancellationToken cancellationToken)
    {
        if (storageKey is null) return;
        // Derivados do acervo são versões imutáveis referenciadas pelo histórico de publicação.
        if (storageKey.StartsWith("cardapios/", StringComparison.Ordinal) &&
            Path.GetFileName(storageKey).StartsWith("acervo-", StringComparison.Ordinal)) return;

        try
        {
            await fileStorage.DeleteAsync(storageKey, cancellationToken);
        }
        catch
        {
            // Silencioso: limpeza residual fica a cargo de job de GC de arquivos órfãos.
        }
    }

    private static void ValidarImagem(string fileName, string contentType, byte[] content, int maxSize)
    {
        if (content.Length == 0)
            throw new UseCaseValidationException("Arquivo vazio.");

        if (content.Length > maxSize)
            throw new UseCaseValidationException("Arquivo excede o tamanho permitido.");

        if (!AllowedImageTypes.Contains(contentType))
            throw new UseCaseValidationException("Formato de arquivo não suportado.");

        // Confere a assinatura de bytes contra o tipo declarado (anti arquivo renomeado).
        // SkiaSharp decodifica depois como segundo gate para imagens.
        try { UploadSecurityValidator.EnsureContentMatchesDeclaredType(content, contentType); }
        catch (InvalidOperationException ex) { throw new UseCaseValidationException(ex.Message); }

        var extension = Path.GetExtension(fileName);
        if (string.IsNullOrWhiteSpace(extension))
            throw new UseCaseValidationException("Arquivo sem extensao valida.");
    }
}
