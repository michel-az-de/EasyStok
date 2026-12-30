import { useEffect, useRef } from 'react'

// #4136: o lugar de registro que está na frente da pessoa: a janela Pagamento, aberta por cima, ou a barra da Ficha.
let naFrente = null

// Quem registra leva uma pergunta junto, respondida quando o resultado chega: o lugar que enviou continua na frente? Fechar,
// reabrir ou abrir outro por cima com o envio no ar responde que não, e o resultado não conta como visto.
export function useRegistroNaTela(registrar) {
  const lugar = useRef(null)
  useEffect(() => {
    const este = {}
    lugar.current = este
    naFrente = este
    return () => { if (naFrente === este) naFrente = null }
  }, [])
  return (...pagamento) => {
    const este = lugar.current
    naFrente = este
    return registrar(...pagamento, () => naFrente === este)
  }
}
