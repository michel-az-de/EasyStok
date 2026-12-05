// #3537 F6c: comanda usada de novo não dobra, Pago agora sem baixa não afirma produção, o celular digitado na tela vale
// para o aviso e item fora do cardápio de hoje não entra calado no pedido.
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
const sucesso = ler('features/novo-pedido/PedidoRegistrado.jsx')

const dominio = await import('../src/dominio/novoPedido.js')
const janelas = await import('../src/aplicacao/janelaDoPedido.js')
const { comItem } = await import('../src/dominio/pedido.js')
const { disponivelHoje, porcaoDoToque } = await import('../src/dominio/cardapio.js')
const { avisarReciboDoPedido } = await import('../src/aplicacao/novoPedidoAvisos.js')

const falhas = []
let testes = 0
const confere = async (nome, prova) => {
  testes += 1
  try { await prova() } catch (erro) { falhas.push(`${nome}: ${String(erro.message).split('\n')[0]}`) }
}

const porcao = (id, rotulo, disponivel = true, padrao = false) => ({ id, rotulo, preco: 30, disponivel, padrao })
const cardapio = [
  { sku: 'bolo', nome: 'Bolo', preco: 10, disponivelHoje: true },
  { sku: 'nhoque', nome: 'Nhoque', preco: 20, disponivelHoje: false },
  { sku: 'lasanha', nome: 'Lasanha', preco: 30, disponivelHoje: true, porcoes: [porcao('p500', '500 g', true, true), porcao('p900', '900 g', false)] },
]
const escolhida = (cardapioItemId, variacaoId, nome, qtd = 1, observacao = null) => ({ cardapioItemId, variacaoId, nome, qtd, preco: 10, observacao })
const comanda = { linkId: 'l1', selecao: [escolhida('bolo', null, 'Bolo', 2, 'sem noz'), escolhida('lasanha', 'p500', 'Lasanha')] }
const janela = { conversaId: 'c1', clienteId: 'k1', nome: 'Ana' }

// A montagem como o Provider a guarda: o "+" usa a mesma regra de linha do reducer (`comItem`).
function montagem(itens = []) {
  const m = { pedido: { itens } }
  m.acoes = { adicionarItem: (_id, item, qtd = 1, obs = '') => { m.pedido = comItem(m.pedido, item.sku, { qtd, obs }) } }
  return m
}
// O mesmo caminho do botão "Usar esta comanda".
function usar(m, aberta = comanda) {
  const { dentro, fora } = dominio.separarLinhasDaComanda(aberta, cardapio)
  const { somar, aviso } = dominio.repartirComanda(dentro, m.pedido.itens, cardapio)
  janelas.remontarNaJanela(m.acoes, janela, somar, cardapio)
  return { fora, aviso }
}
const quantidades = (m) => m.pedido.itens.map((l) => `${l.qtd} ${l.sku} ${l.obs}`.trim()).sort()
const NA_COMANDA = ['1 lasanha~p500', '2 bolo sem noz']

// 1. Comanda usada de novo.
await confere('reabrir com a montagem na conversa e usar de novo não dobra', () => {
  const m = montagem()
  assert.equal(usar(m).aviso, null, 'a primeira vez soma sem aviso')
  assert.deepEqual(quantidades(m), NA_COMANDA)
  const { aviso } = usar(m)
  assert.deepEqual(quantidades(m), NA_COMANDA)
  assert.match(aviso, /não entrou de novo: 2× Bolo \(sem noz\), 1× Lasanha · 500 g\./)
})
await confere('reabrir pelo rascunho guardado e usar de novo não dobra', () => {
  const antes = montagem()
  usar(antes)
  const volta = janelas.restaurarRascunho(janelas.rascunhoDaMontagem(janela, antes.pedido, 'revisar', cardapio), cardapio)
  const depois = montagem()
  janelas.remontarNaJanela(depois.acoes, janela, volta.itens, cardapio)
  usar(depois)
  assert.deepEqual(quantidades(depois), NA_COMANDA)
})
await confere('só entra o que falta; observação diferente não duplica o prato e é avisada', () => {
  const m = montagem([{ sku: 'bolo', qtd: 1, obs: 'sem açúcar' }])
  const { aviso } = usar(m)
  assert.deepEqual(quantidades(m), ['1 bolo sem açúcar', '1 bolo sem noz', '1 lasanha~p500'])
  assert.match(aviso, /1× Bolo \(sem noz\)/)
  assert.match(aviso, /Confira a observação/)
  usar(m)
  assert.deepEqual(quantidades(m), ['1 bolo sem açúcar', '1 bolo sem noz', '1 lasanha~p500'])
})
await confere('a tela usa a conta do que falta', () => {
  assert.match(tela, /repartirComanda\(dentro, itens, cardapio\)/)
  assert.match(tela, /remontarNaJanela\(acoes, janela, somar, cardapio\)/)
})

// 2. Destino na cozinha com o Pago agora.
await confere('Pago agora sem a baixa confirmada não afirma produção', () => {
  assert.equal(dominio.destinoNaCozinha({ pagoAgora: true, baixaPendente: true, meio: 'maquininha', hoje: '2026-11-30', amanha: '2026-12-01' }), 'a_confirmar')
  assert.equal(dominio.destinoNaCozinha({ pagoAgora: true, baixaPendente: false, meio: 'maquininha', hoje: '2026-11-30', amanha: '2026-12-01' }), 'producao')
})
await confere('a tela de sucesso só afirma o destino com a baixa e diz o que falta', () => {
  assert.match(sucesso, /baixaPendente: pagoAgora && !pago/)
  assert.match(sucesso, /a_confirmar: 'Falta confirmar o pagamento'/)
  assert.match(sucesso, /Com o pagamento confirmado, o pedido entra na produção\./)
})

// 3. Celular digitado no formulário e salvo na geração.
const semCelularNaConversa = { canal: 'Instagram', cliente: {} }
const aviso = (conversa, extra) => dominio.avisoAoCliente({ avisar: true, telefone: conversa.cliente.telefone, canal: conversa.canal, meio: 'maquininha', ...extra })
await confere('celular digitado na tela vale para o aviso e o recibo', () => {
  const c = dominio.conversaComCelularDaTela(semCelularNaConversa, { visto: { telefone: '' }, tela: { telefone: '(11) 98225-4398' } })
  assert.equal(janelas.avisoSemCelular(c, true), null, 'a caixa de avisar fica habilitada')
  assert.equal(aviso(c).recibo, 'depois_de_gerar')
  assert.equal(aviso(c, { pagoAgora: true }).recibo, 'depois_de_pagar')
  assert.equal(aviso(c, { meio: 'pix' }).enviarAoCliente, true)
})
await confere('celular incompleto ou apagado na tela não promete recibo', () => {
  const comCelular = { canal: 'Instagram', cliente: { telefone: '11982254398' } }
  for (const digitado of ['', '(11) 98']) {
    const c = dominio.conversaComCelularDaTela(comCelular, { visto: { telefone: '11982254398' }, tela: { telefone: digitado } })
    assert.equal(aviso(c).motivo, dominio.SEM_CELULAR, `digitado "${digitado}"`)
  }
})
await confere('sem digitar vale o celular da conversa ou o do cadastro lido', () => {
  const lido = { visto: { telefone: '11982254398' }, tela: { telefone: '(11) 98225-4398' } }
  assert.equal(aviso(dominio.conversaComCelularDaTela(semCelularNaConversa, lido)).recibo, 'depois_de_gerar')
  assert.equal(aviso(dominio.conversaComCelularDaTela({ cliente: { telefone: '11982254398' } }, { visto: null, tela: null })).recibo, 'depois_de_gerar')
})
await confere('o cadastro é salvo antes de gerar e antes do recibo; sem salvar, nada sai', async () => {
  const eventos = []
  const acoes = { gerarPedido: async () => { eventos.push('gerou'); return { pedidoId: 'p1' } } }
  await janelas.registrarDaJanela({ acoes, janela, antesDeGerar: async () => { eventos.push('salvou'); return { ok: true } } })
  await avisarReciboDoPedido('p1', async () => { eventos.push('recibo'); return { situacao: 'enviado' } })
  assert.deepEqual(eventos, ['salvou', 'gerou', 'recibo'])
  const recusado = await janelas.registrarDaJanela({ acoes, janela, antesDeGerar: async () => ({ erro: 'não salvou' }) })
  assert.equal(recusado.erro, 'não salvou')
  assert.equal(eventos.length, 3)
})
await confere('a tela leva o celular digitado à caixa, ao aviso e salva antes de gerar', () => {
  assert.match(tela, /conversaComCelularDaTela\(conversa, cadastro\)/)
  assert.match(tela, /avisoSemCelular\(conversaDoAviso, true\)/)
  assert.match(tela, /telefone: conversaDoAviso\.cliente\?\.telefone/)
  assert.match(tela, /antesDeGerar: cadastro\.salvar/)
})

// 4. Disponibilidade de hoje.
await confere('comanda: prato e porção desligados hoje ficam de fora, com o motivo', () => {
  const m = montagem()
  const { fora } = usar(m, { selecao: [escolhida('nhoque', null, 'Nhoque', 3), escolhida('lasanha', 'p900', 'Lasanha'), escolhida('bolo', null, 'Bolo')] })
  assert.deepEqual(quantidades(m), ['1 bolo'])
  const texto = dominio.textoDasLinhasDeFora(fora)
  assert.match(texto, /fora do cardápio de hoje: 3× Nhoque, 1× Lasanha\./)
  assert.doesNotMatch(texto, /some pelo cardápio|—/)
})
const { situacaoDoItem } = await import('../src/dominio/cardapio.js')
await confere('seletor: prato desligado aparece e não entra, e o toque só pega porção de hoje', () => {
  assert.deepEqual(cardapio.filter((i) => disponivelHoje(i)).map((i) => i.sku), ['bolo', 'lasanha'])
  assert.equal(porcaoDoToque(cardapio[2]).id, 'p500')
  assert.equal(porcaoDoToque({ porcoes: [porcao('p900', '900 g', false, true)] }), null)
  // #3537 F4c: o prato fora de hoje fica visível no cardápio de escolha (#3536), com os controles desligados.
  assert.equal(situacaoDoItem(cardapio.find((i) => i.sku === 'nhoque')).vendavel, false)
  assert.match(tela, /<EscolhaDoCardapio variante="cartao" pedido=\{pedido\} aoEscolher=\{somarDoCardapio\}/)
  const escolha = ler('features/cardapio/EscolhaDoCardapio.jsx')
  assert.match(escolha, /disabled=\{!situacao\.vendavel \|\| !doToque \|\| travada \|\| semDestino\}/)
  assert.match(escolha, /disabled=\{!situacao\.vendavel \|\| !p\.disponivel \|\| travada \|\| semDestino\}/)
})
await confere('pedido com item fora de hoje barra o Registrar e diz qual', () => {
  const itens = ['nhoque', 'lasanha~p900', 'lasanha~p300', 'bolo', 'lasanha~p500'].map((sku) => ({ sku, qtd: 1 }))
  const nomes = dominio.nomesForaDeHoje(itens, cardapio)
  assert.deepEqual(nomes, ['Nhoque', 'Lasanha · 900 g', 'Lasanha'])
  const motivo = janelas.motivoDeBloqueio({ passo: 'revisar', itens, pedido: { janela: 'j', meio: 'pix' }, foraDeHoje: nomes })
  assert.equal(motivo, 'Tire do pedido o que está fora do cardápio de hoje: Nhoque, Lasanha · 900 g, Lasanha')
  assert.deepEqual(dominio.nomesForaDeHoje(itens, []), [], 'sem cardápio carregado não acusa nada')
  assert.match(tela, /foraDeHoje: nomesForaDeHoje\(itens, cardapio\)/)
})
await confere('rascunho com porção que saiu avisa em vez de somar outra', () => {
  const volta = janelas.restaurarRascunho({ itens: [{ sku: 'lasanha~p300', qtd: 1, obs: '', nome: 'Lasanha · 300 g' }] }, cardapio)
  assert.deepEqual(volta.itens, [])
  assert.equal(volta.avisos.length, 1)
})

if (falhas.length > 0) {
  console.error(`FALHA prova-3537-f6c-pedido: ${falhas.length} de ${testes}\n- ${falhas.join('\n- ')}`)
  process.exit(1)
}
console.log(`ok prova-3537-f6c-pedido: ${testes} casos`)
