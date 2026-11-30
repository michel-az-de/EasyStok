import { useEffect, useRef, useState } from 'react'

// #3509: consulta o link vigente ao abrir o modal. A resposta só vale para a consulta que a pediu: trocar de
// conversa (ou a janela abrir ou fechar) cancela a anterior, e o que chegar atrasado é descartado. Sem a ação
// (modo demonstração) não há consulta.
export function useLinkVigente(conversaId, consultar, podeEnviar) {
  const [tentativa, setTentativa] = useState(0)
  const [resposta, setResposta] = useState(null)
  const consultarRef = useRef(consultar)
  const controleRef = useRef(null)
  const chave = `${conversaId}|${podeEnviar}|${tentativa}`
  const disponivel = Boolean(consultar)

  useEffect(() => { consultarRef.current = consultar })
  useEffect(() => {
    if (!disponivel) return undefined
    const controle = new AbortController()
    controleRef.current = controle
    const guardar = (dados) => { if (!controle.signal.aborted) setResposta({ chave, ...dados }) }
    Promise.resolve()
      .then(() => consultarRef.current(conversaId, controle.signal))
      .then((dados) => guardar({ estado: 'pronta', dados }))
      .catch((erro) => guardar({ estado: 'erro', erro: erro.message }))
    return () => controle.abort()
  }, [chave, conversaId, disponivel])

  // Antes de copiar ou reenviar: lê de novo e atualiza a tela. Nulo quando falhou ou quando a conversa ou a
  // janela mudou no meio, e aí nada deve sair.
  async function revalidar() {
    const { signal } = controleRef.current
    let nova
    try {
      nova = { estado: 'pronta', dados: await consultarRef.current(conversaId, signal) }
    } catch (erro) {
      nova = { estado: 'erro', erro: erro.message }
    }
    if (signal.aborted) return null
    setResposta({ chave, ...nova })
    return nova.dados ?? null
  }

  if (!disponivel) return undefined
  return {
    ...(resposta?.chave === chave ? resposta : { estado: 'consultando' }),
    tentarDeNovo: () => setTentativa((n) => n + 1),
    revalidar,
  }
}
