import { useRef, useState } from 'react'
import { adicionarTagCliente, removerTagCliente } from '../infra/api/tagsClienteApi'
import { TAG_RECOMPRA_CONVIDADA } from '../dominio/recompra'

// #2946: abrir o convite grava a tag que tira o cliente da lista por 30 dias. O sistema não sabe se a mensagem
// saiu, então o aviso diz "convite aberto", e o "Desfazer" devolve a pessoa à lista. 409 é a tag de um convite
// anterior: a data dela é que conta o prazo, então a tag é trocada por uma nova em vez de aceita como está.
export function useConviteDeRecompra({ aoMudar }) {
  const [convite, definir] = useState(null)
  const [erro, falhar] = useState(null)
  const [falha, guardarFalha] = useState(null)
  const emCurso = useRef(new Set())
  async function convidar(clienteId, nome) {
    // Dois cliques seguidos não disputam o mesmo cliente: o segundo cairia no 409 e trocaria a tag no meio do primeiro.
    if (emCurso.current.has(clienteId)) return
    emCurso.current.add(clienteId)
    falhar(null)
    try {
      try { await adicionarTagCliente(clienteId, TAG_RECOMPRA_CONVIDADA) } catch (e) {
        if (e?.status !== 409) throw e
        await removerTagCliente(clienteId, TAG_RECOMPRA_CONVIDADA)
        await adicionarTagCliente(clienteId, TAG_RECOMPRA_CONVIDADA)
      }
    } catch (e) { guardarFalha(e); falhar(`O convite de ${nome} não foi registrado.`); return } finally { emCurso.current.delete(clienteId) }
    definir({ clienteId, nome }); aoMudar()
  }
  async function desfazer() {
    if (!convite) return
    falhar(null)
    try { await removerTagCliente(convite.clienteId, TAG_RECOMPRA_CONVIDADA) } catch (e) {
      if (e?.status !== 404) { guardarFalha(e); falhar(`O convite de ${convite.nome} não foi desfeito.`); return }
    }
    definir(null); aoMudar()
  }
  return { convite, erro, falha, convidar, desfazer, limparErro: () => falhar(null), limpar: () => { definir(null); falhar(null) } }
}
