import { moeda } from './formato.js'

// #4071: o pedido dito numa frase, com o que falta. `itens` já vêm com o nome de cada prato.
const NA_FRASE = 3
export function fraseDoPedido({ pedido, total = 0, saldo = 0, entrega = false, emMontagem = false, sinal = 0 }) {
  const itens = pedido.itens ?? []
  const nomes = itens.slice(0, NA_FRASE).map((i) => `${i.qtd} ${i.nome ?? 'item'}`)
  if (itens.length > NA_FRASE) nomes.push(`mais ${itens.length - NA_FRASE}`)
  if (entrega) nomes.push('entrega')
  const lista = nomes.length > 1 ? `${nomes.slice(0, -1).join(', ')} e ${nomes.at(-1)}` : nomes[0] ?? 'Sem itens'
  const falta = saldo >= total ? `Falta ${moeda(saldo)}, nada pago.` : `Falta ${moeda(saldo)} de ${moeda(total)}.`
  // Com sinal a receber, dizer só o total faria cobrar o valor cheio.
  const reserva = sinal > 0 && sinal < saldo ? ` Sinal de ${moeda(sinal)} para reservar.` : ''
  // Em montagem ou sem valor não há o que cobrar nem o que dar por pago.
  const pagamento = pedido.estado === 'cancelado' ? 'Pedido cancelado.'
    : emMontagem || total <= 0 ? ''
      : saldo <= 0 ? 'Tudo pago.' : falta + reserva
  return [`${lista}.`, emMontagem && 'Ainda em montagem.', pagamento].filter(Boolean).join(' ')
}
