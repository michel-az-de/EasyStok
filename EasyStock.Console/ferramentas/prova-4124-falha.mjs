/* eslint-disable no-console */
// Prova da #4124: toda falha diz primeiro o que não aconteceu, e a gravação sem confirmação nunca afirma que
// não gravou. Cobre `dominio/falha.js` e o que `infra/api/cliente.js` entrega a ele.
//
//   node ferramentas/prova-4124-falha.mjs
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

const { falhaDeLeitura, falhaDeEscrita, saidaDaFalha, CONTINUA_AQUI } = await import('../src/dominio/falha.js')
const { fraseDaFalhaDeLeitura } = await import('../src/dominio/conexaoIfood.js')
const { chamarApi } = await import('../src/infra/api/cliente.js')
const { colherPaginas } = await import('../src/aplicacao/colherPaginas.js')
const { impressaoDoPedido, impressaoDoResumo } = await import('../src/aplicacao/impressos.js')

const erroDa = async (resposta, metodo = 'GET') => {
  globalThis.fetch = async () => { if (!resposta) throw new TypeError('Failed to fetch'); return resposta }
  return chamarApi('/api/prova', { autenticado: false, metodo }).then(() => assert.fail('a chamada deveria falhar'), (erro) => erro)
}
const corpo = (status, dados) => new Response(JSON.stringify(dados), { status })
// Os corpos do GlobalExceptionHandler.cs, como a API os manda em produção.
const interno = () => corpo(500, { error: { code: 'INTERNAL_ERROR', message: 'Erro interno do servidor', detail: 'Ocorreu um erro inesperado. Use o CorrelationId para rastreamento.' } })
const sumiu = () => corpo(404, { error: { code: 'NOT_FOUND', message: 'Recurso nao encontrado', detail: 'Pedido não encontrado.' } })
const pagina = (status) => new Response('<html><body>Bad Gateway</body></html>', { status })

const casos = [
  ['leitura com erro interno diz só o que não carregou', async () => {
    const e = await erroDa(interno())
    assert.equal(e.status, 500)
    assert.equal(falhaDeLeitura('Os pedidos não carregaram.', e), 'Os pedidos não carregaram.')
    assert.equal(falhaDeLeitura('Os pedidos não carregaram.', e.message), 'Os pedidos não carregaram.', 'aceita também só a frase')
    assert.equal(falhaDeLeitura('Os pedidos não carregaram.', undefined), 'Os pedidos não carregaram.')
  }],
  ['o erro interno não chega cru à tela, e na gravação não manda repetir às cegas', async () => {
    assert.equal((await erroDa(interno())).message, 'Não deu certo. Tente de novo.')
    assert.equal((await erroDa(interno(), 'POST')).message, 'Não deu certo. Confira antes de repetir.')
  }],
  ['o motivo útil da API continua inteiro', async () => {
    assert.equal((await erroDa(corpo(500, { error: { code: 'X', message: 'Falha ao gravar' } }))).message, 'Falha ao gravar')
    const e = await erroDa(corpo(409, { error: { code: 'C', message: 'Conflito de concorrência', detail: 'O pedido mudou. Atualize a lista.' } }))
    assert.equal(falhaDeLeitura('O pedido não abriu.', e), 'O pedido não abriu. O pedido mudou. Atualize a lista.')
  }],
  ['o motivo que a API manda sem ponto não cola na frase seguinte', async () => {
    const negado = await erroDa(corpo(403, { error: { code: 'FORBIDDEN', message: 'Acesso negado', detail: 'Só a gerência vê o financeiro' } }))
    assert.equal(falhaDeLeitura('A conta não abriu.', negado), 'A conta não abriu. Só a gerência vê o financeiro. Peça a quem administra a loja.')
    assert.equal(falhaDeEscrita('A conta não foi salva.', { status: 422, message: 'Valor acima do limite' }, { fica: CONTINUA_AQUI }), `A conta não foi salva. Valor acima do limite. ${CONTINUA_AQUI}`)
    assert.equal(falhaDeLeitura('A conta não abriu.', { status: 409, message: 'Conta fechada!' }), 'A conta não abriu. Conta fechada!')
  }],
  ['o que sumiu diz o motivo da API e pede a lista nova', async () => {
    const e = await erroDa(sumiu())
    assert.equal(falhaDeLeitura('O pedido não abriu.', e), 'O pedido não abriu. Pedido não encontrado.')
    assert.equal(saidaDaFalha(e), 'atualizar')
    assert.equal(falhaDeLeitura('O pedido não abriu.', await erroDa(corpo(404, {}))), 'O pedido não abriu.', '"Não encontrado." sozinho não acrescenta')
  }],
  ['o 404 sem detalhe não leva a palavra "Recurso" à tela', async () => {
    const e = await erroDa(corpo(404, { error: { code: 'NOT_FOUND', message: 'Recurso não encontrado.' } }))
    assert.equal(e.message, 'Não encontrado.')
    assert.equal(e.status, 404)
    assert.equal(falhaDeLeitura('O pedido não abriu.', e), 'O pedido não abriu.')
  }],
  ['leitura feita por POST não manda conferir antes de repetir', async () => {
    const e = await erroDa(pagina(504), 'POST')
    assert.equal(e.message, 'Não houve resposta. Confira antes de repetir.')
    assert.equal(falhaDeLeitura('A prévia do papel não carregou.', e), 'A prévia do papel não carregou.')
  }],
  ['a planilha que não junta as páginas diz que não foi gerada, com o motivo útil', async () => {
    const colher = async (e) => colherPaginas(async () => { throw e }).then(() => assert.fail('deveria falhar'), (erro) => erro.message)
    assert.equal(await colher(await erroDa(interno())), 'A planilha não foi gerada.')
    assert.equal(await colher(await erroDa(null)), 'A planilha não foi gerada. Sem conexão com o EasyStok.')
  }],
  ['a prévia do papel diz o que não carregou, no pedido e no resumo do atendimento', async () => {
    const previa = async (impressao) => impressao.obterPrevia({ documento: 'cozinha', modelo: 'a4' }, new AbortController().signal).then(() => assert.fail('deveria falhar'), (erro) => erro.message)
    globalThis.fetch = async () => interno()
    assert.equal(await previa(impressaoDoPedido('p1')), 'A prévia do papel não carregou.')
    assert.equal(await previa(impressaoDoResumo({})), 'A prévia do papel não carregou.')
    globalThis.fetch = async () => sumiu()
    assert.equal(await previa(impressaoDoPedido('p1')), 'A prévia do papel não carregou. Pedido não encontrado.')
  }],
  ['sem permissão diz a quem pedir e não oferece repetir', async () => {
    const e = await erroDa(corpo(403, null))
    assert.equal(falhaDeLeitura('O extrato não carregou.', e), 'O extrato não carregou. Seu usuário não tem permissão para isso. Peça a quem administra a loja.')
    assert.equal(falhaDeEscrita('A tag não foi salva.', e, { fica: CONTINUA_AQUI }), 'A tag não foi salva. Seu usuário não tem permissão para isso. Peça a quem administra a loja.')
    assert.equal(saidaDaFalha(e), null)
    for (const outro of [await erroDa(interno()), await erroDa(null), 'frase solta', undefined]) assert.equal(saidaDaFalha(outro), 'repetir')
  }],
  ['502, 503 e 504 sem corpo da API dizem que o EasyStok não respondeu', async () => {
    for (const status of [502, 503, 504]) {
      const leitura = await erroDa(pagina(status))
      assert.equal(leitura.message, 'O EasyStok não respondeu.', String(status))
      assert.equal(leitura.status, status)
      assert.equal((await erroDa(pagina(status), 'POST')).message, 'Não houve resposta. Confira antes de repetir.', String(status))
    }
  }],
  ['502 que a própria API mandou guarda a frase do canal', async () => {
    assert.equal((await erroDa(corpo(502, { error: { code: 'CANAL', message: 'O WhatsApp recusou o envio.' } }))).message, 'O WhatsApp recusou o envio.')
    assert.equal((await erroDa(corpo(502, { error: { code: 'CANAL' } }))).message, 'O canal não respondeu. Tente de novo.')
  }],
  ['gravação recusada diz o que não foi feito, o motivo e o que continua na tela', async () => {
    const e = await erroDa(corpo(400, { error: { code: 'V', message: 'Informe o vencimento.' } }), 'POST')
    assert.equal(falhaDeEscrita('A conta não foi salva.', e, { fica: CONTINUA_AQUI }), 'A conta não foi salva. Informe o vencimento. O que você digitou continua aqui.')
    assert.equal(falhaDeEscrita('A conta não foi salva.', e), 'A conta não foi salva. Informe o vencimento.')
    assert.equal(falhaDeEscrita('O cadastro não foi salvo.', new Error('Reabra o cadastro.')), 'O cadastro não foi salvo. Reabra o cadastro.', 'recusa da própria tela não vira dúvida')
  }],
  ['gravação sem confirmação nunca afirma que não gravou', async () => {
    const duvida = 'Não deu para saber se a conta foi salva. Confira antes de repetir.'
    for (const [nome, resposta] of [['erro interno', interno()], ['fora do ar', pagina(502)]]) {
      assert.equal(falhaDeEscrita('A conta não foi salva.', await erroDa(resposta, 'POST'), { fica: CONTINUA_AQUI }), duvida, nome)
    }
    assert.equal(falhaDeEscrita('A conta não foi salva.', await erroDa(null, 'POST')), `Sem conexão com o EasyStok. ${duvida}`)
    assert.equal(falhaDeEscrita('A conta não foi salva.', { status: 0, codigo: 'SEM_RESPOSTA', message: 'Não houve resposta. Confira antes de repetir.' }), duvida)
  }],
  ['sem confirmação e sem chave, a frase diz onde conferir', async () => {
    const semResposta = await erroDa(interno(), 'POST')
    assert.equal(falhaDeEscrita('O lançamento não foi salvo.', semResposta, { fica: CONTINUA_AQUI, onde: 'em Lançamentos' }), 'Não deu para saber se o lançamento foi salvo. Confira em Lançamentos antes de repetir.')
    assert.equal(falhaDeEscrita('O cadastro não foi salvo.', semResposta, { comChave: true, onde: 'na lista' }), 'Não deu para saber se o cadastro foi salvo. Pode tentar de novo: não vai duplicar.', 'com chave não há o que conferir')
    const recusada = await erroDa(corpo(400, { error: { code: 'V', message: 'Informe o valor.' } }), 'POST')
    assert.equal(falhaDeEscrita('O lançamento não foi salvo.', recusada, { onde: 'em Lançamentos' }), 'O lançamento não foi salvo. Informe o valor.', 'recusa não manda conferir')
  }],
  ['com chave de idempotência, repetir é seguro e a frase diz isso', async () => {
    assert.equal(falhaDeEscrita('O cadastro não foi salvo.', await erroDa(interno(), 'POST'), { comChave: true }), 'Não deu para saber se o cadastro foi salvo. Pode tentar de novo: não vai duplicar.')
    const emVoo = await erroDa(corpo(409, { error: { code: 'IDEMPOTENCY_IN_FLIGHT', message: 'Request with this key is in flight' } }), 'POST')
    assert.equal(falhaDeEscrita('O cadastro não foi salvo.', emVoo, { comChave: true }), 'O envio anterior ainda não terminou. Espere um pouco e tente de novo.')
    const outroCorpo = await erroDa(corpo(422, { error: { code: 'IDEMPOTENCY_PAYLOAD_MISMATCH', message: 'A chave de idempotencia ja foi usada com um corpo diferente. Gere uma nova chave para esta operacao.' } }), 'POST')
    assert.equal(falhaDeEscrita('O cadastro não foi salvo.', outroCorpo, { comChave: true }), 'O envio anterior já foi salvo com outros dados. Feche e confira antes de criar outro.')
  }],
  ['o cartão do iFood usa a mesma regra', async () => {
    assert.equal(fraseDaFalhaDeLeitura('Não deu certo. Tente de novo.'), 'Não foi possível ler a conexão com o iFood.')
    assert.equal(fraseDaFalhaDeLeitura('Sem conexão com o EasyStok.'), 'Não foi possível ler a conexão com o iFood. Sem conexão com o EasyStok.')
  }],
]
let falhas = 0
for (const [nome, caso] of casos) {
  try { await caso(); console.log(`ok    ${nome}`) } catch (erro) { falhas += 1; console.log(`FALHA ${nome}\n      ${String(erro.message).split('\n').filter(Boolean).slice(0, 4).join(' | ')}`) }
}
if (falhas) process.exit(1)
console.log(`${casos.length} casos ok`)
