// Prova da #3586: os ajustes do painel do Caixa do dia que a revisão da #3581 pediu.
// 1) o filtro da lista vale só para o dia em que foi escolhido (na virada volta inteiro);
// 2) tipo de lançamento que ficou sem nenhum lançamento sai do filtro guardado, não só da conta;
// 3) o fluxo dos 6 dias anteriores diz "carregando" enquanto a carga não é da data de hoje;
// 4) o gráfico dos 7 dias só aparece quando algum dia teve movimento.
//
// Roda com: node ferramentas/prova-3586-caixa-filtro.mjs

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

const painel = await import('../src/dominio/painelDoCaixa.js')
const caixa = await import('../src/dominio/caixa.js')
const fluxo = await import('../src/aplicacao/useFluxoDeCaixaApi.js')

caso('filtro: vale para a data em que foi escolhido e some na virada do dia', () => {
  let escolha = painel.escolherFiltro(undefined, '2026-12-01', { tipo: 'saidas' })
  assert.deepEqual(painel.filtroDoDia(escolha, '2026-12-01'), { tipo: 'saidas' })
  assert.deepEqual(painel.filtroDoDia(escolha, '2026-12-02'), {})
  // Mudar o filtro já no dia novo parte do vazio, não do que valia ontem.
  escolha = painel.escolherFiltro(escolha, '2026-12-02', (f) => ({ ...f, hora: 9 }))
  assert.deepEqual(painel.filtroDoDia(escolha, '2026-12-02'), { hora: 9 })
})

caso('filtro: tipo sem nenhum lançamento sai do filtro guardado; o resto fica', () => {
  const filtro = { tipo: 'saidas', meio: 'pix' }
  const limpo = painel.filtroSemTipoOrfao(filtro, { todos: 3, saidas: 0 })
  assert.deepEqual(limpo, { tipo: null, meio: 'pix' })
  // Com lançamento do tipo, devolve o mesmo objeto: quem chama compara por identidade para não regravar.
  assert.equal(painel.filtroSemTipoOrfao(filtro, { todos: 3, saidas: 1 }), filtro)
  assert.equal(painel.filtroSemTipoOrfao({}, { todos: 0 }).tipo, undefined)
})

caso('fluxo: carga de outra data (ou de nenhuma) é carregando; da data de hoje passa como veio', () => {
  const carga = { estado: 'ok', dias: [{ data: '2026-11-30' }], erro: null, para: null }
  assert.deepEqual(fluxo.estadoDaCarga(carga, '2026-12-01'), { estado: 'carregando', dias: [], erro: null })
  assert.deepEqual(fluxo.estadoDaCarga({ ...carga, para: '2026-12-01' }, '2026-12-01'), { estado: 'ok', dias: carga.dias, erro: null })
  // Sem data de hoje não há dia anterior a pedir: vazio e ok, nunca os dias de uma data velha.
  assert.deepEqual(fluxo.estadoDaCarga({ ...carga, para: '2026-12-01' }, null), { estado: 'ok', dias: [], erro: null })
})

caso('gráfico dos 7 dias: só com algum dia de movimento', () => {
  const vazio = { situacao: 'sem-movimento', entrou: 0, saiu: 0, saldo: 0 }
  assert.equal(painel.semanaTemMovimento([vazio, vazio, vazio]), false)
  assert.equal(painel.semanaTemMovimento([vazio, { situacao: 'fechado', entrou: 40, saiu: 0, saldo: 40 }]), true)
  assert.equal(painel.semanaTemMovimento([vazio]), caixa.diasComMovimento([vazio]) > 0)
})

console.log(`\n${ok} ok, ${falhas.length} falha(s)`)
if (falhas.length) process.exit(1)
