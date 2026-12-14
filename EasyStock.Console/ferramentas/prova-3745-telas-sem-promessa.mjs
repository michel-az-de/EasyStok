// #3745: o servidor não manda mais aviso sozinho ao trocar a janela nem enfileira o resumo fora das 24 h. As telas
// dizem o que acontece de verdade, e a fala do sistema (ou do agente antigo) aparece como automática, nunca como equipe.
import assert from 'node:assert/strict'
import { readFileSync } from 'node:fs'
import { registerHooks } from 'node:module'
registerHooks({
  resolve(s, c, next) { if (s.startsWith('.') && !/\.[a-z]+$/i.test(s)) { try { return next(s + '.js', c) } catch { /* resolução original */ } } return next(s, c) },
  load(url, c, next) { return url.endsWith('/infra/fonteDados.js') ? { format: 'module', shortCircuit: true, source: "export const FONTE_API = true; export const API_BASE = ''" } : next(url, c) },
})
const fonte = (caminho) => readFileSync(new URL(`../src/${caminho}`, import.meta.url), 'utf8')
globalThis.sessionStorage = { getItem: () => JSON.stringify({ token: 'teste', expiraEm: Date.now() + 60000, empresa: { id: 'empresa' } }) }
const { criarAcoesComandaApi } = await import('../src/aplicacao/api/comanda.js')
const { mensagemDaApi } = await import('../src/infra/api/traducaoConversas.js')
const { previaDaConversa } = await import('../src/dominio/conversa.js')

// 1. Promessas falsas: nenhuma tela oferece nem promete aviso que o servidor não manda.
for (const [arquivo, proibido] of [
  ['componentes/EscolhaJanelaPedido.jsx', /checkbox|Solicitar aviso|avisar\b/],
  ['features/entregas/ModalAlterarAgendamento.jsx', /checkbox|textoAvisoDeAgendamento|Avisar \{/],
  ['aplicacao/useReagendamentoPedido.js', /mudarAviso|setAvisar/],
  ['componentes/EscolhaDeEntregador.jsx', /para avisar o cliente/],
  ['features/ficha-cliente/BarraProximoPasso.jsx', /O cliente é avisado com o nome/],
  ['dominio/atencao.js', /avisos de preparo e entrega/],
  ['dominio/resumoDoModo.js', /os avisos do pedido continuam/],
  ['infra/api/comandaApi.js', /avisarCliente/],
  ['aplicacao/api/comanda.js', /avisarCliente|resumoNaFila|RESUMO_NA_FILA/],
]) assert.doesNotMatch(fonte(arquivo), proibido, `${arquivo} ainda promete aviso que o servidor não manda`)
assert.match(fonte('componentes/EscolhaJanelaPedido.jsx'), /avise o cliente pela conversa/)
assert.match(fonte('dominio/atencao.js'), /A imagem do pedido continua saindo/)

// A troca de janela vai sem o campo que o servidor não tem mais.
{
  const chamadas = []
  globalThis.fetch = async (url, opcoes = {}) => {
    chamadas.push({ url, ...opcoes })
    const corpo = opcoes.method === 'PATCH' ? { alterado: true } : { pedidoId: 'p', status: 'aguardando', total: 25, frete: 0, itens: [], totalPago: 0 }
    return new Response(JSON.stringify({ data: corpo }))
  }
  const acoes = criarAcoesComandaApi({}, { despachar: () => {}, estadoRef: { current: { conversas: [{ id: 'c', pedido: { pedidoId: 'p', janela: 'a|2026-12-20', estado: 'pago' } }] } } })
  await acoes.escolherJanela('c', '11111111-1111-1111-1111-111111111111|2026-12-20')
  const corpo = JSON.parse(chamadas.find((x) => x.method === 'PATCH').body)
  assert.ok(!('avisarCliente' in corpo), 'o PATCH da janela não leva avisarCliente')
}

// 2. Resumo fora das 24 h: não há mais "na fila". Sem envio, o aviso diz que o cliente não foi avisado.
{
  const avisos = []
  const identidade = { clienteId: 'k', vinculoRevisao: 1 }
  globalThis.fetch = async (_url, opcoes = {}) => new Response(JSON.stringify({ data: opcoes.method === 'POST'
    ? { pedidoId: 'p', enviadoAoCliente: false, resumoNaFila: true }
    : { pedidoId: 'p', status: 'aguardando', total: 50, frete: 0, itens: [], totalPago: 0 } }))
  const pedido = { estado: 'aguardando', identidadeProposta: { ...identidade }, itens: [{ sku: 'massa', qtd: 1, obs: '' }], janela: 'j1|2026-12-20', meio: 'dinheiro' }
  const acoes = criarAcoesComandaApi({}, { despachar: (a) => { if (a.mensagem) avisos.push(a.mensagem) }, estadoRef: { current: { conversas: [{ id: 'c', ...identidade, pedido }] } } })
  await acoes.gerarPedido('c', 'dinheiro')
  assert.ok(avisos.some((m) => /o cliente não foi avisado/.test(m)), `aviso: ${avisos}`)
  assert.ok(!avisos.some((m) => /em instantes/.test(m)), 'nenhum aviso promete resumo em instantes')
}

// 3. Autor da fala: sistema e agente antigo são automáticos, a equipe não.
const base = { id: 'm', direcao: 'Saida', texto: 'Oi', enviadaEm: '2026-12-14T12:00:00Z', status: 'Enviada', externoId: 'x' }
assert.equal(mensagemDaApi({ ...base, autor: 'Sistema' }).automatica, true)
assert.equal(mensagemDaApi({ ...base, autor: 'Agente' }).automatica, true)
assert.equal(mensagemDaApi({ ...base, autor: 'Usuario' }).automatica, undefined)
assert.match(fonte('features/atendimento/Balao.jsx'), /mensagem\.automatica && .*automática<\/span>/)
{
  const falas = (extra) => ({ mensagens: [{ id: '1', dir: 'out', texto: 'Olá', ...extra }] })
  assert.equal(previaDaConversa(falas({ automatica: true })).prefixo, 'Automática: ')
  assert.equal(previaDaConversa(falas({ enviadaPorUsuarioId: 'u2' }), { id: 'u1' }).prefixo, 'Equipe: ')
  assert.equal(previaDaConversa(falas({ enviadaPorUsuarioId: 'u1' }), { id: 'u1' }).prefixo, 'Você: ')
}
console.log('Telas sem promessa: janela sem aviso, resumo sem fila e fala automática aprovados.')
