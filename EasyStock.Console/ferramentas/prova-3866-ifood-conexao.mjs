/* eslint-disable no-console */
// Prova da #3866 (F1.10, fatia 1): cartão de conexão do iFood na aba Integrações. O estado do cartão sai só
// do que a API entrega em GET /api/conexoes/ifood (modo, saúde, identificador, último teste, falhas).
//
//   node ferramentas/prova-3866-ifood-conexao.mjs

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

const { situacaoDoIfood, identificadorDoIfoodValido, mensagemDoConflitoIfood } = await import('../src/dominio/conexaoIfood.js')
const api = await import('../src/infra/api/conexaoIfoodApi.js')

let passou = 0
const confere = (descricao, fn) => { fn(); passou += 1; console.log('ok  ' + descricao) }
const ID = '3f2b8c1e-5d4a-4b7e-9c10-0a1b2c3d4e5f'
const conexao = (extra) => ({ modo: 'producao', saude: 'saudavel', identificadorExterno: ID, ultimoTesteEm: '2026-12-20T15:00:00Z', falhasSeguidas: 0, ...extra })

confere('sem conexão ou desconectado: Desconectado, pode conectar, sem desconectar', () => {
  for (const c of [null, undefined, conexao({ modo: 'desconectado' })]) {
    const s = situacaoDoIfood(c)
    assert.deepEqual(s.pilula, { tom: 'neutro', texto: 'Desconectado' })
    assert.equal(s.podeConectar, true)
    assert.equal(s.podeDesconectar, false)
  }
})

confere('produção saudável: Conectado, tom ok, desconectar', () => {
  const s = situacaoDoIfood(conexao())
  assert.deepEqual(s.pilula, { tom: 'ok', texto: 'Conectado' })
  assert.equal(s.podeDesconectar, true)
  assert.equal(s.podeConectar, false)
})

confere('produção sem teste: Conectado, aguardando o primeiro teste (tom aviso)', () => {
  const s = situacaoDoIfood(conexao({ saude: 'semTeste', ultimoTesteEm: null }))
  assert.equal(s.pilula.tom, 'aviso')
  assert.match(s.pilula.texto, /sem teste/i)
})

confere('falhando e vencida: tom perigo, e a falha diz quantas seguidas', () => {
  const f = situacaoDoIfood(conexao({ saude: 'falhando', falhasSeguidas: 3 }))
  assert.equal(f.pilula.tom, 'perigo')
  assert.ok(f.avisos.some((a) => /3 falhas seguidas/.test(a.texto)))
  const v = situacaoDoIfood(conexao({ saude: 'vencida' }))
  assert.equal(v.pilula.tom, 'perigo')
  assert.match(v.pilula.texto, /vencid/i)
})

confere('só consulta: aviso com pedido aberto; desconectar de novo libera', () => {
  const s = situacaoDoIfood(conexao({ modo: 'somenteConsulta' }))
  assert.equal(s.pilula.tom, 'aviso')
  assert.match(s.pilula.texto, /só consulta/i)
  assert.equal(s.podeDesconectar, true)
  assert.equal(s.podeConectar, false)
})

confere('sem travessão em texto de tela', () => {
  const textos = [null, conexao(), conexao({ saude: 'semTeste' }), conexao({ saude: 'falhando', falhasSeguidas: 2 }), conexao({ saude: 'vencida' }), conexao({ modo: 'somenteConsulta' })]
    .flatMap((c) => { const s = situacaoDoIfood(c); return [s.pilula.texto, ...s.avisos.map((a) => a.texto)] })
  for (const t of textos) assert.ok(!/[\u2013\u2014]/.test(t), t)
})

confere('identificador: só UUID, com espaço nas pontas aceito', () => {
  assert.equal(identificadorDoIfoodValido(ID), true)
  assert.equal(identificadorDoIfoodValido(`  ${ID.toUpperCase()} `), true)
  for (const ruim of ['', '123', 'merchant-1', ID + 'x', null]) assert.equal(identificadorDoIfoodValido(ruim), false)
})

confere('conflitos da API viram frase sem dizer de quem é o merchant', () => {
  assert.match(mensagemDoConflitoIfood('CONEXAO_INDISPONIVEL'), /não foi possível vincular/i)
  assert.match(mensagemDoConflitoIfood('CONEXAO_PEDIDO_ABERTO'), /pedido aberto/i)
  assert.match(mensagemDoConflitoIfood('CONEXAO_ALTERADA'), /recarregue/i)
  assert.equal(mensagemDoConflitoIfood('OUTRO'), null)
})

confere('a API do cartão expõe obter, conectar e desconectar', () => {
  for (const nome of ['obterConexaoIfood', 'conectarIfood', 'desconectarIfood']) assert.equal(typeof api[nome], 'function', nome)
})

console.log(`\n${passou} verificações ok`)
