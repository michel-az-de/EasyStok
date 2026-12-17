// Prova da F1.6 (#3862): o que o iFood vai repassar aparece no caixa, mas nunca entra na gaveta.
// Roda com: node ferramentas/prova-3862-ifood-no-caixa.mjs
import { registerHooks } from 'node:module'
import { readFileSync } from 'node:fs'
import assert from 'node:assert/strict'

registerHooks({
  resolve(especificador, contexto, proximo) {
    if (especificador.startsWith('.') && !/\.[a-z]+$/i.test(especificador)) {
      try { return proximo(especificador + '.js', contexto) } catch { /* cai no original */ }
    }
    return proximo(especificador, contexto)
  },
})

const ler = (caminho) => readFileSync(new URL(`../src/${caminho}`, import.meta.url), 'utf8')
let ok = 0
const falhas = []
const caso = (nome, fn) => {
  try { fn(); ok++; console.log(`ok  ${nome}`) } catch (erro) { falhas.push(nome); console.log(`FALHA  ${nome}\n      ${String(erro.message).split('\n')[0]}`) }
}

const caixa = await import('../src/dominio/caixa.js')
const { caixaDiaDaApi } = await import('../src/infra/api/caixaApi.js')

const diaBase = {
  data: '2026-12-17', saldoInicial: 100, totalVendas: 0, totalEntradasExtras: 0, totalSaidasExtras: 0,
  totalPagamentosPedidos: 19, saldoEsperado: 119, movimentos: [], linhasExtras: [{ valor: 19, meio: 'pix' }],
}

caso('API: aReceberIfood chega ao dia', () => assert.equal(caixaDiaDaApi({ ...diaBase, aReceberIfood: 42.5 }).aReceberIfood, 42.5))
caso('API antiga sem o campo vira 0', () => assert.equal(caixaDiaDaApi(diaBase).aReceberIfood, 0))
caso('o método ifood se chama "iFood"', () => assert.equal(caixa.nomeDoMetodoCaixa('ifood'), 'iFood'))
caso('ifood não é método de lançamento manual', () => assert.ok(!caixa.METODOS_CAIXA.includes('ifood')))
caso('ifood nunca entra na gaveta nem em Pix e cartão', () => {
  const sem = caixa.gavetaDoDia(diaBase)
  const com = caixa.gavetaDoDia({ ...diaBase, linhasExtras: [...diaBase.linhasExtras, { valor: 80, meio: 'ifood' }], movimentos: [{ tipo: 'entrada', valor: 30, meio: 'ifood' }] })
  assert.deepEqual(com, sem)
})
caso('linhasAReceber: só aparece quando maior que zero', () => {
  assert.deepEqual(caixa.linhasAReceber({ aReceberIfood: 0 }), [])
  assert.deepEqual(caixa.linhasAReceber({}), [])
  assert.deepEqual(caixa.linhasAReceber({ aReceberIfood: 42.5 }), [{ rotulo: caixa.ROTULO_A_RECEBER_DO_IFOOD, valor: 42.5 }])
})
caso('o resumo do dia expõe a linha fora das duas contas (que seguem fechando no total)', () => {
  const dia = { ...diaBase, aReceberIfood: 42.5 }
  const { lugar, origem, aReceber } = caixa.resumoEmDuasContas(dia, caixa.gavetaDoDia(dia))
  assert.deepEqual(aReceber, [{ rotulo: caixa.ROTULO_A_RECEBER_DO_IFOOD, valor: 42.5 }])
  assert.ok(!lugar.some((l) => /iFood/.test(l.rotulo)) && !origem.some((l) => /iFood/.test(l.rotulo)))
})
caso('o rótulo diz que o iFood está fora do caixa', () => assert.match(caixa.ROTULO_A_RECEBER_DO_IFOOD, /fora do caixa/))
caso('o modal de fechar renderiza as linhas de linhasAReceber', () => assert.match(ler('features/gestao/caixa/ModalFecharCaixa.jsx'), /linhasAReceber\(resumo\)\.map\(/))
caso('o resumo do dia renderiza cada linha de aReceber', () => assert.match(ler('features/gestao/caixa/AbaCaixaApi.jsx'), /aReceber\.map\(\(l\) => <div key=\{l\.rotulo\}>/))

console.log(`\n${ok} ok, ${falhas.length} falha(s)`)
if (falhas.length) process.exit(1)
