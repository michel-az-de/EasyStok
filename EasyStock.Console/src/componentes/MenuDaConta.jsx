import { useCallback, useEffect, useId, useLayoutEffect, useRef, useState } from 'react'
import { useEscape } from '../hooks/useEscape'
import { Avatar } from './Avatar'
import { Botao } from './Botao'
import { InterruptorTema } from './InterruptorTema'
import { Tooltip } from './Tooltip'
import { useSaida } from '../hooks/useSaida'
import css from './MenuDaConta.module.css'

// Onde a camada abre, em coordenadas da janela. `fixed` porque o trilho rola (overflow) e
// recortaria uma camada absoluta que sai pela direita dele.
//
// #1872: `fixed` só é relativo à janela se nenhum ancestral tiver `transform`. O `<dialog>` do Modal
// guarda `transform: matrix(1,0,0,1,0,0)` da animação de entrada (fill `both`), vira o bloco de
// contenção e a camada abria 213 px à direita e 100 px acima do avatar no menu do tablet. Como
// popover (`popover="manual"`) a camada vai para a camada de topo do navegador, que sempre mede
// pela janela, durante e depois da animação. Sem popover (navegador antigo) vale o `fixed` de antes.
const COM_POPOVER = typeof HTMLElement !== 'undefined' && 'showPopover' in HTMLElement.prototype

// A mesma largura máxima da `.camada` no CSS.
const LARGURA_DA_CAMADA = 320

// `maxHeight` é o que sobra da tela a partir do avatar, com 8 px de folga: com o celular deitado a conta rola por dentro.
function posicaoDaCamada(gatilho, lado) {
  const r = gatilho.getBoundingClientRect()
  if (lado === 'abaixo') return { top: r.bottom + 8, right: Math.max(8, window.innerWidth - r.right), maxHeight: window.innerHeight - r.bottom - 16 }
  // Sem lugar ao lado (Menu do celular em pé): abre em cima do avatar, até 12 px da borda da tela.
  if (window.innerWidth - r.right < 10 + LARGURA_DA_CAMADA + 12) return { left: r.left, bottom: window.innerHeight - r.top + 8, maxWidth: window.innerWidth - r.left - 12, maxHeight: r.top - 16 }
  const bottom = Math.max(8, window.innerHeight - r.bottom)
  return { left: r.right + 10, bottom, maxHeight: window.innerHeight - bottom - 8 }
}

// #1870: o "Sair" mora num lugar só, atrás do avatar de quem está logado: no pé do trilho do
// Balcão e dos módulos, e no canto do hall, que não tem trilho. Quem é e em qual casa saem
// do rodapé fixo e vêm para cá. `lado` diz para onde a camada abre: à direita do trilho ou
// abaixo do canto do hall. #3004: o Tema e a Ajuda moram aqui, em toda rota, e saíram do pé do Início e
// dos botões soltos; `children` entra antes da Ajuda. Sem `aoSair` (demonstração) não há Sair.
export function MenuDaConta({ nome: nomeDaSessao, detalhe, aoSair, aoAbrirAjuda, rotuloSair = 'Sair', tituloSair, lado = 'direita', children }) {
  const [aberto, setAberto] = useState(false)
  const [posicao, setPosicao] = useState(null)
  const { montado, saindo } = useSaida(aberto)
  const caixaRef = useRef(null)
  const botaoRef = useRef(null)
  const camadaRef = useRef(null)
  const id = useId()
  const fechar = useCallback(() => {
    setAberto(false)
    botaoRef.current?.focus()
  }, [])
  // Esc fecha só a camada: sem o preventDefault o <dialog> do menu do tablet também recebia o cancel.
  const fecharComEsc = useCallback((evento) => { evento.preventDefault(); fechar() }, [fechar])
  useEscape(aberto, fecharComEsc)
  useLayoutEffect(() => {
    if (!aberto || !botaoRef.current) return undefined
    const medir = () => setPosicao(posicaoDaCamada(botaoRef.current, lado))
    medir()
    window.addEventListener('resize', medir)
    // O trilho dos módulos rola: a camada acompanha o avatar.
    document.addEventListener('scroll', medir, true)
    return () => {
      window.removeEventListener('resize', medir)
      document.removeEventListener('scroll', medir, true)
    }
  }, [aberto, lado])
  useLayoutEffect(() => {
    const camada = camadaRef.current
    if (!montado || !camada || !COM_POPOVER || camada.matches(':popover-open')) return
    camada.showPopover()
  }, [montado])
  useEffect(() => {
    if (!aberto) return undefined
    const aoTocarFora = (evento) => { if (!caixaRef.current?.contains(evento.target)) setAberto(false) }
    document.addEventListener('pointerdown', aoTocarFora)
    return () => document.removeEventListener('pointerdown', aoTocarFora)
  }, [aberto])
  // #3004: a conta existe em toda rota, com ou sem sessão nomeada (demonstração): Tema e Ajuda moram aqui.
  const nome = nomeDaSessao || 'Sua conta'
  return (
    <div ref={caixaRef} className={`${css.conta} ${css[lado]}`}>
      <Tooltip texto={`${nome}: conta e sair`}>
        <button ref={botaoRef} type="button" className={css.gatilho} aria-expanded={aberto} aria-controls={id}
          onClick={() => setAberto((atual) => !atual)}>
          <Avatar nome={nome} tamanho="medio" />
          <span className="sr">Conta de {nome}</span>
        </button>
      </Tooltip>
      {montado && (
        <div ref={camadaRef} id={id} className={`${css.camada} ${saindo ? css.saindo : ''}`} role="group" aria-label="Conta"
          inert={saindo || undefined} aria-hidden={saindo || undefined} popover={COM_POPOVER ? 'manual' : undefined}
          style={posicao ?? { visibility: 'hidden' }}>
          <p className={css.quem}>
            <strong>{nome}</strong>
            {detalhe && <small>{detalhe}</small>}
          </p>
          <InterruptorTema />
          {children}
          {aoAbrirAjuda && <Botao variante="texto" icone="ajuda" aria-haspopup="dialog" className={css.ajuda} onClick={() => { fechar(); aoAbrirAjuda() }}>Ajuda</Botao>}
          {aoSair && tituloSair && <p className={css.apoio}>{tituloSair}</p>}
          {aoSair && <Botao icone="log-out" className={css.sair} onClick={aoSair}>{rotuloSair}</Botao>}
        </div>
      )}
    </div>
  )
}
