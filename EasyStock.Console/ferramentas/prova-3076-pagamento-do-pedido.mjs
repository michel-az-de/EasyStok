// #3076 (E4, L1): a baixa à mão é uma função só, usada pela conversa e pelo detalhe de Pedidos. Prova as regras
// que a spec exige dela: a mesma chave de idempotência no reenvio, a recusa sem aprovação, o link do Mercado Pago
// cancelado antes da baixa, a mensagem da API para `pedido_ja_pago` e o aviso quando a rede não confirmou.
// E que a conversa e o detalhe chamam a mesma função (sem um segundo caminho de `POST /pagamentos`).
import assert from 'node:assert/strict'
import { readFileSync } from 'node:fs'
import { registerHooks } from 'node:module'
registerHooks({
  resolve(spec, contexto, proximo) {
    if (spec.startsWith('.') && !/\.[a-z]+$/i.test(spec)) {
      try { return proximo(spec + '.js', contexto) } catch { /* resolução normal */ }
    }
    return proximo(spec, contexto)
  },
  load(url, contexto, proximo) {
    if (url.endsWith('/infra/fonteDados.js')) return { format: 'module', shortCircuit: true, source: "export const FONTE_API = true; export const API_BASE = ''" }
    return proximo(url, contexto)
  },
})
globalThis.sessionStorage = { getItem: () => JSON.stringify({ token: 'teste', expiraEm: Date.now() + 60000, empresa: { id: 'empresa' } }) }
const { criarRegistroDePagamento, SEM_CONFIRMACAO_DO_PAGAMENTO } = await import('../src/aplicacao/pagamentoDoPedido.js')
const { MOTIVO_BAIXA_SEM_APROVACAO } = await import('../src/dominio/cobranca.js')

const pedidoId = 'p1'
const operacional = { pedidoId, statusApi: 'pronto' }
function montar(respostas) {
  const chamadas = []
  let n = 0
  const proxima = () => { const r = respostas[Math.min(n, respostas.length - 1)]; n += 1; return r }
  const registrar = (id, valor, metodo, chave) => { chamadas.push({ tipo: 'pagamento', id, valor, metodo, chave }); const r = proxima(); return r instanceof Error ? Promise.reject(r) : Promise.resolve(r) }
  const trocarForma = (id, forma) => { chamadas.push({ tipo: 'forma', id, forma }); return Promise.resolve({}) }
  return { chamadas, registrar: criarRegistroDePagamento({ registrar, trocarForma }) }
}
const erro = (mensagem, extra = {}) => Object.assign(new Error(mensagem), extra)
let testes = 0

// 1. Reenvio depois de queda: mesma chave; depois do sucesso, chave nova.
{
  const t = montar([erro('Failed to fetch'), {}, {}])
  const a = await t.registrar({ pedidoId, pedido: operacional, valor: 50, metodo: 'pix' })
  assert.equal(a.erro, SEM_CONFIRMACAO_DO_PAGAMENTO); assert.equal(a.semConfirmacao, true)
  assert.deepEqual(await t.registrar({ pedidoId, pedido: operacional, valor: 50, metodo: 'pix' }), { ok: true })
  await t.registrar({ pedidoId, pedido: operacional, valor: 50, metodo: 'pix' })
  const [c1, c2, c3] = t.chamadas
  assert.equal(c1.chave, c2.chave, 'reenvio após queda usa a mesma chave')
  assert.notEqual(c2.chave, c3.chave, 'envio confirmado libera chave nova'); testes++
}
// 2. Sem aprovação: nada sai.
{
  const t = montar([{}])
  const r = await t.registrar({ pedidoId, pedido: { pedidoId, statusApi: 'aguardando_aprovacao_baba' }, valor: 50, metodo: 'pix' })
  assert.equal(r.erro, MOTIVO_BAIXA_SEM_APROVACAO); assert.equal(t.chamadas.length, 0); testes++
}
// 3. Link pendente: a forma vira "na entrega" antes da baixa.
{
  const t = montar([{}])
  const comLink = { pedidoId, statusApi: 'aguardando_pagamento', cobranca: { link: 'https://example.test/pagar' } }
  assert.deepEqual(await t.registrar({ pedidoId, pedido: comLink, valor: 80, metodo: 'dinheiro' }), { ok: true })
  assert.deepEqual(t.chamadas.map((c) => c.tipo + (c.forma ? ':' + c.forma : '')), ['forma:na_entrega', 'pagamento']); testes++
}
// 4. `pedido_ja_pago`: a mensagem da API, não o erro genérico.
{
  const t = montar([erro('Este pedido já está pago.', { status: 409, codigo: 'pedido_ja_pago' })])
  const r = await t.registrar({ pedidoId, pedido: operacional, valor: 50, metodo: 'pix' })
  assert.equal(r.erro, 'Este pedido já está pago.'); assert.equal(r.semConfirmacao, false); testes++
}
// 5. Recusa de regra (excede o pendente): mensagem da API com o prefixo de sempre.
{
  const t = montar([erro('Valor do pagamento (R$ 100,00) excede o pendente (R$ 80,00).', { status: 400 })])
  const r = await t.registrar({ pedidoId, pedido: operacional, valor: 100, metodo: 'pix' })
  assert.equal(r.erro, 'Pagamento não registrado: Valor do pagamento (R$ 100,00) excede o pendente (R$ 80,00).'); testes++
}
// #4133. Repetir o que não entrou reusa a chave; outro recebimento igual, depois de um que entrou, leva chave nova.
{
  const queda = erro('Failed to fetch')
  const t = montar([queda, queda, queda, queda, queda])
  const envio = { pedidoId, pedido: operacional, valor: 30, metodo: 'pix' }
  for (const iguaisAntes of [[], [], ['pg-1'], undefined, undefined]) await t.registrar({ ...envio, iguaisAntes })
  const [um, repetido, outro, conversa, conversaDeNovo] = t.chamadas.map((c) => c.chave)
  assert.equal(repetido, um, 'nada entrou entre os dois: é o mesmo recebimento'); testes++
  assert.notEqual(outro, um, 'um igual já entrou: este é outro'); testes++
  assert.equal(conversaDeNovo, conversa, 'na conversa, sem a lista, a repetição segue com a mesma chave'); testes++
}
// #4169. Mudou o que faltava receber: o corpo é outro, e a chave também, senão a API recusaria a chave repetida.
{
  const queda = erro('Failed to fetch')
  const t = montar([queda, queda, queda])
  for (const aReceberVisto of [80, 80, 50]) await t.registrar({ pedidoId, pedido: operacional, valor: 30, metodo: 'pix', iguaisAntes: [], aReceberVisto })
  const [um, repetido, outro] = t.chamadas.map((c) => c.chave)
  assert.equal(repetido, um, 'falta o mesmo: a repetição usa a mesma chave'); testes++
  assert.notEqual(outro, um, 'falta outro valor: chave nova'); testes++
}
// R5 (#4133). 409 de envio em andamento não é recusa: o primeiro ainda pode gravar.
{
  const t = montar([erro('em andamento', { status: 409, codigo: 'IDEMPOTENCY_IN_FLIGHT' }), {}])
  const envio = { pedidoId, pedido: operacional, valor: 30, metodo: 'pix' }
  const r = await t.registrar(envio)
  assert.equal(r.semConfirmacao, true, 'R5 sem confirmação')
  assert.equal(r.erro, SEM_CONFIRMACAO_DO_PAGAMENTO, 'R5 frase de quem não sabe')
  await t.registrar(envio)
  assert.equal(t.chamadas[0].chave, t.chamadas[1].chave, 'R5 a chave continua aberta'); testes++
}
// #4170. Conferido que o sem resposta entrou, a chave está usada: desfeito o pagamento, lançar o mesmo de novo é outro envio.
{
  const t = montar([erro('Failed to fetch'), {}])
  const envio = { pedidoId, pedido: operacional, valor: 30, metodo: 'pix' }
  const semResposta = await t.registrar(envio)
  semResposta.darPorRegistrado()
  await t.registrar(envio)
  assert.notEqual(t.chamadas[0].chave, t.chamadas[1].chave, 'chave nova'); testes++
}
// 6. Um caminho só: a conversa e o detalhe usam a função; nenhum dos dois chama o POST de pagamento direto.
{
  const raiz = new URL('../src/', import.meta.url)
  const ler = (caminho) => readFileSync(new URL(caminho, raiz), 'utf8')
  // #4136: a conversa passa por `pagamentoDaConversa.js`, que guarda a chave do envio sem resposta e usa a mesma função.
  for (const arquivo of ['aplicacao/pagamentoDaConversa.js', 'aplicacao/pedidosCadastro.js']) {
    assert.match(ler(arquivo), /criarRegistroDePagamento\(/, `${arquivo} usa a função compartilhada`)
  }
  assert.match(ler('aplicacao/api/comanda.js'), /registrarPagamentoDaConversa\(/, 'a conversa usa o registro dela')
  for (const arquivo of ['aplicacao/api/comanda.js', 'aplicacao/pedidosCadastro.js']) {
    assert.doesNotMatch(ler(arquivo), /registrarPagamentoManual\(/, `${arquivo} não chama o POST de pagamento por fora`)
  }
  testes++
}
console.log(`prova-3076-pagamento-do-pedido: ${testes} cenários ok`)
