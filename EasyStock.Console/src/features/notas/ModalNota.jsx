import { useEffect, useLayoutEffect, useRef, useState } from 'react'
import { Botao } from '../../componentes/Botao'
import { BotaoIcone } from '../../componentes/BotaoIcone'
import { notasRecentes } from '../../dominio/notas'
import { somarProposta } from '../../aplicacao/rascunhosDeNotas'
import { falhaDaNota } from '../../aplicacao/envioDaNota'
import { dialogoModalAberto } from '../../aplicacao/atalhoDeTecla'
import { FalhaDoEnvio } from '../../componentes/FalhaDoEnvio'
import { CampoArea } from '../../componentes/Campo'
import { limitarPainelMovel, proximaFrentePainel } from '../../hooks/estadoPainelMovel'
import { janelaDosPaineis, observarAreaDosPaineis } from '../../hooks/areaDosPaineis'
import css from './ModalNota.module.css'

const focoDoCompositor = () => globalThis.document?.querySelector?.('[data-area-envio] textarea:not(:disabled)')
  ?? globalThis.document?.querySelector?.('[data-area-envio] button:not(:disabled)')

// #1839: a nota abre como um post-it pequeno logo acima do composer, sem cobrir a conversa. Esc fecha,
// Ctrl+Enter salva. Salva, ela fica fixa no topo do Resumo, junto das tags e do cadastro.
export function ModalNota({ nomeCliente, aoSalvar, aoFechar, aoComanda, aoGuardar, rascunho, notas = [], aoSugerir = null,
  embutida = false, visivel = true, outraConversa = false, textoInicial = '' }) {
  const [texto, setTexto] = useState(rascunho?.texto ?? textoInicial)
  // #2185 (F29): a nota proposta pela IA é somada ao rascunho por fora (`versao` sobe). O editor já aberto
  // troca o texto dele em vez de seguir mostrando o antigo, e a posição vai para o fim do que entrou.
  const versaoDoRascunho = rascunho?.versao ?? 0
  const [versaoVista, setVersaoVista] = useState(versaoDoRascunho)
  if (versaoDoRascunho !== versaoVista) {
    setVersaoVista(versaoDoRascunho)
    setTexto(rascunho.texto)
  }
  const [ocupado, setOcupado] = useState(false)
  const [erro, setErro] = useState(null)
  const [frente, setFrente] = useState(proximaFrentePainel)
  const salvando = useRef(false)
  const campo = useRef(null)
  const postit = useRef(null)
  const [geometria, setGeometria] = useState(null)
  // Antes do commit: o efeito de abertura ainda não transferiu o foco ao campo.
  const abridor = useRef(globalThis.document?.activeElement ?? null)
  const montada = useRef(true)
  const [confirmada, setConfirmada] = useState(false)
  const contextoAtual = useRef({ visivel, outraConversa })
  contextoAtual.current = { visivel, outraConversa }
  const vazio = texto.trim().length === 0
  const emGravacao = ocupado || Boolean(rascunho?.gravando)
  const falha = rascunho ? { texto: rascunho.erro, repetir: rascunho.repetir } : { texto: erro }
  // #4174: fechada, atrás de outro painel, de outra tela ou de uma janela, a nota não mostra a própria falha.
  const estaNaTela = () => (postit.current?.getClientRects().length ?? 0) > 0 && !dialogoModalAberto()
  const posicao = useRef(rascunho ?? { texto: textoInicial, inicio: textoInicial.length, fim: textoInicial.length, rolagem: 0 })
  function guardarCampo(no = campo.current) {
    if (!no) return
    posicao.current = { texto: no.value, inicio: no.selectionStart, fim: no.selectionEnd, rolagem: no.scrollTop }
    aoGuardar?.(posicao.current)
  }

  function fechar() {
    if (!montada.current) return
    guardarCampo()
    const interno = () => postit.current?.contains?.(globalThis.document?.activeElement) === true
    const contexto = contextoAtual.current
    const devolver = montada.current && contexto.visivel && !contexto.outraConversa && interno()
    aoFechar()
    const destino = abridor.current?.isConnected ? abridor.current : focoDoCompositor()
    // O callback pode focar outro controle. Não disputa esse foco nem o de uma ação externa.
    if (devolver && (interno() || document.activeElement === document.body)
      && destino?.isConnected && destino !== document.body && destino !== document.documentElement
      && typeof destino.focus === 'function' && !destino.disabled
      && destino.getClientRects().length > 0) destino.focus({ preventScroll: true })
  }

  const [sugerindo, setSugerindo] = useState(false)
  const [semSugestao, setSemSugestao] = useState(false)
  // Fechar a nota descarta o pedido em voo, mesmo que ela reabra antes da resposta.
  const pedidoDeSugestao = useRef(null)
  useLayoutEffect(() => {
    if (visivel) return
    pedidoDeSugestao.current = null
    setSemSugestao(false)
    setSugerindo(false)
  }, [visivel])
  async function sugerir() {
    const pedido = {}
    pedidoDeSugestao.current = pedido
    setSemSugestao(false)
    setSugerindo(true)
    // #4070: o botão desabilita ou some; sem o foco na nota, o que ela digitar vira atalho da conversa de trás.
    campo.current.focus()
    const sugestao = await aoSugerir()
    // #4070: a resposta velha não encerra a espera do pedido novo.
    if (pedidoDeSugestao.current === pedido) setSugerindo(false)
    if (!montada.current || pedidoDeSugestao.current !== pedido || salvando.current) return
    if (!sugestao) return setSemSugestao(true)
    // O texto do campo agora, não o do clique: ela pode ter seguido digitando.
    const somado = somarProposta(campo.current.value, sugestao)
    setTexto(somado)
    guardarCampo({ value: somado, selectionStart: somado.length, selectionEnd: somado.length, scrollTop: 0 })
    campo.current.focus()
  }

  // #4174: "Tentar de novo" e o botão de sempre fazem o mesmo envio; na repetição o foco fica na faixa.
  async function salvar(repetindo = false) {
    if (vazio || salvando.current || rascunho?.gravando) return
    salvando.current = true
    if (!repetindo) campo.current?.focus()
    setOcupado(true)
    if (!repetindo) setErro(null)
    try {
      if (await aoSalvar(texto.trim(), repetindo, estaNaTela) !== true) {
        setErro(falhaDaNota(null).texto)
      } else {
        setConfirmada(true)
        fechar()
      }
    } catch (erroDoEnvio) {
      setErro(falhaDaNota(erroDoEnvio).texto)
    } finally {
      salvando.current = false
      setOcupado(false)
    }
  }

  useLayoutEffect(() => {
    if (versaoVista === 0 || !rascunho) return
    posicao.current = { texto: rascunho.texto, inicio: rascunho.fim, fim: rascunho.fim, rolagem: 0 }
    campo.current?.setSelectionRange(rascunho.fim, rascunho.fim)
    // eslint-disable-next-line react-hooks/exhaustive-deps -- só quando a versão muda
  }, [versaoVista])
  // Mostrar o mesmo nó mantém desfazer. O espelho restaura seleção/rolagem também após remonte.
  useLayoutEffect(() => {
    if (!visivel || !campo.current) return
    const salva = { ...posicao.current }
    campo.current.focus({ preventScroll: true })
    campo.current.setSelectionRange(salva.inicio, salva.fim)
    campo.current.scrollTop = salva.rolagem
  }, [visivel])
  useLayoutEffect(() => {
    if (!visivel || embutida) return
    const ajustar = () => {
      const janela = janelaDosPaineis()
      const altura = postit.current?.scrollHeight ?? 205
      // #4070: no mesmo lugar da camada de Mensagens, acima do campo e presa à direita dele.
      const area = globalThis.document?.querySelector?.('[data-area-envio]')?.getBoundingClientRect?.()
      const x = area?.width ? area.right - 372 : (janela.largura - 360) / 2
      const y = (area?.height ? area.top : janela.reserva?.y ?? janela.altura - 104) - altura - 8
      const proxima = limitarPainelMovel({ x, y }, { largura: 360, altura }, janela)
      if (proxima.altura < 48 && postit.current?.contains(globalThis.document?.activeElement)) {
        focoDoCompositor()?.focus({ preventScroll: true })
      }
      setGeometria(atual => atual && Object.keys(proxima).every(chave => proxima[chave] === atual[chave]) ? atual : proxima)
    }
    ajustar()
    return observarAreaDosPaineis(ajustar, postit.current)
  }, [visivel, embutida])
  useEffect(() => {
    montada.current = true
    return () => { montada.current = false }
  }, [])
  // Esc só fecha quando o foco está no post-it: o Esc de um modal ou da barra "/" não apaga a nota.
  const aoTeclar = (e) => { if (e.key === 'Escape' && !e.defaultPrevented) { e.stopPropagation(); fechar() } }

  return (
    <dialog ref={postit} open={visivel} className={`${css.postit} ${embutida ? css.embutida : ''}`} style={embutida ? undefined : { zIndex: frente, ...(geometria ? { left: geometria.x, top: geometria.y, bottom: 'auto', transform: 'none', width: geometria.largura, maxHeight: geometria.altura, visibility: geometria.altura < 48 ? 'hidden' : undefined } : {}) }} aria-label={`Nota interna de ${nomeCliente}`} onKeyDown={aoTeclar}
      onFocusCapture={() => setFrente(proximaFrentePainel())} onPointerDownCapture={() => setFrente(proximaFrentePainel())}>
      <div className={css.cabeca}>
        <p className={css.titulo}>Nota <span>· só a equipe vê</span></p>
        <BotaoIcone icone="x" rotulo="Fechar a nota" onClick={fechar} />
      </div>
      {outraConversa && <p role="status">Esta nota continua na ficha de {nomeCliente}.</p>}
      {notas.length > 0 && <ul className={css.feitas} aria-label="Notas já feitas">
        {notasRecentes(notas).map((n) => <li key={n.id}>{n.texto}<small>{[n.autor, n.em].filter(Boolean).join(', ')}</small></li>)}
      </ul>}
      <CampoArea
        rotulo="Texto da nota"
        rotuloOculto
        rows={3}
        value={texto}
        ref={campo}
        readOnly={emGravacao}
        aria-busy={emGravacao}
        aria-label={`Texto da nota de ${nomeCliente}`}
        onChange={(e) => { setTexto(e.target.value); setSemSugestao(false); guardarCampo(e.target) }}
        onSelect={(e) => guardarCampo(e.target)}
        onScroll={(e) => guardarCampo(e.target)}
        onBlur={(e) => guardarCampo(e.target)}
        onKeyDown={(e) => { if (e.key === 'Enter' && (e.ctrlKey || e.metaKey)) { e.preventDefault(); salvar() } }}
        placeholder="Ex.: prefere a massa mais al dente."
      />
      {falha.texto && <FalhaDoEnvio falha={falha} enviado={rascunho?.envio?.texto} digitado={texto} className={css.faixa} classeDoTexto={css.erro}
        ocupado={emGravacao} aoRepetir={() => salvar(true)} focoDepois={campo} />}
      {semSugestao && <p role="status">Sem sugestão agora.</p>}
      <div className={css.acoes}>
        {aoSugerir && <Botao variante="texto" icone="sparkles" disabled={sugerindo || emGravacao} onClick={sugerir}>{sugerindo ? 'Pensando…' : 'Sugerir'}</Botao>}
        <Botao variante="texto" icone="shopping-cart" onClick={() => { guardarCampo(); aoComanda?.() }}>Pedido</Botao>
        <Botao variante="primario" disabled={vazio || emGravacao} onClick={() => salvar()}>
          {confirmada ? 'Nota salva' : emGravacao ? 'Salvando…' : 'Adicionar'}
        </Botao>
      </div>
    </dialog>
  )
}
