import { cloneElement, useEffect, useId, useRef, useState } from 'react'
import { Modal } from '../../componentes/Modal'
import { Botao } from '../../componentes/Botao'
import { Icone } from '../../componentes/Icone'
import { MarcaIcone } from '../../componentes/MarcaIcone'
import { CampoReais } from '../../componentes/CampoReais'
import { useAcoes, useAtendimento, useCatalogo } from '../../aplicacao/contextos'
import { useAcessoModulos } from '../../aplicacao/acessoModulos'
import { converterCategoriasAntigas, lerAvisoDeCategoriasAntigas, lerCategoriasDoPrato, lerEmbalagensDaPorcao, lerFichaDoPrato, removerFotoDaGaleria, salvarFichaDoPrato, salvarFotoDoPrato, salvarFotoDoAcervo } from '../../aplicacao/edicaoCardapio'
import { useMiniaturaAcervo } from '../../aplicacao/useAcervo'
import { catalogoDeAdicionais } from '../../dominio/cardapio'
import { fotoDoItem } from '../../dominio/vitrineCardapio'
import { centavosDoTexto, lerMoeda, moeda, moedaAltaDemais } from '../../dominio/formato'
import { algumPassaDoLimite, erroDoLimite } from '../../componentes/limiteDoCampo'
import { AnuncioDoLimite } from '../../componentes/Campo'
import { corpoDasPorcoes, erroDasPorcoes, porcoesMudaram, rascunhoDasPorcoes, resumoDoItem, soAUnica } from '../../dominio/porcoes'
import { EditorPorcoes } from './EditorPorcoes'
import { porcoesPassamDoLimite } from './limitesDaPorcao'
import { EscolherFotoDoAcervo } from './EscolherFotoDoAcervo'
import { SugestoesDeAlergenos } from './SugestoesDeAlergenos'
import { acrescentarAlergeno } from '../../dominio/alergenos'
import css from './editorItem.module.css'

const VAZIA = { descricao: '', ingredientes: '', alergenos: '', preparo: '', instrucao: '' }
// #2810: o mesmo teto do servidor (CardapioItem.LimiteNome).
const LIMITE_NOME_DO_PRATO = 150
const dataDoIso = (iso) => iso?.slice(0, 10) ?? ''
const camposDe = (d) => ({ descricao: d.descricao, ingredientes: d.ingredientes, alergenos: d.alergenos,
  preparo: d.tempoPreparoMinutos == null ? '' : String(d.tempoPreparoMinutos), instrucao: d.instrucaoFinalizacao })

// Rótulo fora do controle e dica ligada por aria-describedby (#2553, Q14): dentro do <label> a dica
// entrava no nome acessível do campo.
// #2792: `limite` (espelha o servidor) substitui o `maxLength`, que cortava o texto colado em silêncio: a frase
// "Use até N caracteres. Agora tem M." fica logo abaixo, ligada ao campo, e o campo fica aria-invalid.
function CampoDaFicha({ rotulo, dica, limite, children }) {
  const id = useId()
  const idDaDica = `${id}-dica`
  const idDoLimite = `${id}-limite`
  const passou = erroDoLimite(children.props.value, limite)
  const descricao = [dica && idDaDica, passou && idDoLimite].filter(Boolean).join(' ') || undefined
  return (
    <div className={css.campo}>
      <label htmlFor={id}>{rotulo}</label>
      {cloneElement(children, { id, 'aria-describedby': descricao, 'aria-invalid': passou ? true : undefined })}
      {dica && <small id={idDaDica}>{dica}</small>}
      {passou && <small id={idDoLimite} className={css.limite}>{passou}</small>}
      {limite != null && <AnuncioDoLimite limite={limite} passou={Boolean(passou)} />}
    </div>
  )
}

// Mesmo editor no Balcão e na Gestão, composto pelo App. O rascunho só fecha após a confirmação.
export function EditorItemCardapio({ item = null, aoFechar, aoSalvar, aoGravar, focoInicial }) {
  const { fonteApi } = useAtendimento()
  const { cardapio, linhas, adicionais } = useCatalogo()
  const acoes = useAcoes()
  const acesso = useAcessoModulos()
  const podeEditar = !fonteApi || acesso.acoes.editarCardapio === true
  const [id, setId] = useState(item?.sku ?? null)
  const [nome, setNome] = useState(item?.nome ?? '')
  const [linha, setLinha] = useState(item?.linha ?? Object.keys(linhas)[0])
  const [porcao, setPorcao] = useState(item?.porcao ?? '')
  const [centavos, setCentavos] = useState(Math.round((item?.preco ?? 0) * 100))
  const [novidade, setNovidade] = useState(dataDoIso(item?.novidadeAte))
  const [comNovidade, setComNovidade] = useState(Boolean(item?.novidadeAte))
  const [secao, setSecao] = useState('')
  const [categorias, setCategorias] = useState([])
  const [antigas, setAntigas] = useState(null)
  const [convertendo, setConvertendo] = useState(false)
  const [embalagens, setEmbalagens] = useState([])
  const [detalhe, setDetalhe] = useState(null)
  const [ficha, setFicha] = useState(VAZIA)
  const [porcoes, setPorcoes] = useState([])
  const [selecionados, setSelecionados] = useState(adicionais?.[item?.sku] ?? [])
  const [carga, setCarga] = useState(fonteApi && item ? 'carregando' : 'ok')
  const [tentativa, setTentativa] = useState(0)
  const [erro, setErro] = useState(null)
  const [salvando, setSalvando] = useState(false)
  const [alterado, setAlterado] = useState(false)
  const [confirmaSaida, setConfirmaSaida] = useState(false)
  const [arquivo, setArquivo] = useState(null)
  const [imagemAcervo, setImagemAcervo] = useState(null)
  const [escolhendoAcervo, setEscolhendoAcervo] = useState(false)
  const previaAcervo = useMiniaturaAcervo(imagemAcervo?.id)
  const [galeria, setGaleria] = useState(false)
  const [preview, setPreview] = useState(null)
  const [fotoSalva, setFotoSalva] = useState(false)
  // #3648: endereço original da foto que espera a confirmação para sair. Não é o índice: a posição muda quando a galeria é relida.
  const [removendo, setRemovendo] = useState(null)
  const [fotoRemovida, setFotoRemovida] = useState(false)
  const [precisaReler, setPrecisaReler] = useState(false)
  const formulario = useRef(null)
  const erroRef = useRef(null)
  const confirmacaoRef = useRef(null)
  const remocaoRef = useRef(null)
  const avisoRemocaoRef = useRef(null)
  const inputFoto = useRef(null)

  useEffect(() => {
    if (!arquivo) { setPreview(null); return undefined }
    const url = URL.createObjectURL(arquivo)
    setPreview(url)
    return () => URL.revokeObjectURL(url)
  }, [arquivo])
  useEffect(() => { if (focoInicial === 'foto' && carga === 'ok') inputFoto.current?.focus() }, [focoInicial, carga])

  useEffect(() => {
    if (!fonteApi) return undefined
    let vivo = true
    Promise.all([item ? lerFichaDoPrato(item.sku) : null, podeEditar ? lerCategoriasDoPrato() : [], podeEditar ? lerEmbalagensDaPorcao() : []])
      .then(([d, categoriasLidas, embalagensLidas]) => {
        if (!vivo) return
        setCategorias(categoriasLidas)
        if (podeEditar && !categoriasLidas.length) lerAvisoDeCategoriasAntigas().then((a) => { if (vivo) setAntigas(a) }).catch(() => {})
        setEmbalagens(embalagensLidas)
        if (d) {
          setNome(d.nome); setLinha(d.linha); setPorcao(d.porcao); setCentavos(Math.round(d.preco * 100))
          setDetalhe(d); setFicha(camposDe(d)); setSecao(d.secaoId ?? '')
          setPorcoes(rascunhoDasPorcoes(d.porcoes)); setNovidade(dataDoIso(d.novidadeAte)); setComNovidade(Boolean(d.novidadeAte))
        }
        setCarga('ok'); setErro(null)
      }).catch((e) => { if (vivo) { setCarga('erro'); setErro(e.message) } })
    return () => { vivo = false }
  }, [item, fonteApi, podeEditar, tentativa])

  useEffect(() => { if (erro) erroRef.current?.focus() }, [erro])
  useEffect(() => { if (confirmaSaida) confirmacaoRef.current?.focus() }, [confirmaSaida])
  useEffect(() => { if (removendo != null) remocaoRef.current?.focus() }, [removendo])
  useEffect(() => { if (fotoRemovida) avisoRemocaoRef.current?.focus() }, [fotoRemovida])
  // #3563: converte as categorias antigas, relê a lista e só atualiza a categoria do prato, sem tocar no que foi digitado.
  async function converterAntigas() {
    setConvertendo(true)
    try {
      await converterCategoriasAntigas()
      setCategorias(await lerCategoriasDoPrato())
      if (item) setSecao((await lerFichaDoPrato(item.sku)).secaoId ?? '')
      setAntigas(null)
    } catch (e) { setErro(e.message) } finally { setConvertendo(false) }
  }
  const fotoPendente = arquivo || imagemAcervo
  const fechar = () => { if (salvando) return; if (alterado || fotoPendente) setConfirmaSaida(true); else aoFechar() }
  const mudarFicha = (campo) => (e) => setFicha((atual) => ({ ...atual, [campo]: e.target.value }))
  // #3508: o selo só acrescenta ao que está no campo; gravar continua sendo do Salvar.
  function acrescentarAoCampo(termo) {
    setFicha((atual) => { const novo = acrescentarAlergeno(atual.alergenos, termo); return novo == null ? atual : { ...atual, alergenos: novo } })
    setAlterado(true)
  }
  const resumo = porcoes.length ? resumoDoItem(porcoes) : null
  // #3637: prato com porções gravadas não tem tamanho único: o campo traz o resumo da padrão, que viraria uma porção sem saldo.
  // Só conta o que a pessoa escreveu nele.
  const soOResumo = detalhe?.porcoes?.length > 0 && porcao === detalhe.porcao && centavos === Math.round(detalhe.preco * 100)
  // Quem desiste da segunda porção volta ao tamanho único, com o que mudou nele.
  const mudarPorcoes = (novas) => {
    const unica = novas.length < porcoes.length ? soAUnica(novas) : null
    if (unica) { setPorcao(unica.rotulo); setCentavos(centavosDoTexto(unica.preco) ?? 0) }
    setPorcoes(unica ? [] : novas)
    setAlterado(true)
  }
  const foto = preview ?? previaAcervo.url ?? detalhe?.foto ?? fotoDoItem(item ?? {})
  const fotosDoPrato = detalhe?.fotos?.length ? detalhe.fotos : detalhe?.foto ? [detalhe.foto] : []
  const indiceRemovendo = removendo ? (detalhe?.fotosOriginais ?? []).indexOf(removendo) : -1
  const extras = catalogoDeAdicionais(cardapio, adicionais, item?.sku ?? null)

  function escolherFoto(e) {
    const escolhida = e.target.files?.[0]
    e.target.value = ''
    if (!escolhida) return
    if (!['image/jpeg', 'image/png', 'image/webp'].includes(escolhida.type) || escolhida.size > 6 * 1024 * 1024) {
      setErro('Escolha uma foto JPG, PNG ou WebP de até 6 MB.'); return
    }
    setArquivo(escolhida); setImagemAcervo(null); setGaleria(false); setErro(null); setFotoSalva(false)
  }

  function escolherDoAcervo(imagem) {
    setImagemAcervo({ id: imagem.id, titulo: imagem.titulo, capaEsperada: detalhe?.fotoOriginal ?? null, operacaoId: crypto.randomUUID() })
    setArquivo(null); setGaleria(false); setErro(null); setFotoSalva(false); setEscolhendoAcervo(false)
  }

  async function relerFoto(salvoId) {
    const atualizado = await lerFichaDoPrato(salvoId)
    setDetalhe((d) => ({ ...d, foto: atualizado.foto, fotoOriginal: atualizado.fotoOriginal, fotos: atualizado.fotos, fotosOriginais: atualizado.fotosOriginais }))
  }

  // #3648: tira a foto da galeria. Só relê a fotografia: o que foi digitado na ficha continua.
  async function removerFoto() {
    const original = removendo
    if (salvando || !id || !podeEditar || indiceRemovendo < 0) return
    setSalvando(true); setErro(null); setFotoSalva(false); setFotoRemovida(false)
    try {
      await removerFotoDaGaleria(id, original)
      setRemovendo(null); setFotoRemovida(true)
      // Daqui em diante a foto já saiu: falha de releitura não vira "não removeu".
      try { await relerFoto(id); await acoes.recarregarCardapio(); await aoSalvar?.() }
      catch { setErro('A foto foi removida, mas não consegui atualizar a tela. Feche e reabra a ficha para conferir.') }
    } catch (e) { setErro(e.message) }
    finally { setSalvando(false) }
  }

  async function conferirFotoAtual() {
    if (salvando || !id) return
    setSalvando(true)
    try {
      await relerFoto(id)
      setImagemAcervo(null); setErro(null); setFotoSalva(false)
    } catch (e) { setErro(e.message) }
    finally { setSalvando(false) }
  }

  async function gravarFoto(salvoId) {
    if (imagemAcervo) await salvarFotoDoAcervo(salvoId, imagemAcervo, galeria)
    else await salvarFotoDoPrato(salvoId, arquivo, galeria)
    setArquivo(null); setImagemAcervo(null); setFotoSalva(true); setFotoRemovida(false)
    // Só atualiza a fotografia. Uma releitura não deve apagar os campos já digitados.
    try {
      await relerFoto(salvoId)
    } catch {
      setErro('A foto foi salva, mas não consegui atualizar a prévia. Feche e reabra a ficha para conferir.')
    }
  }

  async function salvarSomenteFoto() {
    if (salvando || !id || !podeEditar || !fotoPendente) return
    setSalvando(true); setErro(null)
    try { await gravarFoto(id); await acoes.recarregarCardapio(); await aoSalvar?.() }
    catch (e) { setErro(e.message) }
    finally { setSalvando(false) }
  }

  async function reconciliar(salvoId = id) {
    const salvo = await lerFichaDoPrato(salvoId)
    setDetalhe(salvo)
    setNome(salvo.nome); setLinha(salvo.linha); setPorcao(salvo.porcao); setCentavos(Math.round(salvo.preco * 100))
    setPorcoes(rascunhoDasPorcoes(salvo.porcoes))
    setFicha(camposDe(salvo)); setSecao(salvo.secaoId ?? '')
    setAlterado(false); setPrecisaReler(false)
  }

  async function tentarReler() {
    setSalvando(true); setErro(null)
    try { await reconciliar(); await acoes.recarregarCardapio(); await aoSalvar?.() }
    catch (e) { setErro(`O prato está salvo. Não foi possível atualizar a ficha: ${e.message}`) }
    finally { setSalvando(false) }
  }

  // #2792: algum campo de texto passa do limite: o aviso fica no campo e o Salvar trava.
  const textoPassaDoLimite = algumPassaDoLimite([nome, LIMITE_NOME_DO_PRATO], [ficha.descricao, 240], [ficha.ingredientes, 500], [ficha.alergenos, 200],
    ...(linha === 'casa' ? [[ficha.instrucao, 500]] : [])) || porcoesPassamDoLimite(porcoes)
  async function salvar(evento) {
    evento.preventDefault()
    if (salvando || precisaReler || carga !== 'ok' || !podeEditar || textoPassaDoLimite) return
    setErro(null)
    const erroPorcoes = erroDasPorcoes(porcoes)
    if (erroPorcoes) { setErro(erroPorcoes); return }
    if (!resumo && (!porcao.trim() || centavos <= 0 || moedaAltaDemais(centavos))) { setErro('Informe a porção e um preço válido.'); return }
    const dados = {
      nome: nome.trim(), linha, porcao: resumo?.porcao ?? porcao.trim(), preco: resumo?.preco ?? centavos / 100,
      novidadeAte: comNovidade ? `${novidade}T23:59:59-03:00` : null,
      ...(!fonteApi ? { adicionaisSelecionados: selecionados } : {}),
    }
    const inicial = detalhe ? camposDe(detalhe) : VAZIA
    for (const [campo, contrato] of Object.entries({ descricao: 'descricao', ingredientes: 'ingredientes', alergenos: 'alergenos', instrucao: 'instrucaoFinalizacao' })) {
      if (ficha[campo].trim() !== (inicial[campo] ?? '').trim()) dados[contrato] = ficha[campo].trim()
    }
    if (ficha.preparo !== inicial.preparo && ficha.preparo.trim()) dados.tempoPreparoMinutos = Number(ficha.preparo)
    if (secao !== (detalhe?.secaoId ?? '')) dados.secaoId = secao || null
    if (fonteApi && porcoesMudaram(detalhe?.porcoes ?? [], porcoes)) dados.porcoes = corpoDasPorcoes(porcoes)
    setSalvando(true)
    try {
      if (fonteApi) {
        let salvoId = id
        // #3510: gravado, ou sem resposta: o que a lista leu deste prato não vale mais.
        try { salvoId = await salvarFichaDoPrato(id, dados) }
        finally { if (salvoId) aoGravar?.(salvoId) }
        setId(salvoId)
        // Uma porção nova recebe id no servidor. Nunca reenviar id:null após falha de foto.
        setPrecisaReler(true)
        try { await reconciliar(salvoId) }
        catch (e) { throw new Error(`O prato está salvo. Atualize a ficha antes de continuar: ${e.message}`) }
        // O cadastro já existe mesmo se a fotografia falhar depois.
        await acoes.recarregarCardapio()
        await aoSalvar?.()
        if (fotoPendente) {
          try { await gravarFoto(salvoId) }
          catch (e) { throw new Error(`O prato foi salvo, mas a foto não: ${e.message} Tente salvar a foto novamente.`) }
          await acoes.recarregarCardapio()
          await aoSalvar?.()
        }
      } else if (id) acoes.editarItemCardapio(id, dados)
      else acoes.incluirItemCardapio(dados)
      setAlterado(false)
      if (!fonteApi) await aoSalvar?.()
      aoFechar()
    } catch (e) { setErro(e.message) }
    finally { setSalvando(false) }
  }

  return (
    <Modal titulo={item ? 'Editar prato' : 'Novo prato'} aoFechar={fechar} largura="min(980px, calc(100vw - 24px))"
      rodape={<>
        <span className={css.statusRodape}>{salvando ? 'Salvando alterações…' : alterado || fotoPendente ? 'Alterações ainda não salvas' : 'Ficha do cardápio'}</span>
        <Botao disabled={salvando} onClick={fechar}>Cancelar</Botao>
        <Botao variante="primario" disabled={salvando || carga !== 'ok' || !podeEditar || (textoPassaDoLimite && !precisaReler)} motivo={textoPassaDoLimite && !precisaReler ? 'Encurte o texto que passou do limite.' : undefined} onClick={() => precisaReler ? tentarReler() : formulario.current?.requestSubmit()}>{salvando ? 'Salvando…' : precisaReler ? 'Atualizar ficha salva' : 'Salvar prato'}</Botao>
      </>}>
      {confirmaSaida && <div className={css.confirmacao} role="alert" ref={confirmacaoRef} tabIndex={-1}>
        <strong>Descartar as alterações deste prato?</strong><p>O que ainda não foi salvo será perdido.</p>
        <Botao onClick={() => setConfirmaSaida(false)}>Continuar editando</Botao><Botao variante="texto" onClick={aoFechar}>Descartar alterações</Botao>
      </div>}
      {indiceRemovendo >= 0 && <div className={css.confirmacao} role="alert" ref={remocaoRef} tabIndex={-1}>
        <img src={fotosDoPrato[indiceRemovendo]} alt="" />
        <strong>Remover a foto {indiceRemovendo + 1} da galeria?</strong>
        <p>{removendo === detalhe?.fotoOriginal ? 'Ela é a capa do prato. A próxima foto vira a capa.' : 'Ela deixa de aparecer no cardápio.'}</p>
        <Botao variante="perigo" disabled={salvando} onClick={removerFoto}>{salvando ? 'Removendo…' : 'Remover foto'}</Botao><Botao variante="texto" disabled={salvando} onClick={() => setRemovendo(null)}>Manter foto</Botao>
      </div>}
      <div className={css.editor}>
        <aside className={css.apresentacao}>
          <div className={css.foto}>{foto ? <img src={foto} alt={`Foto de ${nome}`} /> : <div className={css.semFoto}><Icone nome="imagem" tamanho={32} /><span>Seu prato começa pela foto</span></div>}</div>
          {fonteApi && podeEditar && <div className={css.fotosEditor}>
            <Botao disabled={salvando || carga !== 'ok'} icone="imagem" aria-label="Escolher do banco de imagens" onClick={() => setEscolhendoAcervo(true)}>Escolher do banco</Botao>
            <label className={css.escolherFoto}><Icone nome="camera" tamanho={20} />Enviar foto
              <input ref={inputFoto} type="file" accept="image/jpeg,image/png,image/webp" disabled={salvando || carga !== 'ok'} onChange={escolherFoto} aria-label="Escolher foto do prato" />
            </label>
            <small className={css.ajuda}>JPG, PNG ou WebP · até 6 MB</small>
            {fotoPendente && <div className={css.fotoPendente}>
              <span>{arquivo?.name ?? imagemAcervo.titulo}</span>
              {imagemAcervo && !previaAcervo.url && <span>{previaAcervo.erro ? 'Não foi possível carregar a prévia.' : 'Carregando prévia…'}</span>}
              {id && <label className={css.opcao}><input type="checkbox" checked={galeria} disabled={salvando || fotosDoPrato.length >= 5} onChange={(e) => {
                setGaleria(e.target.checked)
                if (imagemAcervo) setImagemAcervo({ ...imagemAcervo, operacaoId: crypto.randomUUID() })
              }} />Adicionar à galeria</label>}
              {galeria && <small>A capa atual será mantida. Você pode ter até 5 fotos por prato.</small>}
              <div className={css.acoesFoto}>{id && <Botao disabled={salvando} onClick={salvarSomenteFoto}>Salvar foto</Botao>}<Botao variante="texto" disabled={salvando} onClick={() => { setArquivo(null); setImagemAcervo(null) }}>Desfazer</Botao></div>
              {!id && <small>A foto será enviada ao salvar o prato.</small>}
            </div>}
            {fotoSalva && <output className={css.sucesso}><Icone nome="check" /> Foto salva. Ela já está no cardápio.</output>}
            {fotoRemovida && <output className={css.sucesso} ref={avisoRemocaoRef} tabIndex={-1}><Icone nome="check" /> Foto removida. Ela saiu do cardápio.</output>}
            {fotosDoPrato.length > 1 && <div className={css.galeria}><span>Galeria · {fotosDoPrato.length} de 5 fotos</span>
              {/* #3648: a foto inteira é o botão de remover (a lixeira no canto avisa); a confirmação abre no topo da ficha. */}
              <ul>{fotosDoPrato.map((url, i) => <li key={url}>{detalhe?.fotosOriginais?.[i]
                ? <button type="button" className={css.removerFoto} disabled={salvando} aria-label={`Remover a foto ${i + 1} da galeria`} onClick={() => setRemovendo(detalhe.fotosOriginais[i])}><img src={url} alt={`Ângulo ${i + 1} de ${nome}`} /><span><Icone nome="lixeira" tamanho={16} /></span></button>
                : <img src={url} alt={`Ângulo ${i + 1} de ${nome}`} />}</li>)}</ul>
              <small>Toque em uma foto para remover.</small>
            </div>}
          </div>}
          {escolhendoAcervo && <EscolherFotoDoAcervo aoEscolher={escolherDoAcervo} aoFechar={() => setEscolhendoAcervo(false)} />}
          <div className={css.previa}><span>{linhas[linha]?.rotulo}</span><strong>{nome || 'Nome do prato'}</strong><b>{Number.isFinite(resumo?.preco ?? centavos / 100) ? moeda(resumo?.preco ?? centavos / 100) : "Defina o preço"}</b><span>{resumo?.porcao ?? porcao}</span></div>
        </aside>
        <form ref={formulario} onSubmit={salvar} onChange={() => setAlterado(true)} className={css.formulario} aria-label="Ficha do prato">
          {carga === 'carregando' && <output>Carregando a ficha do prato…</output>}
          {erro && <div className={css.erro} role="alert" ref={erroRef} tabIndex={-1}>{erro}{carga === 'erro' && <Botao onClick={() => { setCarga('carregando'); setTentativa((t) => t + 1) }}>Tentar de novo</Botao>}{imagemAcervo && id && carga === 'ok' && <Botao disabled={salvando} onClick={conferirFotoAtual}>Conferir foto atual</Botao>}</div>}
          <fieldset disabled={salvando || precisaReler || carga !== 'ok' || !podeEditar} className={css.campos}>
            <section className={css.secao}>
              <h3>Apresentação do prato</h3>
              <CampoDaFicha rotulo="Nome do prato" limite={LIMITE_NOME_DO_PRATO}><input required value={nome} onChange={(e) => setNome(e.target.value)} placeholder="Ex.: Lasanha à bolonhesa" /></CampoDaFicha>
              <CampoDaFicha rotulo="Descrição para o cliente" dica="Até 240 caracteres. Conte o que o cliente vai receber." limite={240}><textarea rows={3} value={ficha.descricao} onChange={mudarFicha('descricao')} placeholder="O que faz este prato especial?" /></CampoDaFicha>
              <div className={css.dupla}>
                <CampoDaFicha rotulo="Linha de produto"><select value={linha} onChange={(e) => setLinha(e.target.value)}>{Object.entries(linhas).map(([chave, l]) => <option key={chave} value={chave}>{l.rotulo}</option>)}</select></CampoDaFicha>
                {fonteApi && <CampoDaFicha rotulo="Categoria no cardápio"><select value={secao} onChange={(e) => setSecao(e.target.value)}><option value="">Sem categoria</option>{categorias.map((c) => <option key={c.id} value={c.id}>{c.nome}</option>)}</select></CampoDaFicha>}
                {fonteApi && antigas && !categorias.length && <div><p>{antigas.titulo}: {antigas.nomes.join(', ')}.</p><Botao disabled={convertendo} onClick={converterAntigas}>{convertendo ? 'Convertendo…' : antigas.botao}</Botao></div>}
              </div>
            </section>
            <section className={css.secao}>
              <h3>Porções e valores</h3>
              {porcoes.length === 0 && <div className={css.dupla}>
                <CampoDaFicha rotulo="Porção"><input required value={porcao} onChange={(e) => setPorcao(e.target.value)} placeholder="Ex.: 800 g · serve 2 pessoas" /></CampoDaFicha>
                {/* #2080: reais como em todo campo ("100" é R$ 100,00, igual à porção e ao caixa), não máscara de centavos. */}
                <CampoReais rotulo="Preço" centavos={centavos} ler={lerMoeda} erro={moedaAltaDemais(centavos) ? 'Valor alto demais' : null} aoMudar={(c) => { setCentavos(c ?? 0); setAlterado(true) }} />
              </div>}
              {fonteApi && <EditorPorcoes linhas={porcoes} embalagens={embalagens} unica={soOResumo ? null : { porcao, centavos }} aoMudar={mudarPorcoes} />}
            </section>
            <section className={css.secao}>
              <h3>Informações para atender bem</h3>
              <p className={css.ajuda}>Use estes detalhes para responder às dúvidas do cliente.</p>
              <CampoDaFicha rotulo="Ingredientes" limite={500}><textarea rows={2} value={ficha.ingredientes} onChange={mudarFicha('ingredientes')} /></CampoDaFicha>
              <CampoDaFicha rotulo="Alérgenos" dica="Informe os ingredientes e riscos de contato cruzado confirmados pela cozinha." limite={200}><input value={ficha.alergenos} onChange={mudarFicha('alergenos')} placeholder="Ex.: trigo, leite e ovos" /></CampoDaFicha>
              <SugestoesDeAlergenos produtoId={fonteApi ? detalhe?.produtoId : null} ingredientes={ficha.ingredientes} texto={ficha.alergenos} aoAcrescentar={acrescentarAoCampo} />
              <CampoDaFicha rotulo="Tempo de preparo, em minutos"><input type="number" min={1} max={1440} step={1} required={detalhe?.tempoPreparoMinutos != null} value={ficha.preparo} onChange={mudarFicha('preparo')} placeholder="Usa o tempo padrão da loja" /></CampoDaFicha>
              {linha === 'casa' && <CampoDaFicha rotulo="Como finalizar em casa" limite={500}><textarea rows={3} value={ficha.instrucao} onChange={mudarFicha('instrucao')} placeholder="Tempo, temperatura e modo de preparo." /></CampoDaFicha>}
            </section>
            <section className={css.secao}>
              <h3>Organização e vínculos</h3>
              <label className={css.opcao}><input type="checkbox" checked={comNovidade} onChange={(e) => setComNovidade(e.target.checked)} />Destacar como novidade</label>
              {comNovidade && <CampoDaFicha rotulo="Novidade até"><input type="date" required value={novidade} onChange={(e) => setNovidade(e.target.value)} /></CampoDaFicha>}
              {fonteApi && <p className={css.vinculo}><MarcaIcone nome="produto" tamanho={24} /><span><strong>{detalhe?.produtoId ? 'Vinculado ao estoque' : 'Item sem vínculo com estoque'}</strong>{detalhe?.produtoId ? 'As porções mantêm seus vínculos de saldo. A receita e os insumos ficam em Produção.' : 'A disponibilidade é controlada manualmente. Este cadastro não cria saldo ou receita.'}</span></p>}
              {!fonteApi && extras.length > 0 && <fieldset className={css.secao}><legend>Adicionais do prato</legend>{extras.map((a) => <label key={a.sku} className={css.opcao}><input type="checkbox" checked={selecionados.includes(a.sku)} onChange={() => setSelecionados((s) => s.includes(a.sku) ? s.filter((v) => v !== a.sku) : [...s, a.sku])} />{a.nome} · {moeda(a.preco)}</label>)}</fieldset>}
              {!item && <p className={css.ajuda}>O prato entra em validação: depois de salvar, confira e valide no cardápio. Para esconder do cliente até lá, desligue No site.</p>}
            </section>
          </fieldset>
        </form>
      </div>
    </Modal>
  )
}
