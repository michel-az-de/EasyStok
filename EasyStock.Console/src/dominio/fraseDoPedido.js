import { moeda } from './formato.js'

// #4071: o pedido dito numa frase, com o que falta. `itens` já vêm com o nome de cada prato.
const NA_FRASE = 3
export function fraseDoPedido({ pedido, total = 0, saldo = 0, entrega = false, emMontagem = false }) {
  const itens = pedido.itens ?? []
  const nomes = itens.slice(0, NA_FRASE).map((i) => `${i.qtd} ${i.nome ?? 'item'}`)
  if (itens.length > NA_FRASE) nomes.push(`mais ${itens.length - NA_FRASE}`)
  if (entrega) nomes.push('entrega')
  const lista = nomes.length > 1 ? `${nomes.slice(0, -1).join(', ')} e ${nomes.at(-1)}` : nomes[0] ?? 'Sem itens'
  const pagamento = pedido.estado === 'cancelado' ? 'Pedido cancelado.'
    : saldo <= 0 ? 'Tudo pago.'
      : saldo >= total ? `Falta ${moeda(saldo)}, nada pago.` : `Falta ${moeda(saldo)} de ${moeda(total)}.`
  return `${lista}.${emMontagem ? ' Ainda em montagem.' : ''} ${pagamento}`
}
