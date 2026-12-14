/* eslint-disable no-console */
// Respostas prontas: o console segue a regra do servidor (ModeloTextoAtendimento.cs): só {nome}, {pedido} e
// {faixa}, em minúsculas, são preenchidas; o resto sai literal para o cliente, e a tela avisa.
import assert from 'node:assert/strict'
import { readFileSync } from 'node:fs'
import { registerHooks } from 'node:module'

registerHooks({
  resolve(especificador, contexto, proximo) {
    if (especificador.startsWith('.') && !/\.[a-z]+$/i.test(especificador)) {
      try { return proximo(especificador + '.js', contexto) } catch { /* cai no original */ }
    }
    return proximo(especificador, contexto)
  },
})
const respostas = await import('../src/dominio/respostas.js')
const lerFonte = (caminho) => readFileSync(new URL(`../src/${caminho}`, import.meta.url), 'utf8')

// A grafia errada ganha o aviso da grafia certa; texto da dona entre chaves segue livre.
assert.deepEqual(respostas.variaveisNaoResolvidas('Oi {nome_cliente}, use {CUPOM10}.'), ['{nome_cliente}'])
assert.equal(
  respostas.avisoDeVariaveisNaoResolvidas('Oi {Nome}.'),
  '{Nome} não é preenchido pelo EasyStok: escreva {nome}.',
)
assert.equal(
  respostas.avisoDeVariaveisNaoResolvidas('Oi {nome_cliente}.'),
  '{nome_cliente} não é preenchido pelo EasyStok: escreva {nome}.',
)
assert.equal(
  respostas.avisoDeVariaveisNaoResolvidas('Pedido {pedido}.'),
  'Esta conversa não tem número do pedido: apague {pedido} ou escreva no lugar.',
  'a grafia certa sem dado continua com o aviso de sempre',
)
assert.deepEqual(respostas.resolverVariaveis('Oi {Nome}, {nome}.', { nome: 'Ana Souza' }), { texto: 'Oi {Nome}, Ana.', faltando: [] })
assert.deepEqual(respostas.resolverVariaveis('{constructor}', { nome: 'Ana' }), { texto: '{constructor}', faltando: [] })

// {faixa} de resposta pronta é preenchida com a janela da conversa; sem janela, fica como falta (nunca some calada).
assert.deepEqual(
  respostas.resolverVariaveis('Entrego {faixa}.', { nome: 'Ana' }, { faixa: '11h às 12h' }),
  { texto: 'Entrego 11h às 12h.', faltando: [] },
)
assert.deepEqual(
  respostas.resolverVariaveis('Entrego {faixa}.', { nome: 'Ana' }),
  { texto: 'Entrego {faixa}.', faltando: ['faixa'] },
  'sem janela, {faixa} é apontada como falta',
)

// No atalho "/": a janela do pedido entra no preenchimento.
const atalho = lerFonte('aplicacao/useAtalhoBarra.js')
assert.match(atalho, /faixaDoPedido\(/, 'o atalho resolve {faixa} pela janela do pedido')

console.log('prova-2734-modelos-mensagem: ok')
