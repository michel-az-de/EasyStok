import { useSyncExternalStore } from 'react'

// #4173: quantos pagamentos entraram em cada pedido por esta tela: janela Pagamento, barra ou detalhe do pedido. Fica no módulo porque sair da
// conversa e voltar, ou fechar e abrir a gaveta da Ficha, refaz as duas com o envio ainda no ar.
const porPedido = new Map()
const ouvintes = new Set()
const ouvir = (ouvinte) => {
  ouvintes.add(ouvinte)
  return () => { ouvintes.delete(ouvinte) }
}

export function contarPagamento(pedidoId) {
  porPedido.set(pedidoId, (porPedido.get(pedidoId) ?? 0) + 1)
  ouvintes.forEach((ouvinte) => ouvinte())
}

export function usePagamentosQueEntraram(pedidoId) {
  const quantos = () => porPedido.get(pedidoId) ?? 0
  return useSyncExternalStore(ouvir, quantos, quantos)
}
