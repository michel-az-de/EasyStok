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

const { situacaoDoIfood, identificadorDoIfoodValido, normalizarIdentificadorDoIfood, erroDoIdentificadorDoIfood, mensagemDoConflitoIfood, textoDaConfirmacaoDeDesligar, FRASE_SEM_PEDIDOS } = await import('../src/dominio/conexaoIfood.js')
const { criarControleIfood, ESTADO_INICIAL } = await import('../src/aplicacao/controleIfood.js')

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
  assert.equal(s.podeConectar, true)
  assert.equal(s.acaoDeConectar, 'Trocar a loja', 'D-7: quem digitou o código errado troca sem desconectar')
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

confere('só consulta: aviso de pedido aberto, sem a frase que o contradiz (M-2), e pode religar (D-7)', () => {
  const s = situacaoDoIfood(conexao({ modo: 'somenteConsulta' }))
  assert.equal(s.pilula.tom, 'aviso')
  assert.match(s.pilula.texto, /só consulta/i)
  assert.equal(s.podeDesconectar, true)
  assert.equal(s.podeConectar, true)
  assert.equal(s.acaoDeConectar, 'Religar o iFood')
  assert.equal(situacaoDoIfood(null).acaoDeConectar, 'Vincular ao iFood')
  assert.ok(s.avisos.some((a) => /pedido aberto/.test(a.texto)))
  assert.ok(!s.avisos.some((a) => a.texto === FRASE_SEM_PEDIDOS), 'não diz que pedidos não entram ao mesmo tempo que há pedido aberto')
})

confere('todo aviso carrega o tom que a tela usa (M-3)', () => {
  for (const c of [conexao({ saude: 'falhando', falhasSeguidas: 1 }), conexao({ modo: 'somenteConsulta' }), conexao()]) {
    for (const a of situacaoDoIfood(c).avisos) assert.ok(['aviso', 'perigo', 'neutro'].includes(a.tom), a.texto)
  }
})

confere('confirmação de desligar vem do domínio, por modo (D-9)', () => {
  assert.match(textoDaConfirmacaoDeDesligar('somenteConsulta'), /sem pedido aberto, a conexão é desligada/i)
  assert.match(textoDaConfirmacaoDeDesligar('producao'), /com pedido aberto do iFood, a conexão fica só para consulta/i)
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

confere('identificador: aceita os mesmos formatos do back e recusa o zerado (V-2, D-4)', () => {
  const semTracos = ID.replaceAll('-', '')
  for (const forma of [semTracos, `{${ID}}`, `(${ID})`, ` {${ID.toUpperCase()}} `, semTracos.toUpperCase()]) {
    assert.equal(identificadorDoIfoodValido(forma), true, forma)
    assert.equal(normalizarIdentificadorDoIfood(forma), ID, forma)
  }
  for (const trocado of [`{${ID})`, `(${ID}}`]) assert.equal(identificadorDoIfoodValido(trocado), false, trocado)
  const zerado = '00000000-0000-0000-0000-000000000000'
  assert.equal(identificadorDoIfoodValido(zerado), false)
  assert.equal(identificadorDoIfoodValido('0'.repeat(32)), false)
  assert.equal(erroDoIdentificadorDoIfood(''), null, 'vazio não é erro, só botão parado')
  assert.equal(erroDoIdentificadorDoIfood(ID), null)
  assert.match(erroDoIdentificadorDoIfood('abc'), /36 caracteres, com traços/)
  assert.match(erroDoIdentificadorDoIfood(zerado), /36 caracteres, com traços/)
})

confere('conflitos da API viram frase sem dizer de quem é o merchant', () => {
  assert.match(mensagemDoConflitoIfood('CONEXAO_INDISPONIVEL'), /não foi possível vincular/i)
  assert.match(mensagemDoConflitoIfood('CONEXAO_PEDIDO_ABERTO'), /pedido aberto/i)
  assert.doesNotMatch(mensagemDoConflitoIfood('CONEXAO_ALTERADA'), /recarregue/i, 'a tela já releu (D-2)')
  assert.match(mensagemDoConflitoIfood('CONEXAO_ALTERADA'), /conferimos de novo/i)
  assert.equal(mensagemDoConflitoIfood('OUTRO'), null)
})

confere('conectado avisa que os pedidos do iFood ainda não entram por aqui', () => {
  for (const saude of ['saudavel', 'semTeste', 'falhando', 'vencida']) {
    assert.ok(situacaoDoIfood(conexao({ saude })).avisos.some((a) => a.texto === FRASE_SEM_PEDIDOS && /ainda não entram por aqui/.test(a.texto)), saude)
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
  assert.match(r.controle.estado().erro, /conferimos de novo/i, 'a frase fica depois de reler')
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
  assert.equal(r.controle.estado().erro, 'msg QUALQUER', 'a frase da API aparece')
  passou += 1; console.log('ok  erro 500 mantém a conexão e mostra a frase')

  r = montar({ obter: async () => null, conectar: async (id) => conexao({ identificadorExterno: id }) })
  await r.controle.carregar()
  await r.controle.conectar(`{${ID.toUpperCase()}}`)
  assert.equal(r.controle.estado().conexao.identificadorExterno, ID, 'o PUT leva o formato normalizado (V-2)')
  passou += 1; console.log('ok  conectar normaliza o identificador')

  r = montar({ obter: async () => conexao({ modo: 'somenteConsulta' }), desconectar: async () => conexao({ modo: 'somenteConsulta' }) })
  await r.controle.carregar()
  assert.equal(await r.controle.desconectar(), true)
  assert.match(r.controle.estado().aviso, /ainda há pedido aberto/i, 'DELETE 200 sem mudar o estado diz o que houve')
  r = montar({ obter: async () => conexao(), desconectar: async () => conexao({ modo: 'desconectado' }) })
  await r.controle.carregar()
  await r.controle.desconectar()
  assert.equal(r.controle.estado().aviso, null, 'desligou de fato: sem aviso')
  passou += 1; console.log('ok  DELETE 200 sem mudar o estado mostra frase')

  n = 0
  r = montar({ obter: async () => { if (n++) throw new Erro('X', 500); return conexao() }, desconectar: async () => { throw new Erro('CONEXAO_NAO_ENCONTRADA', 404) } })
  await r.controle.carregar()
  await r.controle.desconectar()
  assert.match(r.controle.estado().erro, /conferir o estado da conexão/i, 'DELETE 404 com releitura falha não fica mudo')
  passou += 1; console.log('ok  DELETE 404 com releitura falha mostra frase')

  let abertas = 0; let libera; const trava = new Promise((res) => { libera = res })
  r = montar({ obter: async () => { abertas += 1; await trava; return conexao() } })
  const a = r.controle.carregar()
  assert.equal(r.controle.estado().ocupado, true, 'Tentar de novo mostra carregamento')
  await r.controle.carregar()
  libera(); await a
  assert.equal(abertas, 1, 'clique repetido não dispara outro GET')
  assert.equal(r.controle.estado().ocupado, false)
  passou += 1; console.log('ok  carregar marca ocupado e não repete o GET')

  r = montar({ obter: async () => conexao({ modo: 'somenteConsulta' }), desconectar: async () => { throw new Erro('X', 500) } })
  await r.controle.carregar()
  await r.controle.desconectar()
  assert.ok(r.controle.estado().erro, 'a falha do DELETE deixa erro no controle')
  r.controle.limparErro()
  assert.equal(r.controle.estado().erro, null)
  assert.equal(r.controle.estado().aviso, null)
  passou += 1; console.log('ok  limparErro apaga o erro da ação anterior (abrir o formulário não herda)')

  assert.deepEqual(Object.keys(ESTADO_INICIAL).sort(), ['aviso', 'carregado', 'conexao', 'erro', 'falhouLeitura', 'ocupado', 'origemDoErro'])
  assert.equal(r.controle.estado().carregado, true)
  passou += 1; console.log('ok  estado inicial exportado')
})()

console.log(`\n${passou} verificações ok`)
