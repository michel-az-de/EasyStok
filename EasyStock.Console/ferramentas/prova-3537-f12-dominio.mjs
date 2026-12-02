// #3537 F12: (A) resposta sem `pedidoId` não vira "Pedido registrado" (a tela nunca liberaria o recebimento).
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
const { registrarDaJanela } = await import('../src/aplicacao/janelaDoPedido.js')
const falhas = []
const conferir = async (nome, fn) => { try { await fn() } catch (e) { falhas.push(`${nome}: ${e.message.split('\n')[0].slice(0, 200)}`) } }
const janela = { conversaId: 'c1' }
for (const [nome, resposta] of [['objeto sem pedidoId', {}], ['atualizando sem pedidoId', { atualizando: true }], ['sem resposta', undefined]]) {
  await conferir(`(A) ${nome}: erro e a tela não vira "registrado"`, async () => {
    let registrou = false
    const r = await registrarDaJanela({ acoes: { gerarPedido: async () => resposta }, janela, aoRegistrar: () => { registrou = true } })
    assert.ok(r.erro, 'devolveu sucesso')
    assert.equal(registrou, false, 'chamou aoRegistrar')
  })
}
await conferir('(A) com pedidoId segue como antes', async () => {
  let id = null
  const r = await registrarDaJanela({ acoes: { gerarPedido: async () => ({ pedidoId: 'p1' }) }, janela, aoRegistrar: (p) => { id = p.pedidoId } })
  assert.equal(r.ok, true); assert.equal(id, 'p1')
})
if (falhas.length) { console.error(falhas.map((f) => `FALHA ${f}`).join('\n')); process.exit(1) }
console.log('ok prova-3537-f12-dominio: resposta sem pedidoId não registra')
