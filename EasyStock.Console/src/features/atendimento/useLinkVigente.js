import { useEffect, useRef, useState } from 'react'

// #3509: consulta o link vigente ao abrir o modal. A resposta só vale para a consulta que a pediu: trocar de
// conversa (ou a janela abrir ou fechar) cancela a anterior, e o que chegar atrasado é descartado. Sem a ação
// (modo demonstração) não há consulta.
export function useLinkVigente(conversaId, consultar, podeEnviar) {
  const [tentativa, setTentativa] = useState(0)
  const [resposta, setResposta] = useState(null)
  const consultarRef = useRef(consultar)
  const chave = `${conversaId}|${podeEnviar}|${tentativa}`
  const disponivel = Boolean(consultar)

  useEffect(() => { consultarRef.current = consultar })
  useEffect(() => {
    if (!disponivel) return undefined
    const controle = new AbortController()
    const guardar = (dados) => { if (!controle.signal.aborted) setResposta({ chave, ...dados }) }
    Promise.resolve()
      .then(() => consultarRef.current(conversaId, controle.signal))
      .then((dados) => guardar({ estado: 'pronta', dados }))
      .catch((erro) => guardar({ estado: 'erro', erro: erro.message }))
    return () => controle.abort()
  }, [chave, conversaId, disponivel])

  if (!disponivel) return undefined
  return {
    ...(resposta?.chave === chave ? resposta : { estado: 'consultando' }),
    tentarDeNovo: () => setTentativa((n) => n + 1),
  }
}
