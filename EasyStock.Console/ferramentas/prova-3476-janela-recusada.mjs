// Prova da #3476: a janela recusada antes de criar o pedido mostra o motivo no Console.
//
//   409 JANELA_INDISPONIVEL: "Pedido não criado: <motivo>", um POST só, sem reler a conversa e sem mexer na
//   janela escolhida (a única mudança de estado é o aviso).
//
// Ações reais (HTTP controlado no `fetch`).
//
// Roda com: node ferramentas/prova-3476-janela-recusada.mjs

import { registerHooks } from 'node:module'
import assert from 'node:assert/strict'

registerHooks({
  resolve(especificador, contexto, proximo) {
    if (especificador.startsWith('.') && !/\.[a-z]+$/i.test(especificador)) {
      try { return proximo(especificador + '.js', contexto) } catch { /* cai no original */ }
    }
    return proximo(especificador, contexto)
  },
  load(url, contexto, proximo) {
    if (url.endsWith('/infra/fonteDados.js')) return { format: 'module', shortCircuit: true, source: "export const FONTE_API = true; export const API_BASE = ''" }
    return proximo(url, contexto)
  },
})

const { criarAcoesComandaApi } = await import('../src/aplicacao/api/comanda.js')

globalThis.sessionStorage = { getItem: () => JSON.stringify({ token: 'teste', expiraEm: Date.now() + 60000, empresa: { id: 'empresa' } }) }
const IDENTIDADE = { clienteId: 'cliente-da-comanda', vinculoRevisao: 2 }
const MOTIVOS = [
  'A janela de entrega escolhida não está mais disponível. Escolha outro horário.',
  'A janela Manhã 9-12h não atende o dia 14/10/2026. Escolha outro horário.',
  'Não há entrega no dia 13/10/2026. Escolha outra data.',
  'A janela Manhã 9-12h de 13/10/2026 já passou. Escolha outro horário.',
]

for (const motivo of MOTIVOS) {
  const metodos = []
  const despachados = []
  globalThis.fetch = async (_url, opcoes = {}) => {
    metodos.push(opcoes.method ?? 'GET')
    return opcoes.method === 'POST'
      ? new Response(JSON.stringify({ error: { code: 'JANELA_INDISPONIVEL', message: motivo } }), { status: 409 })
      : new Response(JSON.stringify({ data: null }))
  }
  const pedido = { estado: 'aguardando', identidadeProposta: { ...IDENTIDADE }, itens: [{ sku: 'massa', qtd: 1, obs: '' }], janela: 'j1|2026-10-13', meio: 'pix' }
  const estadoRef = { current: { conversas: [{ id: 'conversa', ...IDENTIDADE, pedido }] } }
  const acoes = criarAcoesComandaApi({}, { despachar: (a) => despachados.push(a), estadoRef })

  const resultado = await acoes.gerarCobranca('conversa', null, 'pix')

  assert.equal(resultado?.erro, `Pedido não criado: ${motivo}`)
  assert.deepEqual(metodos, ['POST'], 'releu a conversa numa recusa de janela')
  assert.deepEqual(despachados.map((d) => d.mensagem), [resultado.erro], 'mudou algo além do aviso')
  console.log('ok  ' + motivo)
}
