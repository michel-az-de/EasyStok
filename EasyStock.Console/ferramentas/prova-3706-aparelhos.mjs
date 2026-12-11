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

const { atrasoLegivel, linhaDoAparelho, aparelhosParaListar, situacaoDoAparelho, SEM_DADO } = await import('../src/aplicacao/aparelhos.js')
const { MODULOS, moduloPorId, telasDoMenu } = await import('../src/dominio/modulos.js')

let passou = 0
const confere = (descricao, fn) => { fn(); passou += 1; console.log('ok  ' + descricao) }

const NBSP = String.fromCharCode(160)
const nb = (texto) => texto.replace(/(\d) /g, '$1' + NBSP) // número e unidade nunca quebram de linha
const AGORA = Date.parse('2026-12-10T15:00:00Z')
const completo = {
  id: 'dev-1', label: 'Tablet da cozinha', defaultOperatorName: 'Rita', revoked: false, pendingPair: false,
  lastSeenAt: '2026-12-10T14:58:00Z', appVersion: '2.4.1', bundleVersion: 'b-2026-12-09', cacheVersion: 'c7',
  queueSize: 0, pullCursor: 1520, lastPullAt: '2026-12-10T14:50:00Z',
  lastPushAt: '2026-12-10T14:40:00Z', lastPushTamanho: 12, lastPushAtrasoMs: 190000, lastPushReenviadas: 2,
  conferenciaEm: '2026-12-10T12:00:00Z',
}
const antigo = { id: 'dev-2', label: 'auto-provisioned', revoked: false, pendingPair: false, lastSeenAt: '2026-12-10T14:58:00Z' }
const valores = (linha) => Object.fromEntries([linha.contato, ...linha.detalhes].map((c) => [c.rotulo, c.valor]))

confere('atraso: 0, segundos, minutos, horas e dias, com espaço não separável', () => {
  assert.equal(atrasoLegivel(0), 'sem atraso')
  assert.equal(atrasoLegivel(45_000), nb('45 s'))
  assert.equal(atrasoLegivel(190_000), nb('3 min'))
  assert.equal(atrasoLegivel(3_600_000), nb('1 h'))
  assert.equal(atrasoLegivel(5_400_000), nb('1 h 30 min'))
  assert.equal(atrasoLegivel(2 * 86_400_000 + 4 * 3_600_000), nb('2 d 4 h'))
  assert.equal(atrasoLegivel(86_400_000), nb('1 d'))
  assert.ok(atrasoLegivel(190_000).includes(NBSP), 'o espaço é o U+00A0')
  assert.equal(atrasoLegivel(null), null)
  assert.equal(atrasoLegivel(undefined), null)
})

confere('situação: contato, atraso, fila, aparelho antigo e em dia, nessa prioridade', () => {
  const s = (extra, base = completo) => situacaoDoAparelho({ ...base, ...extra }, AGORA)
  assert.deepEqual(s({ lastSeenAt: '2026-12-07T15:00:00Z' }),
    { nivel: 'atencao', texto: 'Sem contato há ' + nb('3 d') })
  assert.deepEqual(s({ lastPushAtrasoMs: (4 * 24 + 17) * 3_600_000 }),
    { nivel: 'atencao', texto: 'Último envio chegou com atraso de ' + nb('4 d 17 h') })
  assert.deepEqual(s({ queueSize: 14 }), { nivel: 'atencao', texto: '14 itens esperando envio na última abertura' })
  assert.equal(s({ queueSize: 1 }).texto, '1 item esperando envio na última abertura')
  assert.deepEqual(s({}, antigo),
    { nivel: 'semDado', texto: 'Aparelho antigo: ainda não informa envio, fila nem versão' })
  assert.deepEqual(s({}), { nivel: 'emDia', texto: '' }, 'em dia: o selo já diz, o texto não repete')
})

confere('situação: contato perdido e envio atrasado juntam os dois motivos, no máximo dois', () => {
  const s = (extra) => situacaoDoAparelho({ ...completo, ...extra }, AGORA)
  const atraso = (4 * 24 + 17) * 3_600_000
  assert.deepEqual(s({ lastSeenAt: '2026-12-07T15:00:00Z', lastPushAtrasoMs: atraso }),
    { nivel: 'atencao', texto: 'Sem contato há ' + nb('3 d') + ' · Último envio chegou com atraso de ' + nb('4 d 17 h') })
  assert.equal(s({ lastSeenAt: '2026-12-07T15:00:00Z', queueSize: 14 }).texto,
    'Sem contato há ' + nb('3 d') + ' · 14 itens esperando envio na última abertura')
  assert.equal(s({ lastPushAtrasoMs: atraso, queueSize: 14 }).texto,
    'Último envio chegou com atraso de ' + nb('4 d 17 h') + ' · 14 itens esperando envio na última abertura')
  const tres = s({ lastSeenAt: '2026-12-07T15:00:00Z', lastPushAtrasoMs: atraso, queueSize: 14 }).texto
  assert.equal(tres.split(' · ').length, 2, 'três problemas: só os dois primeiros')
  assert.ok(!tres.includes('itens esperando'))
})

confere('situação: nunca fez contato é atenção, novo ou antigo, e fica entre os piores', () => {
  const nunca = { nivel: 'atencao', texto: 'Nunca fez contato' }
  assert.deepEqual(situacaoDoAparelho({ ...completo, lastSeenAt: null }, AGORA), nunca)
  assert.deepEqual(situacaoDoAparelho({ ...completo, lastSeenAt: 'lixo' }, AGORA), nunca)
  assert.deepEqual(situacaoDoAparelho({ ...antigo, lastSeenAt: null }, AGORA), nunca)
  assert.deepEqual(situacaoDoAparelho({ id: 'x' }, AGORA), nunca)
  const ids = aparelhosParaListar([
    { ...completo, id: 'sumido', label: 'A', lastSeenAt: '2026-12-01T15:00:00Z' },
    { ...completo, id: 'nunca', label: 'Z', lastSeenAt: null },
    { ...completo, id: 'ok', label: 'B' },
  ], AGORA).map((l) => l.id)
  assert.deepEqual(ids, ['nunca', 'sumido', 'ok'], 'sem contato nenhum é o pior caso')
})

confere('os campos de envio também marcam o aparelho como novo', () => {
  for (const campo of ['lastPushTamanho', 'lastPushAtrasoMs', 'lastPushReenviadas']) {
    const a = { ...antigo, [campo]: 0 }
    const linha = linhaDoAparelho(a, AGORA)
    assert.equal(linha.antigo, false, campo)
    assert.ok(linha.detalhes.length > 0, campo)
  }
  assert.equal(linhaDoAparelho({ ...antigo, conferenciaEm: '2026-12-10T12:00:00Z' }, AGORA).antigo, true, 'conferência não conta')
})

confere('situação: limites exatos de contato (24 h) e de atraso (10 min)', () => {
  const s = (extra) => situacaoDoAparelho({ ...completo, ...extra }, AGORA).nivel
  assert.equal(s({ lastSeenAt: '2026-12-09T15:00:00Z' }), 'emDia', '24 h cravadas ainda é em dia')
  assert.equal(s({ lastSeenAt: '2026-12-09T14:59:00Z' }), 'atencao')
  assert.equal(s({ lastPushAtrasoMs: 599_999 }), 'emDia')
  assert.equal(s({ lastPushAtrasoMs: 600_000 }), 'atencao')
})

confere('linha completa: situação, contato à parte e detalhes com os rótulos de gerente', () => {
  const linha = linhaDoAparelho(completo, AGORA)
  assert.equal(linha.id, 'dev-1')
  assert.equal(linha.nome, 'Tablet da cozinha')
  assert.equal(linha.antigo, false)
  assert.deepEqual(linha.situacao, { nivel: 'emDia', texto: '' }, '3 min de atraso ainda é normal')
  assert.equal(linha.contato.rotulo, 'Último contato')
  assert.deepEqual(linha.detalhes.map((c) => c.rotulo),
    ['Versão do app', 'Versão do conteúdo', 'Versão dos dados', 'Fila na abertura', 'Dados recebidos até', 'Última baixada',
      'Enviado em', 'Itens enviados', 'Atraso do envio', 'Reenviados'])
  const v = valores(linha)
  assert.equal(v['Último contato'], 'ativo agora')
  assert.equal(v['Versão do app'], '2.4.1')
  assert.equal(v['Versão do conteúdo'], 'b-2026-12-09')
  assert.equal(v['Versão dos dados'], 'c7')
  assert.equal(v['Fila na abertura'], '0')
  assert.equal(v['Dados recebidos até'], '1520')
  assert.match(v['Enviado em'], /11:40/, 'hora em America/Sao_Paulo')
  assert.equal(v['Itens enviados'], '12 itens')
  assert.equal(v['Atraso do envio'], nb('3 min'))
  assert.equal(v['Reenviados'], '2')
  assert.ok(linha.detalhes.every((c) => c.semDado === false))
})

confere('fila zero e zero reenviados são dado, não ausência', () => {
  const v = valores(linhaDoAparelho({ ...completo, queueSize: 0, lastPushReenviadas: 0 }, AGORA))
  assert.equal(v['Fila na abertura'], '0')
  assert.equal(v['Reenviados'], '0')
})

confere('aparelho antigo mostra só a situação e o último contato', () => {
  const linha = linhaDoAparelho(antigo, AGORA)
  assert.equal(linha.antigo, true)
  assert.deepEqual(linha.detalhes, [], 'nada de "sem dado" repetido em cada campo')
  assert.equal(linha.contato.valor, 'ativo agora')
  assert.equal(linha.nome, 'Aparelho', 'o rótulo técnico auto-provisioned não é nome')
  assert.equal(linhaDoAparelho({ id: 'x' }, AGORA).contato.valor, SEM_DADO)
})

confere('campo isolado ausente num aparelho novo continua "sem dado"', () => {
  assert.equal(SEM_DADO, 'sem dado')
  const linha = linhaDoAparelho({ ...completo, appVersion: null, queueSize: undefined, lastPushReenviadas: null }, AGORA)
  assert.equal(linha.antigo, false)
  const v = valores(linha)
  for (const rotulo of ['Versão do app', 'Fila na abertura', 'Reenviados']) assert.equal(v[rotulo], SEM_DADO, rotulo)
  assert.equal(linha.detalhes.find((c) => c.rotulo === 'Reenviados').semDado, true)
})

confere('a linha não fala de conferência, tenha o aparelho mandado ou não', () => {
  for (const conferenciaEm of [null, undefined, '2026-12-10T12:00:00Z']) {
    const linha = linhaDoAparelho({ ...completo, conferenciaEm }, AGORA)
    assert.equal(JSON.stringify(linha).includes('Conferência'), false)
    assert.equal(linha.detalhes.length, 10)
  }
})

confere('nomes iguais ganham os 4 últimos caracteres do id; nomes únicos ficam como estão; desempate por id', () => {
  const lista = aparelhosParaListar([
    { ...completo, id: 'zz-b2c3', label: 'Tablet' },
    { ...completo, id: 'aa-a3f9', label: 'Tablet' },
    { ...completo, id: 'xx-0001', label: 'Balcão' },
  ], AGORA)
  assert.deepEqual(lista.map((l) => l.id), ['xx-0001', 'aa-a3f9', 'zz-b2c3'], 'mesmo nome: desempata pelo id')
  assert.deepEqual(lista.map((l) => l.diferencial), [null, 'a3f9', 'b2c3'])
  assert.equal(linhaDoAparelho(completo, AGORA).diferencial, null)
})

confere('revogado e código pendente ficam fora da lista', () => {
  const lista = [
    { ...completo, id: 'a', queueSize: 1 },
    { ...completo, id: 'b', revoked: true },
    { ...completo, id: 'c', pendingPair: true },
    { ...completo, id: 'd', queueSize: 1 },
  ]
  assert.deepEqual(aparelhosParaListar(lista, AGORA).map((l) => l.id), ['a', 'd'])
  assert.deepEqual(aparelhosParaListar(null, AGORA), [])
  assert.deepEqual(aparelhosParaListar(undefined, AGORA), [])
})

confere('ordem: atenção primeiro (pior antes), depois em dia, depois aparelho antigo; empate pelo nome', () => {
  const emDia = { ...completo, lastPushAtrasoMs: 0 }
  const lista = [
    { ...antigo, id: 'antigo', label: 'Antigo' },
    { ...emDia, id: 'zeta', label: 'Zeta' },
    { ...emDia, id: 'alfa', label: 'Alfa' },
    { ...emDia, id: 'fila', label: 'Fila', queueSize: 14 },
    { ...emDia, id: 'atraso', label: 'Atraso', lastPushAtrasoMs: 3_600_000 },
    { ...emDia, id: 'sumido', label: 'Sumido', lastSeenAt: '2026-12-07T15:00:00Z' },
    { ...emDia, id: 'sumido-ha-mais', label: 'Antes', lastSeenAt: '2026-12-01T15:00:00Z' },
  ]
  assert.deepEqual(aparelhosParaListar(lista, AGORA).map((l) => l.id),
    ['sumido-ha-mais', 'sumido', 'atraso', 'fila', 'alfa', 'zeta', 'antigo'])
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
  assert.equal(/Conferência/i.test(tela), false, 'a tela não fala de conferência')
  assert.equal(/\\u00a0/i.test(tela), false, 'sem escape \\u00a0 literal no JSX')
  assert.equal(/\b(cursor|push|pull|bundle|cache)\b/i.test(tela.replace(/\/\/.*$/gm, '')), false, 'sem jargão em texto de tela')
  assert.match(tela, /<summary[^>]*>Ver detalhes<\/summary>/, 'detalhes no celular, nativo e acessível por teclado')
  assert.match(tela, /Não foi possível carregar os aparelhos\./)
  assert.match(tela, /<Botao variante="secundario" onClick={tentarDeNovo}>Tentar de novo/)
  assert.match(estilo, /align-content:\s*start/, 'campos alinhados pelo topo')
})

console.log(`\n${passou} verificações passaram.`)
