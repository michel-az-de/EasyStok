import { useCallback, useEffect, useRef, useState } from 'react'
import {
  deveRolarAoFicarVisivel, deveRolarParaOFim, novasForaDaVista, pertoDoFim, retratoDoFio,
} from '../../dominio/rolagemDoFio'

// Quem rola é a área em volta do fio (PainelAtendimento), não a thread: sobe até achar.
function areaRolavel(no) {
  for (let el = no?.parentElement; el; el = el.parentElement) {
    if (/auto|scroll/.test(getComputedStyle(el).overflowY)) return el
  }
  return null
}

const semMovimento = () => globalThis.matchMedia?.('(prefers-reduced-motion: reduce)').matches === true

// #1587: o fio só vai sozinho para o fim ao trocar de conversa, quando a mensagem nova é da casa
// ou quando quem lê já estava no fim (`dominio/rolagemDoFio.js`). "Estava no fim" é medido a cada
// rolagem, antes de a mensagem nova aumentar o fio; depois dela a conta já sairia errada.
//
// #2232 (A5): no celular o painel fica `hidden` até a aba "Conversa" abrir, e painel escondido não rola:
// a conversa aparecia no topo. Ao ficar visível, o fio vai para a última mensagem. E fala nova que chega
// com quem lê mais acima devolve `novas`, que a Thread mostra como botão "Novas mensagens".
export function useRolagemDoFio(fimRef, {
  mensagens, chaveRolagem, totalDeNotas, visivel = true,
}) {
  const noFim = useRef(true)
  const anterior = useRef(null)
  const eraVisivel = useRef(visivel)
  const [novas, setNovas] = useState(0)
  // Espelho de `novas`: zerar quando já é zero não chama o `setNovas`. Mesmo sem mudar o valor, o React pode
  // renderizar a Thread mais uma vez antes de descartar a atualização, e a pausa da digitação (#1577) custaria 2 renders.
  const novasRef = useRef(0)
  const zerarNovas = useCallback(() => {
    if (novasRef.current === 0) return
    novasRef.current = 0
    setNovas(0)
  }, [])

  // #4003: a rolagem suave do botão "Novas mensagens" leva alguns quadros. Até chegar, o fio já conta como no fim: a
  // mensagem que entra no caminho rola junto em vez de trazer o botão de volta com "(1)". Qualquer gesto de quem lê solta.
  const indoAoFim = useRef(false)

  useEffect(() => {
    const area = areaRolavel(fimRef.current)
    if (!area) return undefined
    const medir = () => {
      const perto = pertoDoFim({ alturaTotal: area.scrollHeight, topo: area.scrollTop, alturaVisivel: area.clientHeight })
      if (perto) indoAoFim.current = false
      noFim.current = perto || indoAoFim.current
      if (noFim.current) zerarNovas()
    }
    const soltar = () => { indoAoFim.current = false }
    const gestos = ['wheel', 'touchstart', 'pointerdown', 'keydown']
    area.addEventListener('scroll', medir, { passive: true })
    for (const gesto of gestos) area.addEventListener(gesto, soltar, { passive: true })
    // #4219: a faixa de aviso que chega encolhe a área sem rolar nada, e a última mensagem ficava embaixo. Quem estava no fim continua nele.
    const tamanho = new ResizeObserver(() => { if (noFim.current) fimRef.current?.scrollIntoView({ block: 'end' }) })
    tamanho.observe(area)
    return () => {
      tamanho.disconnect()
      area.removeEventListener('scroll', medir)
      for (const gesto of gestos) area.removeEventListener(gesto, soltar)
    }
  }, [fimRef, zerarNovas])

  // #2185 (F31): no celular o painel da conversa fica `display:none` nas outras abas. A mensagem que chega
  // com ele escondido rola sem layout nenhum; ao voltar, quem estava no fim volta para o fim.
  useEffect(() => {
    if (visivel && noFim.current) fimRef.current?.scrollIntoView({ block: 'end' })
  }, [fimRef, visivel])

  const { total, ultimaId, ultimaDaCasa } = retratoDoFio(chaveRolagem, mensagens)
  useEffect(() => {
    const depois = { conversaId: chaveRolagem, total, ultimaId, ultimaDaCasa }
    if (deveRolarParaOFim(anterior.current, depois, noFim.current)) {
      fimRef.current?.scrollIntoView({ block: 'end' })
      noFim.current = true
      zerarNovas()
    } else if (visivel) {
      const fora = novasForaDaVista(anterior.current, depois, false)
      if (fora > 0) {
        novasRef.current += fora
        setNovas(novasRef.current)
      }
    }
    anterior.current = depois
  }, [fimRef, zerarNovas, chaveRolagem, total, ultimaId, ultimaDaCasa, totalDeNotas, visivel])

  useEffect(() => {
    if (deveRolarAoFicarVisivel(eraVisivel.current, visivel)) {
      fimRef.current?.scrollIntoView({ block: 'end' })
      noFim.current = true
      zerarNovas()
    }
    eraVisivel.current = visivel
  }, [fimRef, zerarNovas, visivel])

  const irParaNovas = useCallback(() => {
    fimRef.current?.scrollIntoView({ block: 'end', behavior: semMovimento() ? 'auto' : 'smooth' })
    indoAoFim.current = !semMovimento()
    noFim.current = true
    zerarNovas()
  }, [fimRef, zerarNovas])

  return { novas, irParaNovas }
}
