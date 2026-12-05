import { useEffect, useRef, useState } from 'react'
import { ESTADO_DA_JANELA } from '../../../aplicacao/historicoDaJanela'
import { VISTA_INICIAL } from '../../../dominio/analiseDeReceitas'

// #3556: busca, filtro, ordem e rolagem da lista ficam na entrada do histórico de Receitas. Voltar traz de volta;
// entrar de novo pelo menu cria outra entrada, que começa limpa. Com a janela aberta, a entrada do topo é a dela.
const ROTA = '#/m/producao/receitas'
const guardada = () => globalThis.history?.state?.vistaDasReceitas ?? null

function quemRola(no) {
  for (let pai = no; pai && pai !== document.body; pai = pai.parentElement) {
    if (/auto|scroll/.test(getComputedStyle(pai).overflowY) && pai.scrollHeight > pai.clientHeight) return pai
  }
  return document.scrollingElement
}

export function useVistaDasReceitas({ pronta, comJanela }) {
  const [inicial] = useState(guardada)
  const [vista, setVista] = useState(() => ({ ...VISTA_INICIAL, ...inicial?.vista }))
  const raiz = useRef(null)
  const rolagem = useRef(inicial?.rolagem ?? 0)
  const restaurada = useRef(false)
  const guardar = useRef(null)

  useEffect(() => {
    guardar.current = () => {
      const historico = globalThis.history
      if (!historico || comJanela || historico.state?.[ESTADO_DA_JANELA] || !globalThis.location.hash.startsWith(ROTA)) return
      historico.replaceState({ ...historico.state, vistaDasReceitas: { vista, rolagem: rolagem.current } }, '')
    }
    guardar.current()
  }, [vista, comJanela])

  // A rolagem só volta depois de a lista carregar, no elemento que de fato rola.
  useEffect(() => {
    const lista = raiz.current
    if (!pronta || !lista) return undefined
    if (!restaurada.current) {
      restaurada.current = true
      if (rolagem.current > 0) quemRola(lista).scrollTop = rolagem.current
    }
    let espera = null
    const aoRolar = ({ target }) => {
      const alvo = target === document ? document.scrollingElement : target
      if (!lista.isConnected || !alvo.contains(lista)) return
      rolagem.current = alvo.scrollTop
      clearTimeout(espera)
      espera = setTimeout(() => guardar.current?.(), 150)
    }
    document.addEventListener('scroll', aoRolar, true)
    return () => { clearTimeout(espera); document.removeEventListener('scroll', aoRolar, true) }
  }, [pronta])

  return [vista, setVista, raiz]
}
