// #4068: regra da fila do Atendimento, um caso por linha da tabela da spec. Node puro.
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
const { agruparFila, contarPrecisaDeVoce, grupoDaFila, grupoNaTela, semRespostaVencida } = await import('../src/dominio/grupoDaFila.js')
const { indicadoresDoHall } = await import('../src/dominio/pulsoDoHall.js')

const AGORA = Date.parse('2026-12-23T18:00:00Z')
const H = 3600000
const ha = (ms) => new Date(AGORA - ms).toISOString()
const msg = (dir, horas, extra = {}) => ({ id: `${dir}${horas}`, dir, em: ha(horas * H), texto: 'oi', ...extra })
const conversa = (extra = {}) => ({ id: 'c', estado: 'Aberto', canal: 'WhatsApp', mensagens: [], ultimaEm: ha(H), ...extra })
const cliente = (horas, extra = {}) => conversa({ mensagens: [msg('in', horas)], ultimaEm: ha(horas * H), ...extra })
const loja = (horas, extra = {}) => conversa({ mensagens: [msg('out', horas)], ultimaEm: ha(horas * H), ...extra })
const vencida = { id: 'x', link: 'u', valor: 23, expiraEm: AGORA - H, pagaEm: null }
const comLink = (cobranca, statusApi = 'aguardando_pagamento') => ({ pedidoId: 'p', numero: '1', estado: 'aguardando', statusApi, cobranca, itens: [] })
const grupo = (c) => grupoDaFila(c, AGORA)
const linha = (nome, c, esperado) => assert.equal(grupo(c), esperado, nome)

linha('1 bloqueada', cliente(1, { bloqueio: {}, estado: 'Encerrado' }), 'bloqueadas')
linha('2 encerrada', cliente(1, { estado: 'Encerrado' }), 'vencidos')
linha('3 aprovação, sem limite', loja(100, { pedidoStatus: 'aguardando_aprovacao_baba' }), 'aguardando')
linha('3 restrição, sem limite', conversa({ mensagens: [msg('in', 100, { texto: 'sou alérgica a camarão' })], ultimaEm: ha(100 * H) }), 'aguardando')
linha('3 ocorrência', loja(100, { pedido: { ...comLink(null, 'entregue'), ocorrencia: { historico: [{ texto: 'veio frio' }], abertaEm: AGORA - H } } }), 'aguardando')
linha('3 valor diferente', loja(100, { pedido: comLink({ ...vencida, pagaEm: AGORA - H, valorPago: 10 }) }), 'aguardando')
linha('4 cliente por último, pedido andando', cliente(100, { pedidoStatus: 'preparando' }), 'aguardando')
linha('5 cliente há 24 h', cliente(24), 'aguardando')
const passada = conversa({ mensagens: [msg('in', 24.01)], ultimaEm: ha(24.01 * H) })
linha('6 cliente há mais de 24 h', passada, 'vencidos')
assert.equal(semRespostaVencida(passada, AGORA), true)
assert.equal(semRespostaVencida(cliente(24), AGORA), false)
assert.equal(semRespostaVencida(loja(100), AGORA), false, 'só conta quem ficou sem resposta')
linha('7 loja por último, pedido andando', loja(100, { pedidoStatus: 'saiu_para_entrega' }), 'atendimento')
linha('7 demonstração: estado pago', loja(100, { pedido: { estado: 'pago', itens: [] } }), 'atendimento')
linha('8 link vencido da equipe', loja(2, { pedido: comLink(vencida) }), 'aguardando')
linha('8 passadas as 24 h', loja(25, { pedido: comLink(vencida) }), 'vencidos')
linha('9 link vencido do site', loja(2, { canal: 'Chat do site', passagem: { assumida: false }, pedido: comLink(vencida) }), 'vencidos')
linha('9 pedido cancelado', loja(2, { pedidoStatus: 'cancelado' }), 'vencidos')
linha('10 passagem não assumida', loja(2, { passagem: { assumida: false } }), 'aguardando')
linha('11 loja há até 24 h', loja(24), 'atendimento')
linha('11 link ainda válido', loja(30, { pedido: comLink({ ...vencida, expiraEm: AGORA + H }) }), 'atendimento')
linha('12 o resto', loja(24.01), 'vencidos')
linha('12 passagem antiga', loja(30, { passagem: { assumida: false } }), 'vencidos')

// O relógio: `ultimaPalavraEm` manda; sem ele, aviso automático não renova.
linha('campo da lista', conversa({ ultimaPalavraEm: ha(25 * H), ultimaEm: ha(H) }), 'vencidos')
linha('aviso automático não renova', conversa({ mensagens: [msg('out', 30), msg('out', 1, { automatica: true })] }), 'vencidos')
// Só o que a lista traz: sem as mensagens carregadas o grupo é o mesmo.
const aberta = cliente(3)
const fechada = conversa({ ultimaEm: ha(3 * H), aguardaResposta: true, ultimaEntradaEm: ha(3 * H) })
assert.equal(grupo(aberta), grupo(fechada), 'aberta e fechada dão o mesmo grupo')

const lista = [cliente(1, { id: 'novo' }), cliente(5, { id: 'antigo' }), loja(3, { id: 'a' }), loja(2, { id: 'b' }), passada]
const grupos = agruparFila(lista, AGORA)
assert.deepEqual(grupos.aguardando.map((c) => c.id), ['antigo', 'novo'])
assert.deepEqual(grupos.atendimento.map((c) => c.id), ['b', 'a'])
assert.equal(grupos.vencidos.length, 1)
const alergica = conversa({ id: 'alergia', mensagens: [msg('in', 0.1, { texto: 'sou alérgica a camarão' })], ultimaEm: ha(0.1 * H) })
assert.deepEqual(agruparFila([...lista, alergica], AGORA).aguardando.map((c) => c.id), ['alergia', 'antigo', 'novo'], 'restrição sem resposta passa à frente de quem espera há mais tempo')

// Um número só: título da aba e trilho (contar), som (mesmo predicado) e Início (a mesma regra sobre a lista).
const n = contarPrecisaDeVoce(lista, AGORA)
assert.equal(n, grupos.aguardando.length)
const agoraReal = (horas) => new Date(Date.now() - horas * H).toISOString()
const doHub = [agoraReal(1), agoraReal(25)].map((em, i) => ({ id: `h${i}`, conversa: conversa({ ultimaEm: em, aguardaResposta: true, ultimaEntradaEm: em }) }))
const inicio = indicadoresDoHall({ atendimento: { estado: 'ok', dados: { itens: doHub, parcial: false } } }, ['atendimento'])
assert.equal(inicio[0].valor, contarPrecisaDeVoce(doHub.map((i) => i.conversa), Date.now()))

// O cartão aberto e a lista congelada seguram o grupo de quem foi respondido, nunca o de quem acabou de escrever.
assert.equal(grupoNaTela('atendimento', { preso: 'aguardando' }), 'aguardando', 'respondida e aberta: o cartão não anda')
assert.equal(grupoNaTela('aguardando', { preso: 'atendimento' }), 'aguardando', 'aberta em Em atendimento e o cliente respondeu: sobe')
assert.equal(grupoNaTela('aguardando', { congelado: 'vencidos' }), 'aguardando', 'ponteiro sobre a lista não esconde quem escreveu')
assert.equal(grupoNaTela('atendimento', { congelado: 'aguardando' }), 'aguardando', 'ponteiro sobre a lista: o respondido espera')
assert.equal(grupoNaTela('vencidos', { preso: null, congelado: undefined }), 'vencidos')

console.log('ok #4068: 12 linhas da fila, relógio de 24 h e um número só')

// #4068 (parte 2): a origem e o prazo do link vêm da lista, sem o pedido carregado.
{
  const { grupoDaFila: grupo } = await import('../src/dominio/grupoDaFila.js')
  const { default: igual } = await import('node:assert/strict')
  const t = Date.parse('2026-12-23T15:00:00Z'), iso = (min) => new Date(t + min * 60000).toISOString()
  const c = { canal: 'WhatsApp', estado: 'Aberto', mensagens: [], ultimaEm: iso(-60), pedidoStatus: 'aguardando_pagamento', pedidoLinkExpiraEm: iso(-30) }
  igual.equal(grupo(c, t), 'aguardando', 'link vencido de pedido da equipe')
  igual.equal(grupo({ ...c, pedidoDoSite: true }, t), 'vencidos', 'pedido do site por quem fala no WhatsApp')
  igual.equal(grupo({ ...c, ultimaEm: iso(-3000), pedidoLinkExpiraEm: iso(30) }, t), 'atendimento', 'link ainda válido sem o pedido carregado')
  console.log('ok  origem e prazo do link pela lista')
}
