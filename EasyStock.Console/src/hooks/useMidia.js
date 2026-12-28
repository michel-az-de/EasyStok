import { useEffect, useState } from 'react'

// Diz se a consulta de mídia vale agora e acompanha a mudança. `semMidia` é a resposta de quem não tem `matchMedia`
// (prova em Node). Medida que só muda o desenho fica no CSS; isto é para o que muda o que a tela monta.
export function useMidia(consulta, semMidia = false) {
  const [vale, definir] = useState(() => globalThis.matchMedia?.(consulta).matches ?? semMidia)
  useEffect(() => {
    const midia = globalThis.matchMedia?.(consulta)
    if (!midia) return undefined
    const mudar = () => definir(midia.matches)
    midia.addEventListener('change', mudar)
    return () => midia.removeEventListener('change', mudar)
  }, [consulta])
  return vale
}
