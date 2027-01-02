import { useEffect, useMemo, useRef, useState } from 'react'
import { conversasDaPessoa } from '../dominio/restricaoDita'
import { listarMensagens } from '../infra/api/conversasApi'
import { mensagemDaApi } from '../infra/api/traducaoConversas'

// #4219: as falas das outras conversas da pessoa e as mais antigas desta, para a faixa não esquecer a alergia já dita. Só
// leitura e só para a faixa: nada volta para a lista nem para o fio, e a memória acaba com a tela.
const POR_LEITURA = 200
const LEITURAS_POR_CONVERSA = 5
const NOVA_TENTATIVA_MS = 60_000

async function falasDaConversa(id, sinal) {
  const falas = []
  let antesDe = null
  for (let i = 0; i < LEITURAS_POR_CONVERSA; i += 1) {
    const lidas = (await listarMensagens(id, { limite: POR_LEITURA, antesDe, sinal })) ?? []
    falas.push(...lidas.map((m) => ({ ...mensagemDaApi(m, id), conversaId: id })))
    if (lidas.length < POR_LEITURA) break
    antesDe = lidas[0].enviadaEm
  }
  return falas
}

export function useFalasAnteriores(conversa, conversas, ativo) {
  const [falas, setFalas] = useState([])
  const lidas = useRef(new Set())
  const daPessoa = ativo ? conversasDaPessoa(conversa, conversas) : []
  // Muda quando outra conversa da pessoa muda; a mensagem nova desta conversa já está na tela.
  const chave = daPessoa.map((c) => (c.id === conversa.id ? c.id : `${c.id} ${c.ultimaEm}`)).join('|')
  useEffect(() => {
    if (!chave) return undefined
    const controle = new AbortController()
    let espera
    // Cada conversa lida já vale e só é lida de novo quando muda; a que falhou, um minuto depois.
    async function ler() {
      let falhou = false
      for (const item of chave.split('|').filter((item) => !lidas.current.has(item))) {
        const [id] = item.split(' ')
        try {
          const novas = await falasDaConversa(id, controle.signal)
          lidas.current.add(item)
          setFalas((atuais) => [...atuais.filter((m) => m.conversaId !== id), ...novas])
        } catch {
          if (controle.signal.aborted) return
          falhou = true
        }
      }
      if (falhou) espera = setTimeout(ler, NOVA_TENTATIVA_MS)
    }
    ler()
    return () => { controle.abort(); clearTimeout(espera) }
  }, [chave])
  // Trocar de conversa ou de cadastro vale na hora: o que é de outra pessoa não passa daqui.
  const ids = daPessoa.map((c) => c.id).join(' ')
  return useMemo(() => falas.filter((m) => ids.split(' ').includes(m.conversaId)), [falas, ids])
}
