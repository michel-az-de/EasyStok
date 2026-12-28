import { useEffect, useRef, useState } from 'react'
import { useAcervo, useMiniaturaAcervo } from '../../../aplicacao/useAcervo'
import { AVISO_APP_NAO_BAIXA, estaNoApp } from '../../../componentes/aplicativo'
import { salvarImagem } from '../../../componentes/salvarImagem'
import { Botao } from '../../../componentes/Botao'
import { BotaoIcone } from '../../../componentes/BotaoIcone'
import { Icone } from '../../../componentes/Icone'
import { TopoDaTela } from '../../../componentes/TopoDaTela'
import { BarraDeFiltros } from '../../../componentes/BarraDeFiltros'
import { CampoSelecao, CampoTexto } from '../../../componentes/Campo'
import { Secao } from '../../../componentes/Secao'
import { Explicacao } from '../../../componentes/Explicacao'
import { Vazio } from '../../../componentes/Vazio'
import { EsqueletoDeLista } from '../../../componentes/Esqueleto'
import { Modal } from '../../../componentes/Modal'
import { CampoComLimite } from './CampoComLimite'
import { algumCampoPassaDoLimite } from './limitesDoAcervo'
import css from './acervo.module.css'
// #2792: limites dos formulários do acervo (espelham o servidor).
const LIMITES_ARQUIVO = { titulo: 160, prompt: 12000, referencias: 6000 }
const LIMITES_SOLICITACAO = { brief: 12000 }
const MOTIVO_LIMITE = 'Encurte o texto que passou do limite.'
import { ProducaoAcervo, canaisAcervo } from './ProducaoAcervo'
import { FotosCardapio } from './FotosCardapio'
import { SugestoesDoAcervo } from './SugestoesDoAcervo'
import { pratosParaUsar } from '../../../dominio/pratosDoAcervo'

function Foto({ imagem }) {
  const previa = useMiniaturaAcervo(imagem.id)
  return <VisualFoto imagem={imagem} previa={previa} />
}
function VisualFoto({ imagem, previa }) {
  const { url, erro } = previa
  return url ? <img className={css.foto} src={url} alt={imagem.titulo} loading="lazy" /> : <div className={css.foto}>{erro ? 'Prévia indisponível. Atualize o acervo.' : 'Carregando imagem…'}</div>
}
const ids = (imagem) => JSON.parse(imagem.itensJson || '[]')
const formatos = ['1:1', '4:5', '16:9', '9:16', '3:2', 'livre']

function EscolhaDeImagem({ listar, ocupado, pratoId, aoEscolher }) {
  const [busca, setBusca] = useState('')
  const [pagina, setPagina] = useState(0)
  const [tentativa, setTentativa] = useState(0)
  const [resultado, setResultado] = useState(null)
  useEffect(() => {
    let ativo = true
    const tempo = setTimeout(() => {
      listar(pagina, { busca }).then(imagens => {
        if (ativo) setResultado({ busca, pagina, tentativa, imagens, erro: '' })
      }).catch(e => {
        if (ativo) setResultado({ busca, pagina, tentativa, imagens: [], erro: e.message })
      })
    }, 250)
    return () => { ativo = false; clearTimeout(tempo) }
  }, [busca, pagina, tentativa, listar])
  const carregando = !resultado || resultado.busca !== busca || resultado.pagina !== pagina || resultado.tentativa !== tentativa
  const imagens = carregando ? [] : resultado.imagens
  const erro = carregando ? '' : resultado.erro
  return <div className={css.formulario}>
    <label>Buscar imagem aprovada<input type="search" value={busca} disabled={ocupado} onChange={e => { setBusca(e.target.value); setPagina(0) }} placeholder="Título da imagem" /></label>
    <div className={css.acoes}>
      <Botao disabled={!pagina || carregando || ocupado} onClick={() => setPagina(pagina - 1)}>Anterior</Botao>
      <output>Página {pagina + 1}</output>
      <Botao disabled={imagens.length < 60 || carregando || ocupado} onClick={() => setPagina(pagina + 1)}>Próxima</Botao>
      {busca && <Botao disabled={ocupado} onClick={() => { setBusca(''); setPagina(0) }}>Limpar busca</Botao>}
    </div>
    {carregando ? <EsqueletoDeLista linhas={3} altura="calc(var(--toque) * 3)">Carregando imagens…</EsqueletoDeLista> : erro ? <div><p role="alert" className={css.erro}>{erro}</p><Botao disabled={ocupado} onClick={() => setTentativa(tentativa + 1)}>Tentar de novo</Botao></div> : <>
      <div className={css.grade}>{imagens.filter(i => i.aprovadoEm).map(i =>
        <button type="button" key={i.id} className={css.cartao} disabled={ocupado} onClick={() => aoEscolher(i)}>
          <Foto imagem={i} /><strong>{i.titulo}</strong><span>{ids(i).includes(pratoId) ? 'Já vinculada a este prato' : i.origem + ' · ' + i.formato}</span>
        </button>)}</div>
      {!imagens.some(i => i.aprovadoEm) && <div><p>Nenhuma imagem aprovada nesta página.</p><p>Tente outra busca{imagens.length === 60 ? ' ou avance para a próxima página' : ''}. Para aprovar uma imagem, feche esta janela e abra sua ficha no acervo.</p></div>}
    </>}
  </div>
}


export function AbaAcervo() {
  const a = useAcervo()
  const [busca, setBusca] = useState('')
  const [filtros, setFiltros] = useState({})
  // Com que filtro a lista atual foi respondida: o campo muda antes de a resposta chegar.
  const [resposta, setResposta] = useState({ imagens: a.imagens, filtros: a.filtros })
  if (resposta.imagens !== a.imagens) setResposta({ imagens: a.imagens, filtros: a.filtros })
  useEffect(() => {
    const tempo = setTimeout(() => a.setFiltros({ ...filtros, busca }), 300)
    return () => clearTimeout(tempo)
  }, [busca, filtros])
  const [selecionada, setSelecionada] = useState(null)
  const [passou, setPassou] = useState(false)
  const selecionadaAtual = useRef(null)
  const [dialogo, definirDialogo] = useState(null)
  const fluxoAtual = useRef(0)
  const setDialogo = (novo) => { fluxoAtual.current++; setPassou(false); definirDialogo(novo) }
  const [historico, setHistorico] = useState([])
  const [publicacao, setPublicacao] = useState(null)
  const [imagemEscolhida, setImagemEscolhida] = useState(null)
  const [aviso, setAviso] = useState('')
  const [solicitacaoId, setSolicitacaoId] = useState(null)
  // #1808: o prato escolhido na ficha ("Usar em um prato") e o prato clicado em "Fotos do cardápio".
  const [pratoEscolhido, setPratoEscolhido] = useState('')
  const [pratoAlvo, setPratoAlvo] = useState(null)
  const [paraGaleria, setParaGaleria] = useState(false)
  const detalhe = useRef(null)
  const imagem = dialogo === 'publicar' && imagemEscolhida ? imagemEscolhida : a.imagens.find((i) => i.id === selecionada)
  const previa = useMiniaturaAcervo(imagem?.id)
  // #2792 (revisão): a versão do Canva abre com o título preenchido; se ele já passa do limite, o Guardar abre travado.
  const formArquivo = useRef(null)
  useEffect(() => {
    if (formArquivo.current) setPassou(algumCampoPassaDoLimite(formArquivo.current, LIMITES_ARQUIVO))
  }, [dialogo])
  useEffect(() => {
    if (selecionada && detalhe.current) {
      detalhe.current.focus({ preventScroll: true })
      const reduzirMovimento = window.matchMedia('(prefers-reduced-motion: reduce)').matches
      detalhe.current.scrollIntoView({ block: 'start', behavior: reduzirMovimento ? 'auto' : 'smooth' })
    }
  }, [selecionada])
  const executar = async (acao, mensagem) => {
    const fluxo = fluxoAtual.current
    const resultado = await a.fazer(acao)
    if (resultado !== false && fluxoAtual.current === fluxo) { setDialogo(null); setAviso(mensagem) }
    return resultado
  }
  async function prepararPublicacao(itemId, galeria, imagemId = imagem.id, imagemDoSeletor = null) {
    const fluxo = fluxoAtual.current
    const item = await a.fazer(() => a.obterItem(itemId))
    if (item !== false && selecionadaAtual.current === imagemId && fluxoAtual.current === fluxo) {
      setImagemEscolhida(imagemDoSeletor)
      setPublicacao({ imagemId, itemId, galeria, capaEsperada: item.fotoUrl, nome: item.nome, operacaoId: crypto.randomUUID() })
      setDialogo('publicar')
    }
  }
  const selecionar = (id) => { selecionadaAtual.current = id; setSelecionada(id); setHistorico([]); setPublicacao(null); setPratoEscolhido('') }
  // #1808: na grade "Fotos do cardápio", o clique no prato abre a escolha de uma imagem aprovada.
  const escolherImagemParaPrato = (item) => { setPratoAlvo({ id: item.cardapioItemId, nome: item.nome }); setParaGaleria(false); setDialogo('escolherImagem') }
  async function usarImagemNoPrato(imagemDoSeletor) {
    const imagemId = imagemDoSeletor.id
    selecionar(imagemId)
    setPratoEscolhido(pratoAlvo.id)
    await prepararPublicacao(pratoAlvo.id, paraGaleria, imagemId, imagemDoSeletor)
  }
  async function enviarArquivo(e) {
    e.preventDefault()
    if (algumCampoPassaDoLimite(e.currentTarget, LIMITES_ARQUIVO)) return
    const f = new FormData(e.currentTarget)
    const pai = dialogo === 'retorno' ? imagem : null
    const origem = pai ? 'Canva' : f.get('origem')
    const dados = { titulo: f.get('titulo'), origem, formato: f.get('formato'),
      itens: pai ? ids(pai) : f.getAll('itemId').filter(Boolean), natureza: f.get('natureza'), prompt: f.get('prompt') || '', referencias: f.get('referencias') || '',
      originalId: pai?.id ?? null, canvaUrl: pai?.canvaUrl ?? null, solicitacaoId: f.get('solicitacaoId') || null }
    await executar(() => a.api.adicionarImagem(f.get('file'), dados), 'Imagem guardada. Confira esta versão antes de aprovar.')
  }
  const bancoVazio = !a.carregando && !a.erro && !a.imagens.length && !Object.values(resposta.filtros).some(Boolean) && !a.pagina
  return <section className={css.raiz} aria-label="Banco de imagens">
    <TopoDaTela>
      <BotaoIcone rotulo="Atualizar acervo" icone="refresh-cw" disabled={a.ocupado || a.carregando} onClick={() => a.carregar().catch((e) => a.setErro(e.message))} />
      <Explicacao rotulo="Como funciona o banco de imagens">
        <p>Fotos dos produtos e suas porções. O original é preservado: cada edição entra como nova versão e precisa de aprovação antes de ir para um prato.</p>
      </Explicacao>
      <Botao icone="conversa" disabled={a.ocupado} onClick={() => { setSolicitacaoId(crypto.randomUUID()); setDialogo('solicitar') }}><span>Solicitar<span className={css.objeto}> imagem</span></span></Botao>
      {!bancoVazio && <Botao variante="primario" icone="mais" disabled={a.ocupado} onClick={() => setDialogo('upload')}><span>Adicionar<span className={css.objeto}> imagem</span></span></Botao>}
    </TopoDaTela>
    {a.erro && <p role="alert" className={css.erro}>{a.erro}</p>}
    {aviso && <p role="status">{aviso}</p>}
    {a.aviso && <p role="status">{a.aviso}</p>}
    <FotosCardapio acervo={a} aoEscolherPrato={escolherImagemParaPrato} />
    <Secao titulo="Originais e versões do acervo">
      {!bancoVazio && <BarraDeFiltros className={css.filtros}>
        <CampoTexto type="search" data-lupa rotulo="Buscar em todo o acervo" placeholder="Buscar em todo o acervo" value={busca} disabled={a.ocupado} onChange={(e) => setBusca(e.target.value)} />
        {[
          ['origem', 'Origem', 'da imagem', [['Fotografia', 'Foto real'], ['IA', 'Imagem gerada'], ['Canva', 'Exportação Canva']]],
          ['natureza', 'Natureza', 'da imagem', [['Produto', 'Imagem de produto'], ['Comunicacao', 'Peça de comunicação'], ['NaoClassificada', 'Classificação pendente']]],
          ['formato', 'Formato', 'da imagem', formatos.map((f) => [f, f])],
          ['itemId', 'Produto', 'vinculado', a.itens.map((i) => [i.cardapioItemId, i.nome])],
          ['canal', 'Uso', 'confirmado', Object.entries(canaisAcervo)],
        ].map(([campo, titulo, resto, opcoes]) => <CampoSelecao key={campo} rotulo={<span>{titulo}<span className="sr"> {resto}</span></span>} value={filtros[campo] || ''} disabled={a.ocupado}
          onChange={(e) => setFiltros({ ...filtros, [campo]: e.target.value })}
          opcoes={[{ valor: '', rotulo: 'Todos' }, ...opcoes.map(([valor, rotulo]) => ({ valor, rotulo }))]} />)}
      </BarraDeFiltros>}
      {a.carregando ? <EsqueletoDeLista linhas={3} altura="calc(var(--toque) * 5)">Carregando acervo…</EsqueletoDeLista> : <div className={`${css.grade} ${css.originais}`}>
        {a.imagens.map((i) =>
          <button type="button" disabled={a.ocupado} key={i.id} aria-pressed={selecionada === i.id} className={`${css.cartao} ${selecionada === i.id ? css.ativo : ''}`} onClick={() => { selecionar(i.id); setDialogo(null) }}>
            <Foto imagem={i} /><strong>{i.titulo}</strong><span>{i.origem} · {i.formato}{i.aprovadoEm ? '' : ' · Em revisão'}</span>
          </button>)}
        {!a.imagens.length && !a.erro && (bancoVazio
          ? <Vazio icone="imagem" centro titulo="Nenhuma imagem no banco ainda" acao={<Botao variante="primario" icone="mais" onClick={() => setDialogo('upload')}>Adicionar imagem</Botao>}>Envie a primeira foto de um prato.</Vazio>
          : <p>Nenhuma imagem nos filtros selecionados.</p>)}
      </div>}
      {(a.pagina > 0 || a.imagens.length >= 60) && <div className={css.acoes}><Botao disabled={!a.pagina || a.carregando || a.ocupado} onClick={() => a.setPagina(a.pagina - 1)}>Anterior</Botao><span>Página {a.pagina + 1}</span><Botao disabled={a.imagens.length < 60 || a.carregando || a.ocupado} onClick={() => a.setPagina(a.pagina + 1)}>Próxima</Botao></div>}
    </Secao>
    {imagem && <section ref={detalhe} tabIndex={-1} className={css.detalhe} aria-label="Ficha da imagem">
      <div><h3>{imagem.titulo}</h3><p>{imagem.origem === 'IA' ? 'Imagem ilustrativa gerada por IA.' : `${imagem.origem}.`} Original preservado. Uma edição deve ser adicionada como nova versão.</p>
      <div className={css.acoes}><Botao disabled={a.ocupado || estaNoApp()} onClick={() => a.baixar(imagem.id, (blob) => salvarImagem(blob, imagem.titulo))}>Baixar original para Canva</Botao>
        <Botao onClick={() => setDialogo('canva')}>Vincular design Canva</Botao>
        {imagem.canvaUrl && <><a href={imagem.canvaUrl} target="_blank" rel="noopener noreferrer">Abrir design no Canva</a><Botao onClick={() => setDialogo('retorno')}>Adicionar versão do Canva</Botao></>}
        {!imagem.aprovadoEm && <Botao variante="primario" disabled={!previa.url || a.ocupado} onClick={() => setDialogo('aprovar')}>Revisar e aprovar</Botao>}
      </div>
      {estaNoApp() && <p role="note">{AVISO_APP_NAO_BAIXA}</p>}
      <p>Canva: baixe o original, edite o design e adicione a exportação como nova versão. A conexão por conta ainda não está configurada.</p>
      <details><summary>Prompt e referências</summary><p className={css.texto}>{imagem.prompt || 'Sem prompt.'}</p><p className={css.texto}>{imagem.referencias || 'Sem referências registradas.'}</p><small>SHA-256: {imagem.sha256}</small></details>
      <h4>Adequação por canal</h4><p>{imagem.largura && imagem.altura ? `${imagem.largura} × ${imagem.altura} px` : 'Dimensões serão conferidas ao confirmar o uso.'} · {imagem.natureza === 'Comunicacao' ? 'Peça de comunicação' : imagem.natureza === 'Produto' ? 'Imagem de produto' : 'Classificação pendente'}</p>
      <Botao disabled={a.ocupado} onClick={() => setDialogo('classificar')}>Classificar imagem</Botao>
      <p>{a.usos.filter((u) => u.imagemId === imagem.id).map((u) => `${canaisAcervo[u.canal]}${u.larguraMm ? ` (${u.larguraMm} × ${u.alturaMm} mm)` : ''}`).join(' · ') || 'Nenhum uso confirmado.'}</p>
      <Botao disabled={!imagem.aprovadoEm || !previa.url || a.ocupado} onClick={() => setDialogo('uso')}>Confirmar adequação a um canal</Botao>
      <h4>Usar no cardápio</h4>
      {ids(imagem).map((id) => <div className={css.linha} key={id}><span>{a.itens.find((i) => i.cardapioItemId === id)?.nome || 'Item vinculado'}</span>
        <div className={css.acoes}><Botao disabled={!imagem.aprovadoEm || !previa.url || a.ocupado} onClick={() => prepararPublicacao(id, false)}>Prévia como capa</Botao><Botao disabled={!imagem.aprovadoEm || !previa.url || a.ocupado} onClick={() => prepararPublicacao(id, true)}>Adicionar à galeria</Botao></div></div>)}
      {!ids(imagem).length && <p>Imagem de uso geral, sem item de cardápio vinculado.</p>}
      <div className={css.linha}>
        <label className={css.campo}>Usar em um prato
          <select value={pratoEscolhido} disabled={!imagem.aprovadoEm || a.ocupado} onChange={(e) => setPratoEscolhido(e.target.value)}>
            <option value="">Escolha o prato</option>
            {pratosParaUsar(a.itens, ids(imagem)).map((p) => <option key={p.id} value={p.id}>{p.vinculado ? `${p.nome} (já vinculada)` : p.nome}</option>)}
          </select>
        </label>
        <div className={css.acoes}><Botao disabled={!pratoEscolhido || !imagem.aprovadoEm || !previa.url || a.ocupado} onClick={() => prepararPublicacao(pratoEscolhido, false)}>Prévia como capa</Botao><Botao disabled={!pratoEscolhido || !imagem.aprovadoEm || !previa.url || a.ocupado} onClick={() => prepararPublicacao(pratoEscolhido, true)}>Adicionar à galeria</Botao></div>
      </div>
      {!imagem.aprovadoEm && <p>Aprove esta versão para usar a imagem em um prato.</p>}
      <Botao disabled={a.ocupado} onClick={async () => { const fluxo = fluxoAtual.current; const h = await a.fazer(() => a.api.historicoImagem(imagem.id)); if (h !== false && selecionadaAtual.current === imagem.id && fluxoAtual.current === fluxo) setHistorico(h) }}>Consultar publicações</Botao>
      {historico.map((h) => <p key={h.id}>{new Date(h.criadoEm).toLocaleString('pt-BR')} · {h.galeria ? 'Galeria' : 'Capa'} · <a href={a.fotoUrl(h.url)} target="_blank" rel="noopener noreferrer">Ver arquivo publicado</a></p>)}
      </div><div><VisualFoto imagem={imagem} previa={previa} />{previa.erro && <Botao onClick={previa.tentar}>Tentar prévia novamente</Botao>}</div>
    </section>}
    <SugestoesDoAcervo acervo={a} />
    <ProducaoAcervo acervo={a} />
    <details className={css.recolhida} open={a.solicitacoes.length > 0 || undefined}>
      <summary><h2>Fila de produção</h2><span>{a.solicitacoes.length || null}</span><Icone nome="chevron-down" tamanho={20} /></summary>
      <div className={css.acoes}><Explicacao rotulo="O que é a fila de produção"><p>Solicitações ficam registradas para execução assistida com as referências do acervo.</p></Explicacao></div>
      {a.solicitacoes.map((s) => <details key={s.id}><summary>{a.itens.find((i) => i.cardapioItemId === s.itemId)?.nome || 'Item'} · {s.formato} · {s.concluidoEm ? 'Concluída; revisar resultado' : 'Pendente'}</summary><p className={css.texto}>{s.brief}</p><p>Referências: {JSON.parse(s.referenciasJson).map((id) => a.imagens.find((i) => i.id === id)?.titulo || id).join(', ') || 'Nenhuma'}</p><small>Solicitação: {s.id}{s.briefingId && ` · Briefing: ${s.briefingId}`}</small></details>)}
      {!a.solicitacoes.length && <p className={css.vazioCurto}>Nenhuma solicitação registrada.</p>}
    </details>
    {dialogo && <Modal titulo={({ upload: 'Adicionar original', retorno: 'Adicionar exportação do Canva', canva: 'Vincular design', aprovar: 'Aprovar esta versão', publicar: 'Conferir publicação', escolherImagem: pratoAlvo ? `Imagem para ${pratoAlvo.nome}` : 'Imagem para o prato', solicitar: 'Solicitar nova imagem', uso: 'Confirmar adequação ao canal', classificar: 'Classificar imagem' })[dialogo]} aoFechar={a.ocupado ? undefined : () => setDialogo(null)}>
      {a.erro && <p role="alert" className={css.erro}>{a.erro}</p>}
      {(dialogo === 'upload' || dialogo === 'retorno') && <form ref={formArquivo} className={css.formulario} onSubmit={enviarArquivo} onInput={(e) => setPassou(algumCampoPassaDoLimite(e.currentTarget, LIMITES_ARQUIVO))}>
        <CampoComLimite rotulo="Título" como="input" limite={160} name="titulo" required defaultValue={dialogo === 'retorno' ? `${imagem.titulo} · Canva` : ''} />
        <label>Arquivo PNG, JPEG ou WebP, até 6 MB<input name="file" type="file" accept="image/png,image/jpeg,image/webp" required /></label>
        {dialogo === 'upload' && <><label>Origem<select name="origem"><option value="Fotografia">Fotografia</option><option value="IA">Geração por IA</option></select></label><label>Item do cardápio<select name="itemId"><option value="">Uso geral</option>{a.itens.map((i) => <option key={i.cardapioItemId} value={i.cardapioItemId}>{i.nome}</option>)}</select></label></>}
        <label>Formato<select name="formato" defaultValue={imagem?.formato || '4:5'}>{formatos.map((f) => <option key={f}>{f}</option>)}</select></label>
        <label>Natureza<select name="natureza" defaultValue={dialogo === 'retorno' ? 'Comunicacao' : 'Produto'}><option value="Produto">Imagem de produto</option><option value="Comunicacao">Peça de comunicação</option></select></label>
        <CampoComLimite rotulo="Prompt da geração" limite={12000} name="prompt" /><CampoComLimite rotulo="Referências" limite={6000} name="referencias" />
        {dialogo === 'upload' && <label>Atende uma solicitação<select name="solicitacaoId" onChange={(e) => { const pedido = a.solicitacoes.find((s) => s.id === e.target.value); if (pedido) { const f = e.target.form; f.elements.itemId.value = pedido.itemId; f.elements.formato.value = pedido.formato; f.elements.prompt.value = pedido.brief; f.elements.referencias.value = pedido.referenciasJson; if (pedido.briefingId) f.elements.origem.value = 'IA'; f.dispatchEvent(new Event('input', { bubbles: true })) } }}><option value="">Nenhuma</option>{a.solicitacoes.filter((s) => !s.concluidoEm).map((s) => <option value={s.id} key={s.id}>{a.itens.find((i) => i.cardapioItemId === s.itemId)?.nome} · {s.formato}</option>)}</select></label>}
        <Botao tipo="submit" variante="primario" disabled={a.ocupado || passou} motivo={passou ? MOTIVO_LIMITE : undefined}>Guardar versão</Botao>
      </form>}
      {dialogo === 'canva' && <form className={css.formulario} onSubmit={(e) => { e.preventDefault(); const url = new FormData(e.currentTarget).get('url'); executar(() => a.api.vincularCanva(imagem.id, url), 'Design vinculado.') }}><label>Link do design Canva<input name="url" type="url" required defaultValue={imagem.canvaUrl || ''} /></label><Botao tipo="submit" disabled={a.ocupado}>Salvar vínculo</Botao></form>}
      {dialogo === 'classificar' && <form className={css.formulario} onSubmit={(e) => { e.preventDefault(); const natureza = new FormData(e.currentTarget).get('natureza'); executar(() => a.api.classificarImagem(imagem.id, natureza, imagem.natureza), 'Classificação registrada. Origem e original preservados.') }}><label>Natureza da imagem<select name="natureza" disabled={a.ocupado} defaultValue={imagem.natureza === 'Comunicacao' ? 'Comunicacao' : 'Produto'}><option value="Produto">Imagem de produto</option><option value="Comunicacao">Peça de comunicação</option></select></label><p>Uma fotografia e uma imagem IA conservam sua origem mesmo quando usadas em uma peça.</p><Botao tipo="submit" disabled={a.ocupado}>Confirmar classificação</Botao></form>}
      {dialogo === 'uso' && <form className={css.formulario} onSubmit={(e) => { e.preventDefault(); const f = new FormData(e.currentTarget); executar(() => a.api.confirmarUso(imagem.id, { canal: f.get('canal'), larguraMm: f.get('larguraMm') ? Number(f.get('larguraMm')) : null, alturaMm: f.get('alturaMm') ? Number(f.get('alturaMm')) : null }), 'Adequação registrada para este canal. A imagem não foi publicada.') }}>
        <VisualFoto imagem={imagem} previa={previa} /><label>Canal<select name="canal">{Object.entries(canaisAcervo).map(([id, nome]) => <option key={id} value={id}>{nome}</option>)}</select></label>
        <p>Confira alimento, composição e legibilidade no canal. A proporção e resolução serão conferidas no original.</p>
        <label>Largura em mm, somente impressão<input name="larguraMm" type="number" min="0.1" max="2000" step="0.1" /></label><label>Altura em mm, somente impressão<input name="alturaMm" type="number" min="0.1" max="2000" step="0.1" /></label>
        <p>Impressão exige pelo menos 300 dpi no tamanho informado. Arte final e prova física devem ser conferidas separadamente.</p><Botao tipo="submit" disabled={!previa.url || a.ocupado}>Confirmar este uso</Botao>
      </form>}
      {dialogo === 'aprovar' && <div className={css.formulario}><VisualFoto imagem={imagem} previa={previa} /><p>Confira a apresentação do prato, os ingredientes visíveis e a adequação da imagem aos itens vinculados. A aprovação vale para esta versão.</p><Botao variante="primario" disabled={!previa.url || a.ocupado} onClick={() => executar(() => a.api.aprovarImagem(imagem.id), 'Versão aprovada para uso.')}>Aprovar esta versão</Botao></div>}
      {dialogo === 'publicar' && <div className={css.formulario}><h3>{publicacao.nome}</h3><VisualFoto imagem={imagem} previa={previa} /><p>{publicacao.galeria ? 'Acrescentar esta imagem à galeria.' : 'Usar esta versão como capa do prato no site.'}</p>{!ids(imagem).includes(publicacao.itemId) && <p>A imagem passa a ficar vinculada a este prato no acervo.</p>}{publicacao.capaEsperada && <details><summary>Ver capa atual</summary><img className={css.foto} src={a.fotoUrl(publicacao.capaEsperada)} alt="Capa atual do prato" loading="lazy" /></details>}<Botao variante="primario" disabled={!previa.url || a.ocupado} onClick={() => executar(() => a.api.publicarImagem(publicacao.imagemId, publicacao), 'Publicação registrada. A nova imagem já está no cardápio.')}>Confirmar publicação</Botao></div>}
      {dialogo === 'escolherImagem' && pratoAlvo && <div className={css.formulario}>
        <p>Escolha uma imagem aprovada do acervo. Você confere a prévia antes de publicar.</p>
        <fieldset><label><input type="checkbox" checked={paraGaleria} disabled={a.ocupado} onChange={(e) => setParaGaleria(e.target.checked)} /> Adicionar à galeria em vez de trocar a capa</label></fieldset>
        <EscolhaDeImagem listar={a.api.listarImagens} ocupado={a.ocupado} pratoId={pratoAlvo.id} aoEscolher={usarImagemNoPrato} />
      </div>}
      {dialogo === 'solicitar' && <form className={css.formulario} onInput={(e) => setPassou(algumCampoPassaDoLimite(e.currentTarget, LIMITES_SOLICITACAO))} onSubmit={(e) => { e.preventDefault(); if (algumCampoPassaDoLimite(e.currentTarget, LIMITES_SOLICITACAO)) return; const f = new FormData(e.currentTarget); executar(() => a.api.solicitarImagem({ operacaoId: solicitacaoId, itemId: f.get('itemId'), formato: f.get('formato'), brief: f.get('brief'), referencias: imagem ? [imagem.id] : [] }), 'Solicitação registrada na fila.') }}>
        <label>Item<select name="itemId" required>{a.itens.map((i) => <option key={i.cardapioItemId} value={i.cardapioItemId}>{i.nome}</option>)}</select></label>
        <label>Formato<select name="formato">{formatos.map((f) => <option key={f}>{f}</option>)}</select></label><CampoComLimite rotulo="Descreva o que precisa" limite={12000} name="brief" required />
        <p>{imagem ? `Referência: ${imagem.titulo}` : 'Selecione uma imagem no acervo antes de solicitar se quiser usá-la como referência.'}</p><Botao tipo="submit" variante="primario" disabled={a.ocupado || passou} motivo={passou ? MOTIVO_LIMITE : undefined}>Registrar solicitação</Botao>
      </form>}
    </Modal>}
  </section>
}
