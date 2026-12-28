import { useEffect, useState } from 'react'
import { listarPedidosDoCliente, obterPedido } from './pedidosCadastro'
import { pedidoValido } from '../dominio/pratosParaOferecer'

// O último pedido que valeu (não cancelado) com os itens: 1 leitura da lista (já feita pela aba Pedidos) e 1 do detalhe.
// Sem permissão ou com falha, o pedido fica `null`: o favorito do dossiê segue sendo a sugestão.
// #4124: a falha vai junto, para a tela não dizer que não há sugestão quando a leitura não veio.
export function useUltimoPedidoDoCliente(clienteId, contexto, habilitado) {
  const chave = `${clienteId}:${contexto.empresaId}:${contexto.identidade}`
  const [estado, definir] = useState({ chave: null, pedido: null, falha: null })
  const [revisao, reler] = useState(0)
  useEffect(() => {
    if (!habilitado || !clienteId) return undefined
    const controle = new AbortController()
    listarPedidosDoCliente(clienteId, contexto, controle.signal)
      .then((itens) => { const alvo = itens.find(pedidoValido); return alvo ? obterPedido(alvo.id, contexto, controle.signal) : null })
      .then((pedido) => { if (!controle.signal.aborted) definir({ chave, pedido }) })
      .catch((falha) => { if (!controle.signal.aborted) definir({ chave, pedido: null, falha }) })
    return () => controle.abort()
  }, [chave, clienteId, habilitado, revisao]) // eslint-disable-line react-hooks/exhaustive-deps
  const atual = estado.chave === chave
  return { pedido: atual ? estado.pedido : null, falha: atual ? estado.falha : null, recarregar: () => reler((r) => r + 1) }
}
