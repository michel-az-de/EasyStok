import { useEffect, useState } from 'react'
import { listarPedidosDoCliente, obterPedido } from './pedidosCadastro'
import { pedidoValido } from '../dominio/pratosParaOferecer'

// O último pedido que valeu (não cancelado) com os itens: 1 leitura da lista (já feita pela aba Pedidos) e 1 do detalhe.
// Sem permissão ou com falha, fica `null`: o favorito do dossiê segue sendo a sugestão.
export function useUltimoPedidoDoCliente(clienteId, contexto, habilitado) {
  const chave = `${clienteId}:${contexto.empresaId}:${contexto.identidade}`
  const [estado, definir] = useState({ chave: null, pedido: null })
  useEffect(() => {
    if (!habilitado || !clienteId) return undefined
    const controle = new AbortController()
    listarPedidosDoCliente(clienteId, contexto, controle.signal)
      .then((itens) => { const alvo = itens.find(pedidoValido); return alvo ? obterPedido(alvo.id, contexto, controle.signal) : null })
      .then((pedido) => { if (!controle.signal.aborted) definir({ chave, pedido }) })
      .catch(() => { if (!controle.signal.aborted) definir({ chave, pedido: null }) })
    return () => controle.abort()
  }, [chave, clienteId, habilitado]) // eslint-disable-line react-hooks/exhaustive-deps
  return estado.chave === chave ? estado.pedido : null
}
