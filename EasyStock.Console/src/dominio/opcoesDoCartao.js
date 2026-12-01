import { produtoDaPorcao, situacaoDoItem } from './cardapio'

// #3537 F10d1 (RN-48): o aviso de cada cápsula do cartão do prato, em texto. Em apresentações agrupadas (SKUs
// distintos) cada uma tem o saldo dela: esgotada avisa e continua vendendo; só a fora do dia deixa de somar.
export function avisoDaApresentacao(situacao, item) {
  if (situacao.chave === 'esgotado') return 'esgotada'
  if (situacao.chave === 'fora-do-dia') return 'fora do dia'
  if (situacao.chave === 'pouco') return `só ${item.estoque}`
  return null
}

// O estado do cartão é o do primeiro tamanho com saldo; sem nenhum, o do primeiro que ainda vende (RN-48).
export function itemDoEstado(itens) {
  const vendaveis = itens.filter((i) => situacaoDoItem(i).vendavel)
  return vendaveis.find((i) => situacaoDoItem(i).chave !== 'esgotado') ?? vendaveis[0] ?? itens[0]
}

// #2081 (A16): "Lasanha 1 kg" com a porção "1 kg" embaixo dizia a mesma coisa duas vezes.
export const porcaoQueNaoRepete = (nome, porcao) => {
  const p = String(porcao ?? '').trim()
  return p && !String(nome ?? '').trim().toLowerCase().endsWith(p.toLowerCase()) ? p : ''
}

// As opções do cartão: cada apresentação do grupo, ou cada porção do prato, ou o prato inteiro.
export function opcoesDoCartao(itens) {
  const [item] = itens
  if (itens.length > 1) {
    return itens.map((i) => { const situacao = situacaoDoItem(i); return { chave: i.sku, produto: i, rotulo: i.porcao, preco: i.preco, livre: true, situacao, aviso: avisoDaApresentacao(situacao, i) } })
  }
  const porcoes = item.porcoes ?? []
  if (porcoes.length === 0) return [{ chave: item.sku, produto: item, rotulo: porcaoQueNaoRepete(item.nome, item.porcao) || null, preco: item.preco, livre: true, situacao: situacaoDoItem(item), aviso: null }]
  return porcoes.map((p) => ({ chave: p.id, produto: produtoDaPorcao(item, p), rotulo: p.rotulo, preco: p.preco, livre: p.disponivel, situacao: situacaoDoItem(item), aviso: p.disponivel ? null : 'esgotada' }))
}
