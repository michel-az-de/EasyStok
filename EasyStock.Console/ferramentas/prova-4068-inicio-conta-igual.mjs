// #4068: o Início conta como o Balcão. A lista não traz pedido nem mensagens; quem a regra da fila decide por eles é
// completado (só esses), e a leitura que falha fica com o que a lista diz. Node puro, API falsa no `fetch`.
import assert from 'node:assert/strict'
import { registerHooks } from 'node:module'

registerHooks({
  resolve(especificador, contexto, proximo) {
    if (especificador.startsWith('.') && !/\.[a-z]+$/i.test(especificador)) {
      try { return proximo(especificador + '.js', contexto) } catch { /* cai no original */ }
    }
    return proximo(especificador, contexto)
  },
  load(url, contexto, proximo) {
    if (url.endsWith('/infra/fonteDados.js')) {
      return { format: 'module', shortCircuit: true, source: "export const FONTE_API = true\nexport const API_BASE = ''\n" }
    }
    return proximo(url, contexto)
  },
})
const guarda = new Map([['easystok.sessao', JSON.stringify({ token: 'prova', expiraEm: Date.now() + 3600000, empresa: { id: 'e1' }, usuario: { id: 'u1' } })]])
globalThis.sessionStorage = { getItem: (k) => guarda.get(k) ?? null, setItem: (k, v) => guarda.set(k, v), removeItem: (k) => guarda.delete(k) }

const { lerInboxDoHub } = await import('../src/infra/api/hubApi.js')
const { conversaDaApi } = await import('../src/infra/api/traducaoConversas.js')
const { pedidoDaApi } = await import('../src/infra/api/comandaApi.js')
const { contarPrecisaDeVoce } = await import('../src/dominio/grupoDaFila.js')
const { indicadoresDoHall } = await import('../src/dominio/pulsoDoHall.js')

const H = 3600000
const ha = (horas) => new Date(Date.now() - horas * H).toISOString()
const resumo = (id, horas, extra = {}) => ({
  id, situacao: 'Assumida', canal: 'WhatsApp', contatoNome: id, contatoIdExterno: id, aguardaResposta: false, assumidaPorUsuarioId: 'u1',
  ultimaMensagemEm: ha(horas), ultimaPalavraEm: ha(horas), ultimaMensagemEntradaEm: ha(horas + 1), ...extra,
})
const comPedido = (id, extra) => ({ pedidoId: id, status: 'pago', total: 50, itens: [], requerAprovacao: false, cobranca: null, ...extra })
const entrada = (id, horas, texto) => ({ id, direcao: 'Entrada', autor: 'Cliente', tipoConteudo: 'Texto', texto, enviadaEm: ha(horas) })

const lista = [
  resumo('aprovacao', 30, { pedidoEmAndamentoId: 'p-aprovacao', pedidoStatus: 'aguardando_aprovacao_baba' }),
  resumo('divergente', 30, { pedidoEmAndamentoId: 'p-divergente', pedidoStatus: 'pago' }),
  resumo('normal', 30, { pedidoEmAndamentoId: 'p-normal', pedidoStatus: 'preparando' }),
  resumo('alergia', 30, { aguardaResposta: true, ultimaMensagemEntradaEm: ha(30) }),
  resumo('vencida', 30, { aguardaResposta: true, ultimaMensagemEntradaEm: ha(30) }),
  resumo('esperando', 1, { aguardaResposta: true, ultimaMensagemEntradaEm: ha(1), pedidoEmAndamentoId: 'p-x', pedidoStatus: 'pago' }),
  resumo('respondida', 1),
  resumo('fechada', 30, { situacao: 'Encerrada', pedidoEmAndamentoId: 'p-y' }),
]
const pedidos = {
  aprovacao: comPedido('p-aprovacao', { status: 'aguardando_aprovacao_baba', requerAprovacao: true }),
  divergente: comPedido('p-divergente', { cobranca: { cobrancaId: 'k', provedor: 'MercadoPago', status: 'Paga', valor: 50, valorPago: 10, linkPagamento: 'u', criadaEm: ha(31), pagaEm: ha(30), expiraEm: ha(29) } }),
  normal: comPedido('p-normal', { status: 'preparando' }),
}
const mensagens = {
  alergia: [entrada('m1', 30, 'Sou alérgica a camarão, tem camarão no recheio?')],
  vencida: [entrada('m2', 30, 'Bom dia')],
}
let chamadas = [], quebrado = false
let pendurado = null
globalThis.fetch = async (url, opcoes) => {
  const { pathname } = new URL(String(url), 'http://api.teste')
  chamadas.push(pathname)
  const [, id, parte] = /conversas\/([^/]+)\/(pedido|mensagens)$/.exec(pathname) ?? []
  if (id && quebrado) return new Response(JSON.stringify({ error: { code: 'X', message: 'fora' } }), { status: 500, headers: { 'Content-Type': 'application/json' } })
  if (id === pendurado) return new Promise((_, rejeitar) => opcoes.signal?.addEventListener('abort', () => rejeitar(opcoes.signal.reason), { once: true }))
  const data = !id ? lista : parte === 'pedido' ? pedidos[id] ?? null : mensagens[id] ?? []
  return new Response(JSON.stringify({ data }), { status: 200, headers: { 'Content-Type': 'application/json' } })
}

// O que o Balcão tem na tela: cada conversa com o pedido e as mensagens dela.
const doBalcao = lista.map((r) => ({ ...conversaDaApi(r, mensagens[r.id] ?? [], null), pedido: pedidoDaApi(pedidos[r.id] ?? null) }))
const noBalcao = contarPrecisaDeVoce(doBalcao, Date.now())
assert.equal(noBalcao, 4, 'aprovação, valor diferente, alergia e quem espera há 1 h')

const noInicio = (dados) => indicadoresDoHall({ atendimento: { estado: 'ok', dados } }, ['atendimento'])[0].valor
const completa = await lerInboxDoHub()
assert.equal(noInicio(completa), noBalcao, 'o número do Início é o do Balcão')
assert.equal(completa.parcial, false, 'leu tudo')
const detalhes = chamadas.filter((c) => /\/(pedido|mensagens)$/.test(c)).map((c) => c.split('/').slice(-2).join('/')).sort()
assert.deepEqual(detalhes, ['alergia/mensagens', 'divergente/pedido', 'normal/pedido', 'vencida/mensagens'],
  'só lê o que a lista não decide: quem já espera, quem foi respondida sem pedido e a encerrada não custam leitura')

quebrado = true
chamadas = []
const semDetalhe = await lerInboxDoHub()
assert.equal(noInicio(semDetalhe), 2, 'detalhe fora do ar: vale o que a lista diz (aprovação e espera), sem derrubar o Início')
assert.equal(semDetalhe.parcial, true, 'sem o detalhe não afirma que leu tudo')

// Um detalhe pendurado vence o prazo da etapa e não derruba a contagem (o ciclo manda o sinal dele).
quebrado = false
pendurado = 'divergente'
let relogio
const semResposta = new Promise((_, rejeitar) => { relogio = setTimeout(() => rejeitar(new Error('a contagem ficou presa no detalhe pendurado')), 2000) })
const noPrazo = await Promise.race([lerInboxDoHub(new AbortController().signal, 50), semResposta])
assert.equal(noInicio(noPrazo), noBalcao - 1, 'vale o que já foi lido')
assert.equal(noPrazo.parcial, true, 'cortado pelo prazo: "Nenhuma conversa esperando" seria chute')
clearTimeout(relogio)
pendurado = null

const parada = new AbortController()
parada.abort()
quebrado = false
await assert.rejects(lerInboxDoHub(parada.signal), 'leitura cancelada não vira contagem')

console.log('ok #4068: o Início conta como o Balcão, com pedido e mensagens só de quem precisa')
