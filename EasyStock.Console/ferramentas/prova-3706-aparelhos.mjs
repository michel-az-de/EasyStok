/* eslint-disable no-console */
// Prova da #3717 (fase 1 do sincronismo único, #3706): Configurações › Aparelhos, só leitura, para Gerente ou acima.
// Cobre a montagem da linha (função pura), o texto dos campos sem dado, a lista sem revogado e sem código pendente,
// o formato do atraso e o registro da aba com o papel certo.
//
//   node ferramentas/prova-3706-aparelhos.mjs
import { registerHooks } from 'node:module'
import { readFileSync } from 'node:fs'
import assert from 'node:assert/strict'

// Extensão ausente vira .js. O `import.meta.env` (Vite) vem do preload ambienteDoVite.mjs (#2701); importá-lo aqui
// vale para a prova avulsa, e com o `--import` do rodar-provas o módulo já está em cache.
await import('./ambienteDoVite.mjs')
registerHooks({
  resolve(especificador, contexto, proximo) {
    if (especificador.startsWith('.') && !/\.[a-z]+$/i.test(especificador)) {
      try { return proximo(especificador + '.js', contexto) } catch { /* cai no original */ }
    }
    return proximo(especificador, contexto)
  },
})

const { atrasoLegivel, linhaDoAparelho, aparelhosParaListar, SEM_DADO, NAO_CONFERIU } = await import('../src/aplicacao/aparelhos.js')
const { MODULOS, moduloPorId, telasDoMenu } = await import('../src/dominio/modulos.js')

let passou = 0
const confere = (descricao, fn) => { fn(); passou += 1; console.log('ok  ' + descricao) }

const AGORA = Date.parse('2026-12-10T15:00:00Z')
const completo = {
  id: 'dev-1', label: 'Tablet da cozinha', defaultOperatorName: 'Rita', revoked: false, pendingPair: false,
  lastSeenAt: '2026-12-10T14:58:00Z', appVersion: '2.4.1', bundleVersion: 'b-2026-12-09', cacheVersion: 'c7',
  queueSize: 3, pullCursor: 1520, lastPullAt: '2026-12-10T14:50:00Z',
  lastPushAt: '2026-12-10T14:40:00Z', lastPushTamanho: 12, lastPushAtrasoMs: 190000, lastPushReenviadas: 2,
  conferenciaEm: '2026-12-10T12:00:00Z',
}
const valores = (linha) => Object.fromEntries(linha.campos.map((c) => [c.rotulo, c.valor]))

confere('atraso: 0, segundos, minutos, horas e dias', () => {
  assert.equal(atrasoLegivel(0), 'sem atraso')
  assert.equal(atrasoLegivel(45_000), '45 s')
  assert.equal(atrasoLegivel(190_000), '3 min')
  assert.equal(atrasoLegivel(3_600_000), '1 h')
  assert.equal(atrasoLegivel(5_400_000), '1 h 30 min')
  assert.equal(atrasoLegivel(2 * 86_400_000 + 4 * 3_600_000), '2 d 4 h')
  assert.equal(atrasoLegivel(86_400_000), '1 d')
  assert.equal(atrasoLegivel(null), null)
  assert.equal(atrasoLegivel(undefined), null)
})

confere('linha completa mostra cada campo com o rótulo combinado', () => {
  const linha = linhaDoAparelho(completo, AGORA)
  assert.equal(linha.id, 'dev-1')
  assert.equal(linha.nome, 'Tablet da cozinha')
  assert.deepEqual(linha.campos.map((c) => c.rotulo),
    ['Último contato', 'Versão do app', 'Pacote', 'Versão do cache', 'Fila na abertura', 'Baixou até', 'Última baixada', 'Último envio', 'Conferência'])
  const v = valores(linha)
  assert.equal(v['Último contato'], 'ativo agora')
  assert.equal(v['Versão do app'], '2.4.1')
  assert.equal(v['Pacote'], 'b-2026-12-09')
  assert.equal(v['Versão do cache'], 'c7')
  assert.equal(v['Fila na abertura'], '3')
  assert.equal(v['Baixou até'], '1520')
  assert.match(v['Último envio'], /12 itens/)
  assert.match(v['Último envio'], /atraso de 3 min/)
  assert.match(v['Último envio'], /2 reenviadas/)
  assert.match(v['Último envio'], /11:40/, 'hora em America/Sao_Paulo')
  assert.match(v['Conferência'], /09:00/)
  assert.ok(linha.campos.every((c) => c.semDado === false))
})

confere('fila zero é dado, não ausência', () => {
  assert.equal(valores(linhaDoAparelho({ ...completo, queueSize: 0 }, AGORA))['Fila na abertura'], '0')
  assert.equal(valores(linhaDoAparelho({ ...completo, lastPushReenviadas: 0 }, AGORA))['Último envio'].includes('reenviad'), false)
})

confere('nulo e ausente (API antiga) viram "sem dado (aparelho antigo)"', () => {
  assert.equal(SEM_DADO, 'sem dado (aparelho antigo)')
  const antigo = { id: 'dev-2', label: 'auto-provisioned', revoked: false, pendingPair: false }
  const v = valores(linhaDoAparelho(antigo, AGORA))
  for (const rotulo of ['Último contato', 'Versão do app', 'Pacote', 'Versão do cache', 'Fila na abertura', 'Baixou até', 'Última baixada', 'Último envio']) {
    assert.equal(v[rotulo], SEM_DADO, rotulo)
  }
  const nulos = linhaDoAparelho({ ...antigo, appVersion: null, queueSize: null, pullCursor: null, lastPushAt: null, lastSeenAt: null }, AGORA)
  assert.equal(valores(nulos)['Fila na abertura'], SEM_DADO)
  assert.equal(nulos.nome, 'Aparelho', 'o rótulo técnico auto-provisioned não é nome')
})

confere('conferência nula diz "ainda não conferiu"', () => {
  assert.equal(NAO_CONFERIU, 'ainda não conferiu')
  const linha = linhaDoAparelho({ ...completo, conferenciaEm: null }, AGORA)
  assert.equal(valores(linha)['Conferência'], NAO_CONFERIU)
  assert.equal(linha.campos.find((c) => c.rotulo === 'Conferência').semDado, false, 'não é aparelho antigo, só não conferiu')
  assert.equal(valores(linhaDoAparelho({ id: 'x' }, AGORA))['Conferência'], NAO_CONFERIU)
})

confere('revogado e código pendente ficam fora da lista; ordem da API é mantida', () => {
  const lista = [
    { ...completo, id: 'a' },
    { ...completo, id: 'b', revoked: true },
    { ...completo, id: 'c', pendingPair: true },
    { ...completo, id: 'd' },
  ]
  assert.deepEqual(aparelhosParaListar(lista, AGORA).map((l) => l.id), ['a', 'd'])
  assert.deepEqual(aparelhosParaListar(null, AGORA), [])
  assert.deepEqual(aparelhosParaListar(undefined, AGORA), [])
})

confere('aba "Aparelhos" em Configurações, só modo API, só Gerente ou acima', () => {
  const tela = MODULOS.find((m) => m.id === 'configuracoes').telas.find((t) => t.id === 'aparelhos')
  assert.ok(tela, 'tela registrada em Configurações')
  assert.equal(tela.rotulo, 'Aparelhos')
  assert.equal(tela.aba, 'aparelhos')
  assert.equal(tela.soApi, true)
  const ids = (opcoes) => telasDoMenu(moduloPorId('configuracoes'), opcoes).map((t) => t.id)
  assert.ok(ids({ fonteApi: true, acoes: { controlarLoja: true } }).includes('aparelhos'), 'gerência da loja vê')
  assert.ok(ids({ fonteApi: true, acoes: { verAparelhos: true } }).includes('aparelhos'), 'chave do servidor libera')
  assert.ok(!ids({ fonteApi: true, acoes: { verAparelhos: false, controlarLoja: true } }).includes('aparelhos'), 'a chave do servidor vence')
  assert.ok(!ids({ fonteApi: true, acoes: { gerenciarCaixa: true } }).includes('aparelhos'), 'Operador não vê')
  assert.ok(!ids({ fonteApi: false }).includes('aparelhos'), 'sem API não há o que ler')
})

confere('a tela não cria ação nem borda lateral colorida', () => {
  const tela = readFileSync(new URL('../src/features/gestao/aparelhos/AbaAparelhos.jsx', import.meta.url), 'utf8')
  const estilo = readFileSync(new URL('../src/features/gestao/aparelhos/aparelhos.module.css', import.meta.url), 'utf8')
  assert.equal(/<Botao[^>]*onClick=\{(?!tentarDeNovo)/.test(tela), false, 'só "Tentar de novo" é botão')
  assert.equal(/border-(left|inline-start)/.test(estilo), false, 'sem barra lateral de destaque')
  assert.equal(/gradient/.test(estilo), false, 'sem gradiente')
})

console.log(`\n${passou} verificações passaram.`)
