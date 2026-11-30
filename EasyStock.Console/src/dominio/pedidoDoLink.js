// #3539: o aviso à equipe leva `#/cozinha/pedido/{id}` (`PrazosOptions.LinkPedidoNaCozinha`, na API). Regras puras
// do link: ler o id, saber se o pedido está no quadro e o que dizer quando não está ou não abre.
import { COLUNAS_KDS, colunaDoStatusKds } from './kds'
import { quandoEntregar } from './pedidosCadastro'

const LINK = /^#\/cozinha\/pedido\/([^/?]+)\/?$/
export const idDoPedidoNoLink = (hash) => LINK.exec(hash)?.[1].toLowerCase() ?? null

// No quadro é estar na leitura da fila E numa das colunas: a fila também traz quem espera aprovação, sem coluna.
export const estaNaFila = (pedidos, id) => pedidos.some((p) => p.id === id
  && COLUNAS_KDS.some((coluna) => coluna.status === colunaDoStatusKds(p.status)))

const FORA_PELA_SITUACAO = {
  rascunho: 'A cliente ainda não terminou este pedido, por isso ele não está na fila da cozinha.',
  aguardando_pagamento: 'Este pedido aguarda pagamento e entra na fila da cozinha depois de pago.',
  aguardando_aprovacao_baba: 'Este pedido aguarda aprovação em Entregas e entra na fila da cozinha depois de aprovado.',
  entregue: 'Este pedido já foi entregue e saiu da fila da cozinha.',
  cancelado: 'Este pedido foi cancelado e não está na fila da cozinha.',
}

// Sem motivo pela situação, é o dia: a fila mostra Hoje ou Amanhã.
export function motivoForaDaFila(pedido, { amanha = false, agoraMs = Date.now() } = {}) {
  const entrega = pedido.agendadoParaEm ? `Entrega: ${quandoEntregar(pedido, agoraMs)}.` : 'Confira a data da entrega.'
  return FORA_PELA_SITUACAO[pedido.status] ?? `Este pedido não está na fila de ${amanha ? 'amanhã' : 'hoje'}. ${entrega}`
}

export function falhaDoPedidoDoLink(erro) {
  if (erro?.status === 400 || erro?.status === 404) {
    return { titulo: 'Pedido não encontrado', texto: 'Não encontramos este pedido nesta empresa. Confira se o link veio inteiro e se você entrou na empresa certa.' }
  }
  if (erro?.status === 403) {
    return { titulo: 'Seu perfil não abre este pedido', texto: 'Se você precisa ver este pedido, peça à dona para mudar o seu perfil.' }
  }
  return { titulo: 'Não foi possível abrir o pedido', texto: erro?.message || 'Tente novamente.', repetir: true }
}
