/* eslint-disable no-console */
// #3461: no modo demonstração (sem API) o recibo de "Pagamento confirmado" sai preenchido com o pedido simulado,
// na prévia usa os exemplos, e sem dado cai no texto antigo, como o servidor. Nunca uma {chave} crua na tela.
import assert from 'node:assert/strict'
import { registerHooks } from 'node:module'

registerHooks({
  resolve(especificador, contexto, proximo) {
    if (especificador.startsWith('.') && !/\.[a-z]+$/i.test(especificador)) {
      try { return proximo(especificador + '.js', contexto) } catch { /* cai no original */ }
    }
    return proximo(especificador, contexto)
  },
})
const automacao = await import('../src/dominio/automacao.js')
const { GATILHOS, REGRAS_PADRAO, textoDaRegra, contextoDePrevia, reciboDoPedido, EXEMPLOS_DO_RECIBO } = automacao
const CRU = /\{[^}]*\}/

const recibo = REGRAS_PADRAO.find((r) => r.id === 'recibo')
const cardapio = [{ sku: 'pizza', nome: 'Pizza', preco: 40 }]
const AGORA = Date.UTC(2026, 10, 29, 15, 0)
const conversa = {
  id: 'c1', nome: 'Maria Souza',
  pedido: { numero: '12', itens: [{ sku: 'pizza', qtd: 2 }], cobranca: { valor: 80, meio: 'pix' } },
}

// Pedido simulado com dados: recibo preenchido.
const comDados = textoDaRegra(recibo, { ...contextoDePrevia(conversa, '14:00 às 15:00', AGORA), ...reciboDoPedido(conversa.pedido, cardapio, AGORA) }).replace(/ /g, ' ')
assert.doesNotMatch(comDados, CRU, 'pedido simulado: nenhuma {chave} crua')
for (const parte of ['pedido 12', '2x Pizza', 'R$ 80,00', 'Pix', '29/11/2026']) assert.ok(comDados.includes(parte), `pedido simulado leva "${parte}": ${comDados}`)

// Prévia: com os exemplos.
const previa = textoDaRegra(recibo, { ...contextoDePrevia(null, null), ...EXEMPLOS_DO_RECIBO })
assert.doesNotMatch(previa, CRU, 'prévia: nenhuma {chave} crua')

// Sem dado do recibo (contexto só com nome, pedido e faixa): texto antigo, como o servidor.
const semDados = textoDaRegra(recibo, { nome: 'Maria', pedido: '12', faixa: '14:00' })
assert.equal(semDados, 'Oi, Maria! Pagamento recebido. Seu pedido está confirmado para 14:00.', 'sem dado: texto antigo')
assert.deepEqual(reciboDoPedido({ numero: '1', itens: [], cobranca: null }, cardapio, AGORA), {}, 'pedido sem itens ou cobrança: nada')

// Texto da dona com chave do recibo e sem dado também cai no antigo; outros gatilhos não mudam.
assert.doesNotMatch(textoDaRegra({ ...recibo, texto: 'Total {total}.' }, { nome: 'Maria', pedido: '1', faixa: 'x' }), CRU)
assert.equal(textoDaRegra({ gatilho: GATILHOS.POS_ENTREGA, texto: 'Total {total}.' }, {}), 'Total {total}.', 'outro gatilho: sai escrito')

// Todo texto padrão renderizado com o contexto da prévia da demonstração não deixa {chave} crua.
for (const regra of REGRAS_PADRAO) {
  const ctx = { ...contextoDePrevia(conversa, '14:00 às 15:00', AGORA), abre: 'amanhã às 11:00', ...reciboDoPedido(conversa.pedido, cardapio, AGORA) }
  assert.doesNotMatch(textoDaRegra(regra, ctx), CRU, `regra ${regra.id}: nenhuma {chave} crua`)
}

// B: sugestão e bloqueio usam as chaves do gatilho.
const PAGO = GATILHOS.PAGAMENTO_CONFIRMADO
assert.equal(automacao.sugestaoDeVariavel('Total', PAGO), 'total', 'B: {Total} sugere {total} em pagamento confirmado')
assert.equal(automacao.sugestaoDeVariavel('Total'), null, 'B: sem gatilho, {Total} não tem sugestão')
assert.equal(
  automacao.bloqueioDaAutomatica('Oi {Total}.', true, PAGO),
  'Escreva {total} no lugar de {Total}: o EasyStok só preenche {nome}, {pedido}, {faixa}, {itens}, {total}, {forma_pagamento} e {data}.',
  'B: bloqueio lista as chaves do gatilho',
)
assert.match(automacao.bloqueioDaAutomatica('Oi {Nome}.', true, GATILHOS.POS_ENTREGA), /só preenche \{nome\}, \{pedido\} e \{faixa\}\.$/, 'B: outros gatilhos seguem com as três')

console.log('prova-3461 ok')
