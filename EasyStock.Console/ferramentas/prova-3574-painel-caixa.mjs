// Prova da #3574: o painel do Caixa do dia (ritmo por hora, formas de entrada, comparação com os dias anteriores e
// filtros da lista) é conta derivada do mesmo dia da API. A regra que a banca fixou: a soma das barras e das formas é
// igual ao "Entrou" da tabela dos 7 dias (`linhaDoFluxo`), com estorno líquido, sem lançamento estornado e sem
// suprimento ou sangria; a média só divide pelos dias com movimento; o caixa esquecido aberto não compara.
//
// Roda com: node ferramentas/prova-3574-painel-caixa.mjs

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

let ok = 0
const falhas = []
const caso = (nome, fn) => {
  try { fn(); ok++; console.log(`ok  ${nome}`) } catch (erro) { falhas.push(nome); console.log(`FALHA  ${nome}\n      ${String(erro.message).split('\n')[0]}`) }
}

const { caixaDiaDaApi } = await import('../src/infra/api/caixaApi.js')
const caixa = await import('../src/dominio/caixa.js')
const { massaDoCaixa } = await import('./apoio-3574-massa-caixa.mjs')
let painel = {}
try { painel = await import('../src/dominio/painelDoCaixa.js') } catch (erro) { console.log(`FALHA  o domínio do painel carrega\n      ${erro.message.split('\n')[0]}`); falhas.push('carrega') }

const HOJE = '2026-12-01'
const massa = massaDoCaixa(HOJE)
const somarDias = (data, n) => new Date(Date.parse(`${data}T12:00:00Z`) + n * 86400000).toISOString().slice(0, 10)
const hoje = caixaDiaDaApi(massa.dia(HOJE))
const anteriores = [1, 2, 3, 4, 5, 6].map((n) => caixaDiaDaApi(massa.dia(somarDias(HOJE, -n))))
const agora = Date.parse(massa.relogio)
const c = (v) => Math.round(v * 100)

caso('a massa tem estorno, suprimento, sangria, linha sem forma e um dia sem movimento', () => {
  assert.ok(hoje.movimentos.some((m) => m.estornadoEm))
  assert.ok(hoje.movimentos.some((m) => m.categoria === 'Suprimento'))
  assert.ok(hoje.movimentos.some((m) => m.categoria === 'Sangria'))
  assert.ok(anteriores.some((d) => caixa.linhaDoFluxo(d).situacao === 'sem-movimento'))
})

caso('ritmo: a soma das horas é o Entrou da tabela, hoje e em cada dia anterior', () => {
  for (const dia of [hoje, ...anteriores]) {
    const ritmo = painel.ritmoPorHora(dia, [], agora)
    const soma = ritmo.horas.reduce((s, h) => s + c(h.valor), 0)
    assert.equal(soma, c(caixa.linhaDoFluxo(dia).entrou), dia.data)
  }
})

caso('ritmo: o estorno de venda desconta na hora dele (linha negativa da API)', () => {
  const dia = { ...hoje, totalVendas: hoje.totalVendas - 20, linhasExtras: [...hoje.linhasExtras, { em: '2026-12-01T13:30:00Z', tipo: 'estorno', valor: -20, meio: 'pix', origem: 'Venda' }] }
  const ritmo = painel.ritmoPorHora(dia, [], agora)
  assert.equal(ritmo.horas.reduce((s, h) => s + c(h.valor), 0), c(caixa.linhaDoFluxo(dia).entrou))
})

caso('ritmo: o pico é a hora de maior entrada e a última entrada é a mais recente', () => {
  const ritmo = painel.ritmoPorHora(hoje, anteriores, agora)
  const maior = Math.max(...ritmo.horas.map((h) => h.valor))
  assert.equal(ritmo.pico.valor, maior)
  assert.ok(ritmo.ultima && Date.parse(ritmo.ultima.em) <= agora)
})

caso('ritmo: a média por hora divide só pelos dias com movimento', () => {
  const ritmo = painel.ritmoPorHora(hoje, anteriores, agora)
  const comMovimento = anteriores.filter((d) => caixa.diasComMovimento([caixa.linhaDoFluxo(d)]) === 1)
  assert.equal(ritmo.diasDaMedia, comMovimento.length)
  const somaMedia = ritmo.horas.reduce((s, h) => s + c(h.media ?? 0), 0)
  const esperado = comMovimento.reduce((s, d) => s + c(caixa.linhaDoFluxo(d).entrou), 0) / comMovimento.length
  // A média só cobre as horas mostradas; as horas mostradas cobrem o expediente inteiro da massa.
  assert.ok(Math.abs(somaMedia - esperado) <= ritmo.horas.length, `${somaMedia} x ${esperado}`)
})

caso('ritmo: caixa esquecido aberto (sessão de vários dias) não desenha horas', () => {
  const ritmo = painel.ritmoPorHora({ ...hoje, esquecidoAberto: true, abertoDesde: '2026-11-29' }, anteriores, agora)
  assert.equal(ritmo.horas.length, 0)
  assert.equal(ritmo.desde, '2026-11-29')
})

caso('ritmo: dia fechado conta até o fechamento; o que entrou depois fica à parte', () => {
  const fechado = caixaDiaDaApi(massaDoCaixa(HOJE, 'fechado').dia(HOJE))
  const depois = { em: '2026-12-02T01:30:00Z', tipo: 'pagamento', valor: 33, meio: 'pix', origem: 'Pedido' }
  const dia = { ...fechado, posFechamento: 33, linhasExtras: [...fechado.linhasExtras, depois] }
  const ritmo = painel.ritmoPorHora(dia, [], agora)
  assert.equal(ritmo.horas.reduce((s, h) => s + c(h.valor), 0), c(caixa.linhaDoFluxo(dia).entrou))
  assert.equal(ritmo.depoisDoFechamento, 33)
})

caso('formas: somam o Entrou; linha sem forma é fatia própria; movimento sem método é dinheiro', () => {
  const formas = painel.formasDeEntrada(hoje)
  assert.equal(formas.reduce((s, f) => s + c(f.valor), 0), c(caixa.linhaDoFluxo(hoje).entrou))
  assert.ok(formas.some((f) => f.meio === 'sem-forma' && f.rotulo === 'Sem forma de pagamento'))
  const dia = { ...hoje, totalEntradasExtras: hoje.totalEntradasExtras + 10, movimentos: [...hoje.movimentos, { id: 'x', tipo: 'entrada', valor: 10, categoria: 'Encomenda', meio: null, em: '2026-12-01T15:00:00Z' }] }
  const antes = formas.find((f) => f.meio === 'dinheiro').valor
  assert.equal(c(painel.formasDeEntrada(dia).find((f) => f.meio === 'dinheiro').valor), c(antes + 10))
  const partes = formas.reduce((s, f) => s + f.parte, 0)
  assert.ok(Math.abs(partes - 1) < 0.0001)
  assert.deepEqual(formas.map((f) => f.valor), [...formas.map((f) => f.valor)].sort((a, b) => b - a))
})

caso('comparação: hoje aberto compara com a média dos dias com movimento até o mesmo horário', () => {
  const comp = painel.comparacaoDoDia(hoje, anteriores, agora)
  const comMovimento = anteriores.filter((d) => caixa.diasComMovimento([caixa.linhaDoFluxo(d)]) === 1)
  assert.equal(comp.dias, comMovimento.length)
  assert.equal(comp.mesmoHorario, true)
  assert.ok(comp.media > 0)
  assert.equal(comp.texto.includes(`média de ${comMovimento.length} dias`), true, comp.texto)
  assert.ok(['ok', 'perigo', 'neutro'].includes(comp.tom))
})

caso('comparação: sem dia anterior com movimento não inventa média', () => {
  const vazios = anteriores.map((d) => ({ ...d, movimentos: [], linhasExtras: [], totalVendas: 0, totalPagamentosPedidos: 0, totalEntradasExtras: 0, totalSaidasExtras: 0, aberto: false, fechado: false }))
  const comp = painel.comparacaoDoDia(hoje, vazios, agora)
  assert.equal(comp.media, null)
  assert.equal(comp.tom, 'neutro')
})

caso('comparação: caixa esquecido aberto diz desde quando, sem média', () => {
  // A data vem pura do servidor: lida como meia-noite UTC, ela virava o dia anterior (28/11) no fuso da loja.
  const comp = painel.comparacaoDoDia({ ...hoje, esquecidoAberto: true, abertoDesde: '2026-11-29' }, anteriores, agora)
  assert.equal(comp.media, null)
  assert.match(comp.texto, /desde 29\/11/)
})

caso('pagamentos: conta as entradas de pedido e venda e o ticket médio', () => {
  const p = painel.pagamentosDoDia(hoje)
  const linhas = hoje.linhasExtras.filter((l) => l.valor > 0)
  assert.equal(p.quantos, linhas.length)
  assert.equal(c(p.ticketMedio), Math.round(linhas.reduce((s, l) => s + c(l.valor), 0) / linhas.length))
})

caso('saídas: maior categoria sem sangria e sem estornado', () => {
  const s = painel.maiorSaida(hoje)
  assert.ok(s && s.categoria !== 'Sangria' && s.categoria !== 'Entregador')
  // Sem categoria, o adaptador da API repete o tipo: a tela não mostra "saida".
  assert.equal(painel.maiorSaida({ movimentos: [{ tipo: 'saida', valor: 50, categoria: 'saida' }] }).categoria, 'Sem categoria')
})

caso('filtro da lista: tipo, hora e forma combinados', () => {
  const lista = caixa.lancamentosEmOrdem(hoje)
  const todas = painel.filtrarLancamentos(lista, {}, hoje.data)
  assert.equal(todas.length, lista.length)
  const saidas = painel.filtrarLancamentos(lista, { tipo: 'saidas' }, hoje.data)
  assert.ok(saidas.length > 0 && saidas.every((m) => m.tipo === 'saida' || m.valor < 0))
  const pix12 = painel.filtrarLancamentos(lista, { hora: 12, meio: 'pix' }, hoje.data)
  assert.ok(pix12.every((m) => m.meio === 'pix'))
  const contagem = painel.contagemPorTipo(lista)
  assert.equal(contagem.todos, lista.length)
  assert.equal(contagem.entradas + contagem.saidas + contagem.estornados <= lista.length, true)
})

console.log(`\n${ok} ok, ${falhas.length} falha(s)`)
if (falhas.length) process.exit(1)
