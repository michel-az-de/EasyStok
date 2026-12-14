/* eslint-disable no-console */
// Prova da #3766 (F12a, lote 1): a pendencia do lote de papel so fecha quando nada ficou de fora.
//
//   node ferramentas/prova-3766-lote1.mjs

import { registerHooks } from 'node:module'
import assert from 'node:assert/strict'

await import('./ambienteDoVite.mjs')
registerHooks({
  resolve(especificador, contexto, proximo) {
    if (especificador.startsWith('.') && !/\.[a-z]+$/i.test(especificador)) {
      try { return proximo(especificador + '.js', contexto) } catch { /* cai no original */ }
    }
    return proximo(especificador, contexto)
  },
})

let passou = 0
const falhas = []
const confere = async (descricao, fn) => {
  try {
    await fn()
    passou += 1
    console.log('ok    ' + descricao)
  } catch (erro) {
    falhas.push(descricao)
    console.log(`FALHA ${descricao}\n      ${String(erro.message).split('\n').filter(Boolean).slice(0, 3).join(' ')}`)
  }
}

await confere('console-atendimento-4: pedido recusado deixa a pendencia do lote aberta', async () => {
  const { criarAcoesLoteApi } = await import('../src/aplicacao/api/lote.js')
  const acao = await import('../src/aplicacao/acoes.js')
  const despachos = []
  const estadoRef = { current: {
    conversas: [{ id: 'c1', pedido: { numero: '12', estado: 'pago' } }],
    conexao: { pedidosAbertos: ['12'], voltouEm: 0 },
    catalogo: { janelas: [] },
  } }
  const { lancarLotePapel } = criarAcoesLoteApi({ despachar: (a) => despachos.push(a), estadoRef })
  const r = await lancarLotePapel({ c1: 'preparo' }, 0)
  assert.equal(r.rejeitados.length, 1)
  assert.ok(!despachos.some((d) => d.tipo === acao.LOTE_PAPEL_LANCADO_API), 'a pendencia nao pode fechar com recusa')
})

await confere('console-estado-1: comandas de outra conversa nao aparecem ao trocar de conversa', async () => {
  const { comandasDaConversa } = await import('../src/aplicacao/useComandasCliente.js')
  const lidas = { conversaId: 'A', lista: [{ linkId: 'la' }] }
  assert.deepEqual(comandasDaConversa(lidas, 'A'), [{ linkId: 'la' }])
  assert.deepEqual(comandasDaConversa(lidas, 'B'), [])
})

await confere('console-atendimento-3: o total da cobranca e o do servidor, mesmo com item fora do cardapio', async () => {
  const { totalExibido } = await import('../src/dominio/pedido.js')
  const pedido = { pedidoId: 'p1', totalApi: 87.5, itens: [{ sku: 'saiu-do-cardapio', qtd: 2 }] }
  assert.equal(totalExibido(pedido, []), 87.5)
  assert.equal(totalExibido({ itens: [] }, []), 0)
})

await confere('console-atendimento-2: so conta como enviada a midia que a API aceitou', async () => {
  const { anexoSaiu } = await import('../src/dominio/rascunho.js')
  assert.equal(await anexoSaiu(Promise.resolve(false)), false)
  assert.equal(await anexoSaiu(Promise.reject(new Error('rede'))), false)
  assert.equal(await anexoSaiu(Promise.resolve(true)), true)
  assert.equal(await anexoSaiu(undefined), true, 'a demonstracao nao devolve nada e segue como enviada')
})

await confere('console-atendimento-1: canhoto em conferencia sobrevive ao recarregar', async () => {
  const guardado = new Map()
  globalThis.localStorage = { getItem: (k) => guardado.get(k) ?? null, setItem: (k, v) => guardado.set(k, String(v)) }
  const { lerConferir, gravarConferir } = await import('../src/aplicacao/useImpressaoAutomatica.js')
  assert.deepEqual(lerConferir(), [])
  gravarConferir([{ id: 'i1', pedidoId: 'p1' }])
  assert.deepEqual(lerConferir(), [{ id: 'i1', pedidoId: 'p1' }])
  gravarConferir(lerConferir().filter((o) => o.id !== 'i1'))
  assert.deepEqual(lerConferir(), [])
})

await confere('caixa: a linha estornada mostra o texto do servidor (Venda cancelada)', async () => {
  const { tituloDaLinhaExtra } = await import('../src/dominio/caixa.js')
  assert.equal(tituloDaLinhaExtra({ tipo: 'estorno', descricao: 'Venda cancelada', origem: 'Venda' }), 'Venda cancelada')
  assert.equal(tituloDaLinhaExtra({ tipo: 'estorno', descricao: '', origem: 'Venda' }), 'Estorno de venda')
})

console.log(`\n${passou} ok, ${falhas.length} falha(s)`)
process.exit(falhas.length ? 1 : 0)
