/* eslint-disable no-console */
// Prova da #3986 (B5 da revisão do iFood): D-12, D-13, M-8 e o alinhamento entre back e front (C2-5, C1-9).
//
//   node ferramentas/prova-3986-ifood-limpeza.mjs
import { registerHooks } from 'node:module'
import assert from 'node:assert/strict'
import { readFileSync } from 'node:fs'
import { resolve } from 'node:path'

registerHooks({
  resolve(especificador, contexto, proximo) {
    if (especificador.startsWith('.') && !/\.[a-z]+$/i.test(especificador)) {
      try { return proximo(especificador + '.js', contexto) } catch { /* cai no original */ }
    }
    return proximo(especificador, contexto)
  },
})

const { METODO_IFOOD, meioEhIfood, normalizarMetodoCaixa } = await import('../src/dominio/pagamento.js')
const caixa = await import('../src/dominio/caixa.js')
const { EMPRESAS_DE_ENTREGA, AVISO_SEM_INTEGRACAO } = await import('../src/dominio/despacho.js')
const { EMPRESAS_ENTREGADOR } = await import('../src/dominio/entregasApi.js')
const { situacaoDoIfood, INSTRUCAO_VENCIDA, ACAO_TESTAR } = await import('../src/dominio/conexaoIfood.js')

const cs = readFileSync(resolve(import.meta.dirname, '../../EasyStock.Domain/Financeiro/MetodosPagamentoCaixa.cs'), 'utf8')

// C2-5: a lista de formas do front é a do back (MetodosPagamentoCaixa.Todos); o literal do iFood também.
const todosDoBack = [...cs.match(/Todos\s*=\s*\[([^\]]*)\]/)[1].matchAll(/"([^"]+)"/g)].map((m) => m[1])
assert.deepEqual(caixa.METODOS_CAIXA, todosDoBack, 'METODOS_CAIXA diverge de MetodosPagamentoCaixa.Todos')
assert.equal(METODO_IFOOD, cs.match(/const string Ifood\s*=\s*"([^"]+)"/)[1], 'METODO_IFOOD diverge do back')
console.log('ok  C2-5/C1-9 formas e literal do iFood iguais às do back')

// D-12: uma regra só, com a normalização do caixa; a do caixa é a mesma função.
assert.equal(caixa.normalizarMetodoCaixa, normalizarMetodoCaixa)
for (const v of ['ifood', ' iFood ', 'IFOOD\t']) assert.equal(meioEhIfood(v), true, JSON.stringify(v))
for (const v of ['pix', '', null, undefined, 3]) assert.equal(meioEhIfood(v), false, String(v))
assert.equal(caixa.nomeDoMetodoCaixa('iFood '), 'iFood')
console.log('ok  D-12 regra "é iFood" única')

// D-13: uma lista de empresas; o despacho deriva da da API; aviso coerente com o cartão do iFood.
const ids = EMPRESAS_DE_ENTREGA.map((e) => e.rotulo)
for (const e of EMPRESAS_DE_ENTREGA) assert.ok(EMPRESAS_ENTREGADOR.some((a) => a.local === e.valor && a.rotulo === e.rotulo), e.valor)
assert.deepEqual(ids, EMPRESAS_ENTREGADOR.filter((a) => a.local).map((a) => a.rotulo))
assert.match(AVISO_SEM_INTEGRACAO, /ainda é registrada à mão; o vínculo com o iFood só traz os pedidos/)
assert.ok(!/ainda não estão ligados/.test(AVISO_SEM_INTEGRACAO))
console.log('ok  D-13 lista única e aviso coerente')

// M-8: "Com falha" e "Autorização vencida" oferecem Testar de novo; os demais estados não.
const base = { modo: 'producao', identificadorExterno: 'x' }
assert.equal(ACAO_TESTAR, 'Testar de novo')
assert.equal(situacaoDoIfood({ ...base, saude: 'falhando', falhasSeguidas: 2 }).podeTestar, true)
const vencida = situacaoDoIfood({ ...base, saude: 'vencida' })
assert.equal(vencida.podeTestar, true)
assert.ok(vencida.avisos.some((a) => a.texto === INSTRUCAO_VENCIDA && /Portal do Parceiro/.test(a.texto) && /Permissões/.test(a.texto)))
for (const saude of ['saudavel', 'nunca']) assert.ok(!situacaoDoIfood({ ...base, saude }).podeTestar, saude)
assert.ok(!situacaoDoIfood(null).podeTestar)
console.log('ok  M-8 Testar de novo só nos estados com falha')
