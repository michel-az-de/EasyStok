// #3789: o pedido da viagem foi cancelado e a corrida na Lalamove segue ativa e cobrando. Função pura: o que a tela diz.
const TODOS_COM_JANELA = 'O pedido foi cancelado e a corrida segue ativa. O sistema tenta cancelar de novo a cada 2 minutos.'
const TODOS_SEM_JANELA = 'O pedido foi cancelado e a Lalamove não cancela mais por aqui. Fale com o motorista ou com o suporte da Lalamove.'
const PARTE = 'Um pedido desta viagem foi cancelado. Avise o motorista para pular essa parada.'

/**
 * `paradas` desconhecido conta como viagem com mais pedidos: só avisa, sem prometer o cancelamento. Corrida que a Lalamove
 * ainda não confirmou não tem motorista nem o que cancelar: o cartão já diz que ela está sendo pedida.
 */
export function avisoDaCorridaDePedidoCancelado({ ativa, status, pedidosCancelados, paradas, podeCancelar }) {
  if (!ativa || status === 'Solicitando' || !(pedidosCancelados > 0)) return null
  if (!(paradas > 0) || pedidosCancelados < paradas) return PARTE
  return podeCancelar ? TODOS_COM_JANELA : TODOS_SEM_JANELA
}
