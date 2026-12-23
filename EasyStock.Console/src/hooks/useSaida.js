import { useEffect, useState } from 'react'

// #4003: saída animada de camada. O dono troca `aberto && <X>` por `montado && <X saindo={saindo}>`:
// `montado` segue true por SAIDA_MS depois de `aberto` virar false, para a cópia que sai rodar `sumir`.
// Sem movimento (prefers-reduced-motion) não há espera. Reabrir no meio cancela a saída.
export const SAIDA_MS = 150

const semMovimento = () => globalThis.matchMedia?.('(prefers-reduced-motion: reduce)').matches ?? false

export function useSaida(aberto) {
  const [vivo, setVivo] = useState(aberto)
  if (aberto && !vivo) setVivo(true)
  useEffect(() => {
    if (aberto) return undefined
    const relogio = setTimeout(() => setVivo(false), SAIDA_MS)
    return () => clearTimeout(relogio)
  }, [aberto])
  const saindo = !aberto && vivo && !semMovimento()
  return { montado: aberto || saindo, saindo }
}
