import { useCallback, useEffect, useRef, useState } from 'react'
import * as api from '../infra/api/vitrineConfigApi'

// Desconto no primeiro pedido pelo site (#3545, policy Admin). `config` é `null` enquanto carrega e
// `{ percentual, ate }` depois (percentual nulo = desligado). `salvar` devolve se a API aceitou.
export function useDescontoPrimeiroPedidoApi() {
  const [config, setConfig] = useState(null)
  const [erro, setErro] = useState(null)
  const [enviando, setEnviando] = useState(false)
  const enviandoRef = useRef(false)

  const carregar = useCallback(() => api.obterDescontoPrimeiroPedido()
    .then((c) => { setConfig(c); setErro(null) })
    .catch((e) => setErro(`O desconto não carregou: ${e.message}`)), [])

  useEffect(() => { carregar() }, [carregar])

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

  return { config, erro, enviando, salvar }
}
