// #3789: o pedido da viagem foi cancelado e a corrida na Lalamove segue ativa e cobrando. Função pura: o que a tela diz.
const TODOS_COM_JANELA = 'O pedido foi cancelado e a corrida segue ativa. O sistema tenta cancelar de novo a cada 2 minutos.'
const TODOS_SEM_JANELA = 'O pedido foi cancelado e a Lalamove não cancela mais por aqui. Fale com o motorista ou com o suporte da Lalamove.'
const SEM_CONFIRMACAO = 'O pedido foi cancelado. Se a corrida estiver no painel da Lalamove, cancele por lá.'
const PARTE = 'Um pedido desta viagem foi cancelado. Avise o motorista para pular essa parada.'

/**
 * `paradas` desconhecido conta como viagem com mais pedidos: só avisa, sem prometer o cancelamento. Corrida que a Lalamove
 * ainda não confirmou não tem motorista: só avisa quando o cartão já manda conferir no painel (`conferirNoProvedor`).
 */
export function avisoDaCorridaDePedidoCancelado({ ativa, status, conferirNoProvedor, pedidosCancelados, paradas, podeCancelar }) {
  if (!ativa || !(pedidosCancelados > 0)) return null
  const todos = paradas > 0 && pedidosCancelados >= paradas
  if (status === 'Solicitando') return conferirNoProvedor && todos ? SEM_CONFIRMACAO : null
  if (!todos) return PARTE
  return podeCancelar ? TODOS_COM_JANELA : TODOS_SEM_JANELA
}
