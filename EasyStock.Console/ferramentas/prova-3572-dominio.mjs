// #3572: regra pura de quando a lista lida desfaz a janela escolhida no campo compacto do Novo pedido.
// Desfaz só com a lista lida para os itens e o dia atuais e sem a janela; erro (inclui loja sem vitrine), recarga em
// voo, lista dos itens antigos e outro dia (ou data parcial) digitado não desfazem.
import assert from 'node:assert/strict'
import { registerHooks } from 'node:module'
registerHooks({
  resolve(spec, contexto, proximo) {
    if (spec.startsWith('.') && !/\.[a-z]+$/i.test(spec)) {
      try { return proximo(spec + '.js', contexto) } catch { /* resolução normal */ }
    }
    return proximo(spec, contexto)
  },
})
const { janelaSaiuDaLista } = await import('../src/dominio/novoPedido.js')

const escolhida = 'jan-1|2026-12-03'
const outra = { id: 'jan-2|2026-12-03' }
const base = { escolhida, janelas: [outra], lendo: false, erro: null, lidaPara: 'lasanha|', chave: 'lasanha|', dataBusca: '' }
const casos = [
  ['saiu da lista', {}, true],
  ['lista vazia', { janelas: [] }, true],
  ['busca no dia da janela', { dataBusca: '2026-12-03', lidaPara: 'lasanha|2026-12-03', chave: 'lasanha|2026-12-03' }, true],
  ['segue na lista', { janelas: [outra, { id: escolhida }] }, false],
  ['sem janela escolhida', { escolhida: null }, false],
  ['recarga em voo', { lendo: true }, false],
  ['erro ou loja sem vitrine', { erro: 'A empresa não tem vitrine ativa para entrega.' }, false],
  ['lista não lida', { janelas: null }, false],
  ['lista dos itens antigos', { lidaPara: '|' }, false],
  ['outro dia digitado', { dataBusca: '2026-12-05', lidaPara: 'lasanha|2026-12-05', chave: 'lasanha|2026-12-05' }, false],
  ['data parcial digitada', { dataBusca: '0002-12-03', lidaPara: 'lasanha|0002-12-03', chave: 'lasanha|0002-12-03' }, false],
]
const falhas = []
for (const [nome, mudanca, esperado] of casos) {
  try { assert.equal(janelaSaiuDaLista({ ...base, ...mudanca }), esperado) } catch (e) { falhas.push(`${nome}: ${e.message.split('\n')[0]}`) }
}
if (falhas.length) { console.error(falhas.map((f) => `FALHA ${f}`).join('\n')); process.exit(1) }
console.log(`ok prova-3572-dominio: ${casos.length} casos de quando a janela escolhida é desfeita`)
