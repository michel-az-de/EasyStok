import { useEffect, useState } from 'react'
import { chaveDoVisto, maisNovoEntre, novosDesde } from '../dominio/vistoDosAvisos'

// Sem armazenamento (janela privada), vale só nesta visita.
const ler = (chave) => { try { return chave ? window.localStorage.getItem(chave) : null } catch { return null } }
const gravar = (chave, valor) => { try { if (chave) window.localStorage.setItem(chave, valor) } catch { /* segue em memória */ } }

// #4069: os avisos criados depois da última abertura. Com o painel aberto, o que aparece já conta como visto; no primeiro
// acesso do aparelho, os que já existiam também (senão o sino nasceria cheio de aviso velho).
export function useVistoDosAvisos(sessao, { total, recentes }, aberto) {
  const chave = chaveDoVisto(sessao)
  const [vistoAte, setVistoAte] = useState(() => ler(chave))
  const carregado = total !== null
  useEffect(() => {
    if (!carregado || (vistoAte !== null && !aberto)) return
    const mais = maisNovoEntre(recentes, vistoAte ?? '')
    if (mais === vistoAte) return
    gravar(chave, mais)
    setVistoAte(mais)
  }, [carregado, aberto, recentes, vistoAte, chave])
  return { novos: novosDesde(recentes, vistoAte), vistoAte }
}
