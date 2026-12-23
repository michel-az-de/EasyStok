import { useCallback, useEffect, useRef, useState } from 'react'
import * as api from '../infra/api/vitrineConfigApi'

// Desconto no primeiro pedido pelo site (#3545, policy Admin). `config` é `null` enquanto carrega e
// `{ percentual, ate }` depois (percentual nulo = desligado). `indisponivel` é verdadeiro quando a leitura
// volta 403 (sem permissão de Admin) ou 404 (loja sem vitrine): a tela não desenha a seção. `salvar` devolve
// se a API aceitou. `recarregar` tenta a leitura de novo depois de um erro (#3553).
export function useDescontoPrimeiroPedidoApi() {
  const [config, setConfig] = useState(null)
  const [erro, setErro] = useState(null)
  const [enviando, setEnviando] = useState(false)
  const [indisponivel, setIndisponivel] = useState(false)
  const enviandoRef = useRef(false)
  const [recarregando, setRecarregando] = useState(false)
  const recarregandoRef = useRef(false)

  const carregar = useCallback(() => api.obterDescontoPrimeiroPedido()
    .then((c) => { setConfig(c); setErro(null) })
    .catch((e) => {
      if (e.status === 403 || e.status === 404) setIndisponivel(true)
      else setErro(`O desconto não carregou: ${e.message}`)
    }), [])

  useEffect(() => { carregar() }, [carregar])

  // Tentar de novo (#3553): uma leitura por vez; o alerta some enquanto a nova tentativa corre, para o
  // segundo 500 ser visível como uma tentativa que aconteceu.
  const recarregar = async () => {
    if (recarregandoRef.current) return
    recarregandoRef.current = true
    setRecarregando(true)
    setErro(null)
    try { await carregar() } finally {
      recarregandoRef.current = false
      setRecarregando(false)
    }
  }

  const salvar = async (corpo) => {
    if (enviandoRef.current) return false
    enviandoRef.current = true
    setEnviando(true)
    try {
      setConfig(await api.gravarDescontoPrimeiroPedido(corpo))
      setErro(null)
      return true
    } catch (e) {
      setErro(`O desconto não foi gravado: ${e.message}`)
      return false
    } finally {
      enviandoRef.current = false
      setEnviando(false)
    }
  }

  return { config, erro, enviando, indisponivel, salvar, recarregar, recarregando }
}
