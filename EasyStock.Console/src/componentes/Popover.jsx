import { useEffect, useLayoutEffect, useRef, useState } from 'react'
import { createPortal } from 'react-dom'
import { useEscape } from '../hooks/useEscape'
import { proximaFrentePainel } from '../hooks/estadoPainelMovel'
import { Icone } from './Icone'
import { janelaPorCima } from './Modal'
import css from './Popover.module.css'

const SELETOR_ITENS = '[role="menuitem"], [role="menuitemradio"], [role="menuitemcheckbox"]'
const SELETOR_FOCAVEIS = ['button:not(:disabled)', 'a[href]', 'input:not(:disabled)', 'select:not(:disabled)', 'textarea:not(:disabled)', '[tabindex]']
  .map((no) => `${no}:not([tabindex="-1"])`).join(', ')
const DISPOSICAO = { linha: css.linha, faixa: css.faixa }
const janelaDe = (no) => no?.closest('dialog[open]') ?? null
// #4166: as camadas abertas, na ordem em que abriram. Com duas na tela (a lista de mensagens e o emoji), o Esc é só da última.
const camadas = []
const itensHabilitados = (caixa) => [...(caixa?.querySelectorAll(SELETOR_ITENS) ?? [])]
  .filter((item) => !item.disabled && item.getAttribute('aria-disabled') !== 'true')

// #2258 (T1): `alinhamento` diz a que borda do gatilho a camada se prende. O padrão, 'direita', é o
// do cabeçalho (gatilho no canto direito, a camada cresce para a esquerda). Gatilho que mora na
// coluna da esquerda (o filtro das conversas) pede 'esquerda', senão a camada nasce para fora da
// tela; em qualquer dos dois a medição do `portal` mantém a camada inteira dentro da viewport.
//
// `posicao` decide de que lado a camada abre. O padrão continua sendo acima,
// que é onde o composer precisa; 'abaixo' serve para gatilho no topo da tela.
// `children` substitui `grupos`/`aoEscolher` quando o conteúdo não é lista de
// texto (UX-05: grade de foto ou figurinha, por exemplo). Ancoragem, Esc e
// clique fora continuam os mesmos para os dois casos.
//
// #2232 (M1, M4): `item.marcado` (booleano) faz do item uma opção de grupo de escolha única
// (`menuitemradio`, `aria-checked` e a marca visível); `grupo.disposicao === 'linha'` põe os itens do
// grupo lado a lado (em pares); `'faixa'` (#2833) põe todos numa linha só, uma coluna por item, para
// escolha curta como as reações da bolha; `folha` faz o menu `abaixo` abrir como folha inferior de largura cheia no celular,
// sem rolagem interna para o conteúdo atual (o chamador mantém os itens curtos).
//
// `remedir` (#3322): mudar o valor mede o gatilho de novo; serve quando ele anda sem rolagem nem resize da
// janela, como o botão Largura numa barra que cresce.
//
// `portal` (achado do Composer, generalizado aqui): um ancestral com
// overflow-y ou overflow-x diferente de `visible` recorta este popover
// mesmo quando ele sai por um eixo que não é o da rolagem, porque a spec de
// CSS não permite um eixo `visible` com o outro `auto`/`hidden`/`scroll` (só
// dá pra declarar os dois juntos). O Composer já tinha essa correção só para
// o atalho "/"; `portal` faz o mesmo sem exigir que quem chama meça nada: um
// marcador `display:none` nasce no lugar de sempre só para achar, via
// `parentElement`, o retângulo do ancestral `position:relative` de cada
// chamador (todos já têm um, é a âncora do próprio popover hoje), e o
// conteúdo é replantado no dialog aberto mais próximo ou no body. Assim,
// um menu da Ficha permanece na camada modal e não fica no fundo inerte. O
// CSS de .popover continua o mesmo (bottom/top: 100% relativo ao wrapper
// plantado), então quem não passa `portal` renderiza exatamente como antes.
//
// `tambemDentro` (#4166): seletor dos botões de fora da caixa que cuidam desta camada no próprio clique, ou que abrem outra por cima
// dela. O toque neles não é "fora" desta, e com outra camada por cima o toque fora fecha só a de cima, como o Esc.
export function Popover({
  rotulo, grupos, aoEscolher, aoFechar, posicao = 'acima', children, semAutoFoco = false, portal = false, papel = 'menu', folha = false,
  alinhamento = 'direita', largura: larguraPedida = 360, remedir, saindo = false, tambemDentro,
}) {
  const aEsquerda = alinhamento === 'esquerda'
  const caixaRef = useRef(null)
  const marcadorRef = useRef(null)
  const origemRef = useRef(globalThis.document?.activeElement ?? null)
  const [retangulo, setRetangulo] = useState(null)
  const [frente, setFrente] = useState(proximaFrentePainel)
  // #4003: `saindo` é a cópia que o dono mantém por 150 ms para rodar `sumir` (useSaida): inerte, sem Esc nem clique fora.
  useEffect(() => {
    if (saindo) return undefined
    camadas.push(caixaRef)
    return () => { camadas.splice(camadas.indexOf(caixaRef), 1) }
  }, [saindo])
  useEscape(true, (evento) => {
    if (saindo || evento.isComposing || evento.keyCode === 229) return
    // Uma janela aberta sobre este menu recebe seu próprio Escape nativo, mesmo com o foco solto no body.
    if (janelaPorCima(caixaRef.current)) return
    const janelaDoMenu = janelaDe(caixaRef.current)
    const janelaDoFoco = janelaDe(document.activeElement)
    if (janelaDoMenu !== janelaDoFoco) return
    if (camadas.findLast((camada) => janelaDe(camada.current) === janelaDoFoco) !== caixaRef) return
    evento.preventDefault()
    evento.stopImmediatePropagation()
    // `aoFechar` devolver false = o painel recusou fechar (formulário com algo digitado): o foco fica onde está.
    if (aoFechar() === false) return
    if (origemRef.current?.isConnected) origemRef.current.focus()
  }, { capturar: true })

  useLayoutEffect(() => {
    if (!origemRef.current) origemRef.current = document.activeElement
    if (!portal) return
    const ancora = marcadorRef.current?.parentElement
    if (!ancora) return
    let quadro = null
    const medir = () => {
      quadro = null
      const medida = ancora.getBoundingClientRect()
      const dialogo = ancora.closest('dialog[open]')
      const referencia = dialogo?.getBoundingClientRect()
      const escalaX = dialogo ? referencia.width / dialogo.offsetWidth : 1
      const escalaY = dialogo ? referencia.height / dialogo.offsetHeight : 1
      const proximo = {
        left: dialogo ? (medida.left - referencia.left) / escalaX + dialogo.scrollLeft - dialogo.clientLeft : medida.left,
        top: dialogo ? (medida.top - referencia.top) / escalaY + dialogo.scrollTop - dialogo.clientTop : medida.top,
        width: medida.width / escalaX, height: medida.height / escalaY,
        destino: dialogo ?? document.body, emDialogo: !!dialogo,
        larguraLimite: dialogo?.clientWidth ?? window.visualViewport?.width ?? window.innerWidth,
        alturaLimite: dialogo?.clientHeight ?? window.visualViewport?.height ?? window.innerHeight,
        inicioX: dialogo ? 0 : window.visualViewport?.offsetLeft ?? 0,
        inicioY: dialogo ? 0 : window.visualViewport?.offsetTop ?? 0,
      }
      setRetangulo((atual) => atual && Object.keys(proximo).every((chave) => atual[chave] === proximo[chave]) ? atual : proximo)
    }
    const agendar = (evento) => {
      if (evento?.type === 'scroll' && evento.target?.nodeType && caixaRef.current?.contains(evento.target)) return
      if (quadro === null) quadro = window.requestAnimationFrame(medir)
    }
    const viewport = window.visualViewport
    medir()
    window.addEventListener('scroll', agendar, true)
    window.addEventListener('resize', agendar)
    viewport?.addEventListener('scroll', agendar)
    viewport?.addEventListener('resize', agendar)
    return () => {
      window.removeEventListener('scroll', agendar, true)
      window.removeEventListener('resize', agendar)
      viewport?.removeEventListener('scroll', agendar)
      viewport?.removeEventListener('resize', agendar)
      if (quadro !== null) window.cancelAnimationFrame(quadro)
    }
  }, [portal, remedir])

  useLayoutEffect(() => {
    if (!retangulo || posicao !== 'abaixo') return
    const caixa = caixaRef.current
    // Ao mudar de desktop para celular, devolve ao CSS a folha fixa no rodapé.
    for (const propriedade of ['position', 'width', 'left', 'right', 'top', 'bottom', 'maxHeight', 'transformOrigin']) caixa.style[propriedade] = ''
    const estilo = getComputedStyle(caixa)
    if (!retangulo.emDialogo && estilo.position === 'fixed') return
    const margem = parseFloat(estilo.getPropertyValue('--e-4'))
    const espaco = parseFloat(estilo.getPropertyValue('--e-2'))
    const { larguraLimite, alturaLimite, inicioX, inicioY } = retangulo
    const largura = Math.max(1, Math.min(larguraPedida, larguraLimite - 2 * margem))
    // O menu cresce a partir da borda do gatilho que fica do lado de dentro da tela.
    const encosto = aEsquerda ? retangulo.left : retangulo.left + retangulo.width - largura
    const esquerda = Math.max(inicioX + margem, Math.min(encosto, inicioX + larguraLimite - largura - margem))
    // O limite é o dialog ou a viewport. Menus do rodapé também precisam abrir para cima.
    Object.assign(caixa.style, {
      position: 'absolute', width: `${largura}px`, left: `${esquerda - retangulo.left}px`, right: 'auto',
      maxHeight: `${Math.max(1, alturaLimite - 2 * margem)}px`,
    })
    const abaixo = inicioY + alturaLimite - retangulo.top - retangulo.height - espaco - margem
    const acima = retangulo.top - inicioY - espaco - margem
    const inverter = caixa.offsetHeight > abaixo && acima > abaixo
    Object.assign(caixa.style, {
      top: inverter ? 'auto' : `${retangulo.height + espaco}px`,
      bottom: inverter ? `${retangulo.height + espaco}px` : 'auto',
      maxHeight: `${Math.max(1, inverter ? acima : abaixo)}px`,
      transformOrigin: `${inverter ? 'bottom' : 'top'} ${aEsquerda ? 'left' : 'right'}`,
    })
  }, [retangulo, posicao, aEsquerda, larguraPedida])

  // Sugestão presa ao campo de texto (atalho "/" do composer) não pode
  // roubar o foco: ela está digitando, e o Popover de clique de sempre foca
  // o primeiro item. `semAutoFoco` é opt-in: quem já chama Popover sem essa
  // prop continua exatamente igual.
  useEffect(() => {
    if (semAutoFoco || saindo) return
    const itens = itensHabilitados(caixaRef.current)
    if (papel === 'menu') itens.forEach((item) => { item.tabIndex = -1 })
    const destino = papel === 'menu' ? itens[0] : caixaRef.current?.querySelector('button, input, select, textarea')
    destino?.focus()
  }, [semAutoFoco, saindo, retangulo?.destino, papel])

  useEffect(() => {
    if (saindo) return undefined
    const aoClicarFora = (evento) => {
      // O próprio gatilho alterna aberto/fechado no click, depois deste pointerdown. É o botão que tinha o foco; o Safari não dá foco
      // ao botão tocado, e lá é o botão expandido ao lado da camada.
      const botao = evento.target.closest?.('button')
      if (botao && (botao === origemRef.current
        || (botao.getAttribute('aria-expanded') === 'true' && (marcadorRef.current ?? caixaRef.current)?.parentElement?.contains(botao)))) return
      if (janelaPorCima(caixaRef.current)) return
      if (tambemDentro && (camadas.at(-1) !== caixaRef || evento.target.closest?.(tambemDentro))) return
      if (!caixaRef.current?.contains(evento.target)) aoFechar()
    }
    document.addEventListener('pointerdown', aoClicarFora)
    return () => document.removeEventListener('pointerdown', aoClicarFora)
  }, [aoFechar, saindo, tambemDentro])

  const corpo = (
    // oxlint-disable-next-line jsx-a11y/no-static-element-interactions -- Papel explícito varia entre menu de ações e grupo com busca/listbox.
    <div
      className={`${css.popover} ${posicao === 'abaixo' ? css.abaixo : ''} ${aEsquerda ? css.alinharEsquerda : ''} ${folha ? css.folha : ''} ${saindo ? css.saindo : ''}`}
      inert={saindo || undefined}
      aria-hidden={saindo || undefined}
      role={papel === 'group' ? 'group' : papel === 'dialog' ? 'dialog' : 'menu'}
      tabIndex={-1}
      aria-label={rotulo}
      ref={caixaRef}
      onClickCapture={(evento) => {
        // A ação pode desmontar o menu e abrir um Modal no mesmo clique.
        // Devolve o foco antes disso, para a nova janela guardar o acionador.
        if (evento.target.closest(SELETOR_ITENS) && origemRef.current?.isConnected) origemRef.current.focus()
      }}
      onBlur={(evento) => {
        // #3300: no popover de diálogo, o Tab que sai dele fecha (o menu já fechava). Clique dentro sem foco
        // (`relatedTarget` nulo) não fecha.
        if (papel === 'dialog' && evento.relatedTarget && !evento.currentTarget.contains(evento.relatedTarget)
          && evento.relatedTarget !== origemRef.current) aoFechar()
      }}
      onKeyDown={(evento) => {
        // #3317 (F20): o Tab que passa do último controle (ou o Shift+Tab do primeiro) sai do popover de diálogo. O
        // `onBlur` acima não pega esse caso: o popover mora no fim do body e o foco sai para o navegador
        // (`relatedTarget` nulo). O foco volta ao gatilho, e o Tab segue dali sem preventDefault.
        if (papel === 'dialog' && evento.key === 'Tab' && !evento.altKey && !evento.ctrlKey && !evento.metaKey) {
          const focaveis = [...caixaRef.current.querySelectorAll(SELETOR_FOCAVEIS)].filter((no) => no.getClientRects().length > 0)
          const borda = evento.shiftKey ? focaveis[0] : focaveis.at(-1)
          if (focaveis.length > 0 && document.activeElement !== borda) return
          if (aoFechar() === false) return
          if (origemRef.current?.isConnected) origemRef.current.focus()
          if (evento.shiftKey) evento.preventDefault()
          return
        }
        if (papel !== 'menu' || evento.altKey || evento.ctrlKey || evento.metaKey
          || !evento.target.closest(SELETOR_ITENS)) return
        if (evento.key === 'Tab') {
          origemRef.current?.focus()
          aoFechar()
          return
        }
        if (!['ArrowDown', 'ArrowUp', 'Home', 'End'].includes(evento.key)
          || !evento.target.matches(SELETOR_ITENS)) return
        const itens = itensHabilitados(caixaRef.current)
        const atual = itens.indexOf(document.activeElement)
        const proximo = evento.key === 'Home' ? 0 : evento.key === 'End' ? itens.length - 1
          : (atual + (evento.key === 'ArrowDown' ? 1 : -1) + itens.length) % itens.length
        evento.preventDefault()
        itens[proximo]?.focus()
      }}
    >
      {children ?? grupos.map((grupo) => {
        const linhas = grupo.itens.map((item) => item.informativo ? (
          <div className={`${css.item} ${css.informativo}`} key={item.chave}>
            <strong>{item.titulo}</strong>
            <span>{item.detalhe}</span>
          </div>
        ) : (
          <button
            type="button"
            role={item.marcado === undefined ? 'menuitem' : 'menuitemradio'}
            aria-checked={item.marcado === undefined ? undefined : item.marcado}
            tabIndex={-1}
            className={`${css.item} ${item.marcado ? css.ativo : ''}`}
            key={item.chave}
            onClick={() => aoEscolher(item)}
          >
            <strong>{item.titulo}</strong>
            {item.detalhe && <span>{item.detalhe}</span>}
            {item.marcado && <Icone nome="check" tamanho={16} className={css.marca} />}
          </button>
        ))
        return (
          <div className={css.grupo} key={grupo.titulo}>
            <p className={grupo.tituloOculto ? 'sr' : css.titulo}>{grupo.titulo}</p>
            {DISPOSICAO[grupo.disposicao] ? <div className={DISPOSICAO[grupo.disposicao]}>{linhas}</div> : linhas}
          </div>
        )
      })}
    </div>
  )

  if (!portal) return corpo

  return (
    <>
      <span ref={marcadorRef} style={{ display: 'none' }} />
      {retangulo && createPortal(
        <div style={{
          position: retangulo.emDialogo ? 'absolute' : 'fixed',
          left: retangulo.left,
          width: retangulo.width,
          top: retangulo.top,
          height: retangulo.height,
          zIndex: frente,
          pointerEvents: 'none',
        }}
        onFocusCapture={() => setFrente(proximaFrentePainel())}
        onPointerDownCapture={() => setFrente(proximaFrentePainel())}>
          {corpo}
        </div>,
        retangulo.destino,
      )}
    </>
  )
}
