// #3537 F6a: o pedido gerado movimenta o caixa certo (a equipe escolhe como recebeu, como no "Marcar pago"),
// aproveita a comanda aberta sem perder linha calada e não promete recibo que a API recusa.
import assert from 'node:assert/strict'
import { readFileSync } from 'node:fs'
import { resolve } from 'node:path'
import { registerHooks } from 'node:module'

registerHooks({
  resolve(spec, contexto, proximo) {
    if (spec.startsWith('.') && !/\.[a-z]+$/i.test(spec)) {
      try { return proximo(spec + '.js', contexto) } catch { /* resolução normal */ }
    }
    return proximo(spec, contexto)
  },
})

const raiz = resolve(import.meta.dirname, '../src')
const ler = (arquivo) => readFileSync(resolve(raiz, arquivo), 'utf8')
const tela = ler('app/NovoPedidoJanela.jsx')
const bloco = ler('features/ficha-cliente/BlocoCobranca.jsx')
const sucesso = ler('features/novo-pedido/PedidoRegistrado.jsx')

const dominio = await import('../src/dominio/novoPedido.js')
const cobranca = await import('../src/dominio/cobranca.js')
const { produtoDaApi } = await import('../src/infra/api/comandaApi.js')
const { criarRegistroDePagamento } = await import('../src/aplicacao/pagamentoDoPedido.js')
const avisos = await import('../src/aplicacao/novoPedidoAvisos.js')

const falhas = []
let testes = 0
const confere = async (nome, prova) => {
  testes += 1
  try { await prova() } catch (erro) { falhas.push(`${nome}: ${String(erro.message).split('\n')[0]}`) }
}

// 1. Como recebeu: mesmas formas, mesma regra e mesmo preenchimento do "Marcar pago"; nada é escolhido às escondidas.
const formas = { carregando: false, erro: null, opcoes: ['dinheiro', 'pix', 'debito', 'credito'].map((valor) => ({ valor, rotulo: valor })) }
await confere('só vale forma ativa, com a lista lida', () => {
  assert.equal(cobranca.metodoDaBaixaValido(formas, 'dinheiro'), true)
  assert.equal(cobranca.metodoDaBaixaValido(formas, ''), false, 'sem escolha não registra')
  assert.equal(cobranca.metodoDaBaixaValido(formas, 'maquininha'), false, 'maquininha não é forma da baixa')
  assert.equal(cobranca.metodoDaBaixaValido({ ...formas, carregando: true }, 'pix'), false)
  assert.equal(cobranca.metodoDaBaixaValido({ ...formas, erro: 'falhou' }, 'pix'), false)
})
await confere('preenchimento é o do "Marcar pago"', () => {
  for (const meio of [null, 'maquininha', 'vale-refeicao', 'cartao-link']) assert.equal(cobranca.metodoDaCobranca({ meio }), '', String(meio))
  assert.equal(cobranca.metodoDaCobranca({ meio: 'dinheiro-entrega' }), 'dinheiro')
})
for (const metodo of ['dinheiro', 'pix', 'debito', 'credito']) {
  await confere(`o método escolhido (${metodo}) chega no POST do pagamento`, async () => {
    const enviados = []
    globalThis.fetch = async (url, opcoes = {}) => {
      enviados.push({ url: String(url), verbo: opcoes.method ?? 'GET', corpo: opcoes.body ? JSON.parse(opcoes.body) : null })
      return new Response('{}', { status: 200, headers: { 'content-type': 'application/json' } })
    }
    const pedido = { pedidoId: 'p1', statusApi: 'aguardando', totalApi: 30, totalPagoApi: 0, pagamentos: [], cobranca: null }
    const r = await avisos.receberAgora({ pedidoId: 'p1', lerPedido: async () => pedido, registrar: criarRegistroDePagamento(), metodo })
    assert.equal(r.estado, 'pago', r.mensagem)
    const posts = enviados.filter((e) => e.verbo === 'POST' && e.url.endsWith('/api/pedidos/p1/pagamentos'))
    assert.equal(posts.length, 1, 'um POST de pagamento')
    assert.equal(posts[0].corpo.metodo, metodo)
    assert.equal(posts[0].corpo.valor, 30)
  })
}
await confere('a tela escolhe o método com o campo do "Marcar pago" e o leva à baixa e à repetição', () => {
  assert.doesNotMatch(tela, /metodo: meioDoPedido\(/, 'sem método fixo na baixa')
  assert.match(tela, /useMetodosPagamento\(\)/)
  assert.match(tela, /<CampoComoRecebeu formas=\{formas\} value=\{formaRecebida\}/)
  assert.match(tela, /recebeAgora && !metodoDaBaixaValido\(formas, formaRecebida\)/, 'sem forma o Registrar fica bloqueado')
  assert.match(tela, /receberPagoAgora\(pedidoId, formaRecebida\)/)
  assert.match(tela, /receberPagoAgora\(registrado\.pedidoId, registrado\.metodoRecebido\)/)
  assert.match(bloco, /<CampoComoRecebeu formas=\{formas\} value=\{metodo\}/, 'o "Marcar pago" usa o mesmo campo')
  assert.match(bloco, /metodoDaBaixaValido\(formas, metodo\)/)
})

// 2. Comanda aberta: a identidade da API (cardapioItemId e variacaoId) é a do cardápio da comanda; o que não casa aparece.
const porcao = (id) => ({ id, rotulo: id, preco: 10, disponivel: true, padrao: id === 'p500' })
const cardapio = [
  produtoDaApi({ id: 'bolo', nome: 'Bolo', precoCentavos: 1000 }),
  produtoDaApi({ id: 'lasanha', nome: 'Lasanha', precoCentavos: 3000 }, [porcao('p500'), porcao('p900')]),
]
const linha = (cardapioItemId, variacaoId, nome, qtd = 1, observacao = null) => ({ cardapioItemId, variacaoId, nome, qtd, preco: 10, observacao })
await confere('prato e porção que existem entram com o mesmo sku do cardápio', () => {
  const r = dominio.separarLinhasDaComanda({ selecao: [linha('bolo', null, 'Bolo', 2, 'sem noz'), linha('lasanha', 'p900', 'Lasanha')] }, cardapio)
  assert.deepEqual(r.dentro, [{ sku: 'bolo', qtd: 2, obs: 'sem noz' }, { sku: 'lasanha~p900', qtd: 1, obs: '' }])
  assert.deepEqual(r.fora, [])
})
await confere('prato fora, porção que saiu e porção não informada ficam de fora, com nome e quantidade', () => {
  const r = dominio.separarLinhasDaComanda({ selecao: [
    linha('nhoque', null, 'Nhoque', 3), linha('lasanha', 'p300', 'Lasanha'), linha('lasanha', null, 'Lasanha', 2), linha('bolo', null, 'Bolo'),
  ] }, cardapio)
  assert.deepEqual(r.dentro.map((l) => l.sku), ['bolo'], 'nunca troca a porção por outra')
  assert.deepEqual(r.fora.map((l) => `${l.qtd} ${l.nome}`), ['3 Nhoque', '1 Lasanha', '2 Lasanha'])
  const texto = dominio.textoDasLinhasDeFora(r.fora)
  for (const trecho of ['3× Nhoque', '1× Lasanha', '2× Lasanha']) assert.ok(texto.includes(trecho), trecho)
  assert.doesNotMatch(texto, /—/)
})
await confere('a tela soma o que casa, mostra o resto e espera o cardápio', () => {
  assert.match(tela, /separarLinhasDaComanda\(c, cardapio\)/)
  assert.match(tela, /textoDasLinhasDeFora\(fora\)/)
  assert.match(tela, /disabled=\{!cardapioPronto\(cardapio\)\}[^\n]*usarComanda\(c\)/)
})

// 3. Aviso: Pix direto só existe depois do pedido criado; recibo só nas formas sem link e com o celular do cadastro.
await confere('o Novo pedido não oferece Pix direto', () => {
  assert.deepEqual(cobranca.meiosDaEscolha([{ id: 'pix' }], { pixDireto: true, pedidoCriado: false }), [{ id: 'pix' }])
})
await confere('recibo prometido só onde a API não tem cobrança online pendente', () => {
  for (const meio of [null, 'pix', 'cartao-link', 'maquininha', 'dinheiro-entrega', 'vale-refeicao']) {
    const aviso = dominio.avisoAoCliente({ avisar: true, telefone: '11982254398', meio })
    assert.equal(Boolean(aviso.recibo), cobranca.MEIOS_NA_ENTREGA.has(meio), String(meio))
    assert.equal(aviso.enviarAoCliente, !cobranca.MEIOS_NA_ENTREGA.has(meio), String(meio))
  }
})
await confere('só o número do WhatsApp não promete recibo (a API recusa com sem_celular)', () => {
  const base = { avisar: true, canal: 'WhatsApp', telefoneCanal: '5511982254398' }
  for (const caso of [{ meio: 'maquininha' }, { meio: 'dinheiro-entrega' }, { meio: 'pix', pagoAgora: true }]) {
    const aviso = dominio.avisoAoCliente({ ...base, ...caso })
    assert.equal(aviso.recibo, null, caso.meio)
    assert.equal(aviso.motivo, dominio.SEM_CELULAR_NO_CADASTRO, caso.meio)
  }
  assert.equal(dominio.avisoAoCliente({ ...base, meio: 'pix' }).enviarAoCliente, true, 'o link segue pela conversa')
})
await confere('o motivo aparece antes de gerar e na tela de sucesso', () => {
  assert.match(tela, /!semCelular && !semCliente && aviso\.motivo &&/)
  assert.match(tela, /motivoDoAviso: aviso\.motivo/)
  assert.match(sucesso, /registrado\.motivoDoAviso \?\? 'A cliente não será avisada\.'/)
})

if (falhas.length > 0) {
  console.error(`prova-3537-f6a: ${falhas.length} de ${testes} falharam\n- ${falhas.join('\n- ')}`)
  process.exit(1)
}
console.log(`prova-3537-f6a: ${testes} ok`)
