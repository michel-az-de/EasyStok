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
const { criarControleIfood } = await import('../src/aplicacao/controleIfood.js')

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

confere('conectado avisa que os pedidos do iFood ainda não entram por aqui', () => {
  for (const saude of ['saudavel', 'semTeste', 'falhando', 'vencida']) {
    assert.ok(situacaoDoIfood(conexao({ saude })).avisos.some((a) => /ainda não entram por aqui/.test(a.texto)), saude)
  }
  assert.ok(!situacaoDoIfood(null).avisos.some((a) => /pedidos/.test(a.texto)))
})

class Erro extends Error { constructor(codigo, status = 409) { super('msg ' + codigo); this.codigo = codigo; this.status = status } }
const montar = (api) => {
  const chamadas = []
  const controle = criarControleIfood({
    obter: async () => { chamadas.push('GET'); return api.obter() },
    conectar: async (id) => { chamadas.push('PUT'); return api.conectar(id) },
    desconectar: async () => { chamadas.push('DELETE'); return api.desconectar() },
  }, () => {})
  return { controle, chamadas }
}

await (async () => {
  let r = montar({ obter: async () => { throw new Erro('X', 403) } })
  await r.controle.carregar()
  const e = r.controle.estado()
  assert.equal(e.conexao, null)
  assert.equal(e.falhouLeitura, true)
  assert.ok(e.erro)
  passou += 1; console.log('ok  GET com erro não vira Desconectado: falhouLeitura e erro, sem conexão')

  r = montar({ obter: async () => conexao(), desconectar: async () => conexao({ modo: 'desconectado' }) })
  await r.controle.carregar()
  assert.equal(r.controle.estado().falhouLeitura, false)
  let solta; const preso = new Promise((res) => { solta = res })
  r = montar({ obter: async () => null, conectar: async () => { await preso; return conexao() } })
  await r.controle.carregar()
  const primeira = r.controle.conectar(ID)
  assert.equal(r.controle.estado().ocupado, true)
  assert.equal(await r.controle.conectar(ID), false, 'segunda chamada com ocupado é recusada')
  solta(); assert.equal(await primeira, true)
  assert.deepEqual(r.chamadas, ['GET', 'PUT'], 'um só PUT')
  assert.equal(r.controle.estado().ocupado, false)
  assert.equal(r.controle.estado().conexao.modo, 'producao')
  passou += 1; console.log('ok  ocupado bloqueia a segunda chamada e solta no fim')

  let n = 0
  r = montar({ obter: async () => (n++ ? conexao({ identificadorExterno: 'outro' }) : null), conectar: async () => { throw new Erro('CONEXAO_INDISPONIVEL') } })
  await r.controle.carregar()
  assert.equal(await r.controle.conectar(ID), false)
  assert.match(r.controle.estado().erro, /não foi possível vincular/i)
  assert.ok(!r.controle.estado().erro.includes('CONEXAO'))
  passou += 1; console.log('ok  409 vira frase')

  n = 0
  r = montar({ obter: async () => (n++ ? conexao({ saude: 'falhando' }) : null), conectar: async () => { throw new Erro('CONEXAO_ALTERADA') } })
  await r.controle.carregar()
  await r.controle.conectar(ID)
  assert.deepEqual(r.chamadas, ['GET', 'PUT', 'GET'], 'relê depois de CONEXAO_ALTERADA')
  assert.equal(r.controle.estado().conexao.saude, 'falhando')
  assert.match(r.controle.estado().erro, /recarregue/i, 'a frase fica depois de reler')
  passou += 1; console.log('ok  CONEXAO_ALTERADA relê o estado e mantém a frase')

  n = 0
  r = montar({ obter: async () => (n++ ? conexao({ modo: 'desconectado' }) : conexao()), desconectar: async () => { throw new Erro('CONEXAO_NAO_ENCONTRADA', 404) } })
  await r.controle.carregar()
  await r.controle.desconectar()
  assert.deepEqual(r.chamadas, ['GET', 'DELETE', 'GET'])
  assert.equal(r.controle.estado().conexao.modo, 'desconectado')
  passou += 1; console.log('ok  DELETE 404 relê o estado')

  r = montar({ obter: async () => conexao(), conectar: async () => { throw new Erro('QUALQUER', 500) } })
  await r.controle.carregar()
  await r.controle.conectar(ID)
  assert.equal(r.controle.estado().conexao.modo, 'producao', 'erro comum não apaga a conexão mostrada')
  assert.equal(r.controle.estado().ocupado, false)
})()

console.log(`\n${passou} verificações ok`)
