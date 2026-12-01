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
// F15: a cópia da cliente só vale se a montagem sem cliente (itens incluídos) não mudou depois dela; vazio é "desfeito".
const { baseDasEscolhas, comEscolhasDaCliente } = await import('../src/aplicacao/montagemSemCliente.js')
const escolhidas = ({ janela, meio, trocoPara }) => [janela ?? null, meio ?? null, trocoPara > 0 ? trocoPara : 0]
const so = { itens: [], janela: 'j2', meio: 'pix', trocoPara: null }
const lasanha = [{ sku: 'lasanha', qtd: 1, obs: '' }]
for (const [nome, sem, copia, esperado] of [
  ['mesma montagem: vale a cópia', so, { janela: 'j1', meio: 'dinheiro', trocoPara: 50, base: baseDasEscolhas(so) }, ['j1', 'dinheiro', 50]],
  ['mesma montagem: o vazio da cópia é desfeito', so, { janela: null, meio: null, trocoPara: null, base: baseDasEscolhas(so) }, [null, null, 0]],
  ['mesma montagem: o que a cópia não tem vem da montagem', so, { meio: 'dinheiro', base: baseDasEscolhas(so) }, ['j2', 'dinheiro', 0]],
  ['montagem mudou: vale inteira, sem completar', { itens: lasanha, meio: 'dinheiro' }, { janela: 'j1', meio: 'dinheiro', trocoPara: 50, base: baseDasEscolhas(null) }, [null, 'dinheiro', 0]],
  ['montagem nova só com itens: vale inteira', { itens: lasanha }, { janela: 'j1', meio: 'dinheiro', trocoPara: 50, base: baseDasEscolhas(null) }, [null, null, 0]],
  ['sem cópia: vale a montagem', so, null, ['j2', 'pix', 0]],
]) await conferir(`(F15) ${nome}`, () => assert.deepEqual(escolhidas(comEscolhasDaCliente(sem, copia)), esperado))
if (falhas.length) { console.error(falhas.map((f) => `FALHA ${f}`).join('\n')); process.exit(1) }
console.log('ok prova-3537-f12-dominio: resposta sem pedidoId não registra')
