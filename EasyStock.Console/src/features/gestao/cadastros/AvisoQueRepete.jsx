import { useEffect, useImperativeHandle, useRef, useState } from 'react'
import { Botao } from '../../../componentes/Botao'
import css from './cadastros.module.css'

// #4168: sem este mínimo, repetir e falhar de novo em 20 ms não dava sinal nenhum. Conta do quadro em que o sinal aparece: do
// toque, o aparelho lento passaria dele ainda desenhando.
const MS_TENTANDO = 600
const minimoNaTela = () => new Promise((pronto) => requestAnimationFrame(() => setTimeout(pronto, MS_TENTANDO)))

export function AvisoQueRepete({ texto, aoRepetir, ocupado = false, focoDepois, ref }) {
  const faixa = useRef(null)
  const [esperando, esperar] = useState(false)
  const [congelada, congelar] = useState(null)
  const tentando = esperando || ocupado
  useImperativeHandle(ref, () => faixa.current)
  // #4168: ao sair, o foco que estava na faixa não fica solto. Janela fechada: quem devolve o foco é o `Modal`.
  useEffect(() => {
    const elemento = faixa.current
    const janela = elemento.closest('dialog')
    return () => {
      if (elemento.isConnected || document.activeElement !== document.body || !janela?.isConnected) return
      const destino = focoDepois?.current ?? janela.querySelector('[data-titulo-do-dialogo]')
      destino?.focus({ preventScroll: true })
    }
  }, [focoDepois])

  async function repetir() {
    faixa.current.focus()
    congelar(texto)
    esperar(true)
    try { await Promise.all([aoRepetir(), minimoNaTela()]) } finally { esperar(false) }
  }

  return <div ref={faixa} tabIndex={-1} className={`${css.erro} ${css.avisoDoEditor} ${css.erroComBotao}`} role="alert">
    <p>{tentando ? congelada ?? texto : texto}</p>
    {(aoRepetir || tentando) && <Botao ocupado={tentando} disabled={tentando} onClick={repetir}>{tentando ? 'Tentando…' : 'Tentar de novo'}</Botao>}
  </div>
}
