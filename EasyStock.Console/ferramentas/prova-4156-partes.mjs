/* eslint-disable no-console */
// #4156: no CI as provas rodam em partes, uma por máquina. Cada prova cai em uma parte só, a nova entra sem cadastro, e a
// guarda acusa a que ficar de fora, a repetida e a parte sem resultado. O executor separa a prova que passou do tempo da
// que falhou e mostra o aviso da que passou. Aqui ele roda de verdade, copiado numa pasta temporária com provas de mentira.
//
//   node ferramentas/prova-4156-partes.mjs
import assert from 'node:assert/strict'
import { execFile } from 'node:child_process'
import { copyFileSync, mkdirSync, mkdtempSync, readFileSync, rmSync, writeFileSync } from 'node:fs'
import { tmpdir } from 'node:os'
import { join } from 'node:path'
import { conferirPartes, partir } from './partesDasProvas.mjs'

const ler = (caminho) => readFileSync(new URL(caminho, import.meta.url), 'utf8').replace(/\r/g, '')

// 1. A divisão.
const pesadas = Array.from({ length: 14 }, (_, i) => `prova-pesada-${10 + i}.mjs`)
const leves = Array.from({ length: 27 }, (_, i) => `prova-leve-${10 + i}.mjs`)
const divisao = partir([...pesadas, ...leves], 6)
assert.equal(divisao.length, 6)
assert.deepEqual(divisao.flat().sort(), [...leves, ...pesadas], 'cada prova cai em uma parte só')
for (const [tipo, grupo] of [['pesadas', pesadas], ['leves', leves]]) {
  const porParte = divisao.map((parte) => parte.filter((nome) => grupo.includes(nome)).length)
  assert.ok(Math.max(...porParte) - Math.min(...porParte) <= 1, `${tipo} espalhadas por igual: ${porParte}`)
}
assert.deepEqual(partir(['c', 'a', 'b'], 1), [['a', 'b', 'c']], 'uma parte só é a lista inteira, em ordem alfabética')
console.log('ok    cada prova cai em uma parte só, com os dois tipos espalhados por igual')

// 2. A guarda.
const entrega = (parte, ...nomes) => ({ parte, partes: 2, provas: nomes.map((nome) => ({ nome, situacao: 'ok', ms: 1 })) })
for (const [caso, entregas, esperado] of [
  ['tudo certo', [entrega(2, 'b'), entrega(1, 'a', 'c')], []],
  ['prova de fora', [entrega(1, 'a'), entrega(2, 'b')], ['c ficou de fora']],
  ['prova repetida', [entrega(1, 'a', 'c'), entrega(2, 'b', 'c')], ['c rodou nas partes 1 e 2']],
  ['prova desconhecida', [entrega(1, 'a', 'c'), entrega(2, 'b', 'x')], ['x rodou e não foi descoberta']],
  ['parte sem resultado', [entrega(1, 'a', 'c')], ['a parte 2 de 2 não entregou resultado']],
  ['nenhum resultado', [], ['nenhuma parte entregou resultado']],
]) assert.deepEqual(conferirPartes(['a', 'b', 'c'], entregas), esperado, caso)
console.log('ok    a guarda acusa a prova de fora, a repetida, a desconhecida e a parte sem resultado')

// 3. O executor, com o teto menor só na cópia: 10 s, folga para o Node subir com a máquina cheia.
const raiz = mkdtempSync(join(tmpdir(), 'prova-4156-'))
try {
  const ferramentas = join(raiz, 'ferramentas'), entregas = join(raiz, 'entregas')
  for (const pasta of [ferramentas, entregas]) mkdirSync(pasta)
  const executor = ler('./rodar-provas.mjs')
  assert.equal(executor.split('const TETO_MS = 180_000\n').length, 2, 'o teto por prova segue em 180 s')
  writeFileSync(join(ferramentas, 'rodar-provas.mjs'), executor.replace('180_000', '10_000'))
  for (const nome of ['partesDasProvas.mjs', 'ambienteDoVite.mjs']) copyFileSync(new URL(nome, import.meta.url), join(ferramentas, nome))
  const prova = (nome, corpo) => writeFileSync(join(ferramentas, `prova-${nome}.mjs`), corpo)
  const rodar = (...args) => new Promise((resolver) => {
    execFile(process.execPath, [join(ferramentas, 'rodar-provas.mjs'), ...args], { env: { ...process.env, PROVAS_PARALELO: '1' } },
      (erro, stdout, stderr) => resolver({ status: erro?.code ?? 0, log: stdout + stderr }))
  })
  prova('a-passa', "console.log('ok    saldo confere')\nconsole.log('AVISO toque 1 sem resposta')")
  prova('b-falha', "console.log('FALHA saldo diferente')\nprocess.exit(1)")
  // Uma segura o SIGTERM, a outra sai com código 0 por causa dele: as duas passaram do tempo. (No Windows o corte é seco.)
  // FALHOU é como as provas mais antigas escrevem.
  prova('c-trava', "process.on('SIGTERM', () => {})\nsetTimeout(() => {}, 40_000)")
  prova('d-falha-e-trava', "console.log('FALHOU total diferente')\nprocess.on('SIGTERM', () => process.exit(0))\nsetTimeout(() => {}, 40_000)")
  const caminhos = [1, 2].map((parte) => join(entregas, `${parte}.json`))

  const local = await rodar('a-passa')
  assert.equal(local.status, 0, local.log)
  assert.match(local.log, /^ok {4}prova-a-passa\.mjs/m)
  assert.match(local.log, /^\s+AVISO toque 1 sem resposta$/m, 'o aviso da prova que passou sai no log')
  assert.doesNotMatch(local.log, /saldo confere/, 'o resto da saída da prova que passou, não')
  console.log('ok    sem parte, roda as que casam com o termo e mostra o aviso da que passou')

  const [primeira, segunda] = await Promise.all(caminhos.map((caminho, indice) => rodar('--parte', `${indice + 1}/2`, '--resultado', caminho)))
  assert.equal(primeira.status, 1, primeira.log)
  assert.match(primeira.log, /^TEMPO prova-c-trava\.mjs \(.*nenhuma linha de falha no log\)$/m)
  assert.doesNotMatch(primeira.log, /^FALHA/m, 'passar do tempo não sai como falha')
  assert.match(primeira.log, /4 descobertas, 1 ok, 0 falharam, 1 passaram do tempo, .*2 em outras partes/)
  const presa = JSON.parse(readFileSync(caminhos[0], 'utf8')).provas.find(({ situacao }) => situacao === 'tempo')
  assert.ok(presa.ms < 30_000, `a que segura o SIGTERM é encerrada à força, e a parte segue: ${presa.ms} ms`)

  assert.equal(segunda.status, 1, segunda.log)
  assert.match(segunda.log, /^FALHA prova-b-falha\.mjs \(código 1\)$/m)
  assert.match(segunda.log, /^TEMPO prova-d-falha-e-trava\.mjs \(.*o log já tinha linha de falha\)$/m)
  assert.match(segunda.log, /4 descobertas, 0 ok, 1 falharam, 1 passaram do tempo, .*2 em outras partes/)
  console.log('ok    o log separa a prova que passou do tempo da que falhou')

  const completa = await rodar('--conferir', entregas)
  assert.equal(completa.status, 1, 'prova caída derruba o resultado único, mesmo que o passo dela saia verde')
  assert.match(completa.log, /4 descobertas = 4 rodadas em 2 partes \+ 0 excetuadas/)
  assert.match(completa.log, /^parte 2 de 2: 0 ok, 1 falharam, 1 passaram do tempo\n {2}FALHA prova-b-falha\.mjs\n {2}TEMPO prova-d-falha-e-trava\.mjs$/m, 'o resultado único diz o que caiu e em que parte')
  for (const [semCaidaPor, status] of [['falhou', 1], ['tempo', 0]]) {
    for (const caminho of caminhos) writeFileSync(caminho, readFileSync(caminho, 'utf8').replaceAll(`"${semCaidaPor}"`, '"ok"'))
    assert.equal((await rodar('--conferir', entregas)).status, status, `a que passou do tempo também derruba, e sem nenhuma caída fica verde: ${semCaidaPor}`)
  }
  prova('9999-nova', '')
  const comNova = await rodar('--conferir', entregas)
  assert.equal(comNova.status, 1, comNova.log)
  assert.match(comNova.log, /prova-9999-nova\.mjs ficou de fora/)
  rmSync(caminhos[1])
  assert.match((await rodar('--conferir', entregas)).log, /a parte 2 de 2 não entregou resultado/)
  assert.match((await rodar('--conferir', join(raiz, 'vazia'))).log, /nenhuma parte entregou resultado/)
  for (const parte of ['3/2', '0/2', 'x']) assert.match((await rodar('--parte', parte)).log, /--parte pede k\/N/, `--parte ${parte} é recusada`)
  console.log('ok    a guarda roda sobre os arquivos que as partes entregam')

  for (const nome of ['sozinha-1', 'sozinha-2']) prova(nome, "import { mkdirSync, rmdirSync } from 'node:fs'\nmkdirSync('ocupado')\nsetTimeout(() => rmdirSync('ocupado'), 1_000)")
  const sozinhas = await rodar('sozinha')
  assert.equal(sozinhas.status, 0, `com PROVAS_PARALELO=1, uma por vez: ${sozinhas.log}`)
  console.log('ok    PROVAS_PARALELO diz quantas provas rodam por vez')
} finally { rmSync(raiz, { recursive: true, force: true }) }

// 4. O workflow: quem libera o merge espera todos os jobs, e nenhuma prova volta a ser cadastrada à mão.
const [, jobs] = ler('../../.github/workflows/console.yml').split(/^jobs:\n/m)
const [, ...blocos] = jobs.split(/^ {2}(?=[\w-]+:\n)/m)
const porNome = new Map(blocos.map((bloco) => [bloco.slice(0, bloco.indexOf(':')), bloco]))
const final = porNome.get('qualidade')
assert.ok(final, 'o resultado único se chama qualidade')
assert.doesNotMatch(final, /^ {4}name:/m, 'sem name, o check leva o nome do job')
assert.match(final, /^ {4}if: always\(\)$/m, 'roda também quando uma parte cai: pulado, passaria por verde')
assert.deepEqual(final.match(/(?<= )if: .+/g), ['if: always()', 'if: always()'], 'só o job e o último passo têm condição, e é a de rodar sempre')
assert.deepEqual(final.match(/^ {4}needs: \[(.+)\]$/m)[1].split(', ').sort(), [...porNome.keys()].filter((nome) => nome !== 'qualidade').sort(), 'espera todos os outros jobs')
assert.doesNotMatch(jobs, /continue-on-error/, 'o que falha não passa por verde')
for (const [job, linha, porque] of [
  ['verificar', '- run: bash ../scripts/deploy/console-deploy.test.sh', 'o teste do script de deploy barra o merge'],
  ['verificar', '- run: npm run verificacoes', 'lint e verificações barram o merge'],
  ['verificar', '- run: npm run build', 'pacote que não compila barra o merge'],
  ['provas', 'PROVAS_PARALELO: 2', 'com quatro por vez, a prova longa passa dos 180 s na máquina lenta'],
  ['qualidade', 'run: npm run provas -- --conferir "$RUNNER_TEMP/partes"', 'a guarda confere todas as provas'],
  ['qualidade', 'RESULTADOS: ${{ toJSON(needs.*.result) }}', 'o resultado único lê o de cada job'],
  ['qualidade', `jq -e 'all(. == "success")' <<< "$RESULTADOS"`, 'parte vermelha, cancelada ou pulada derruba o resultado único'],
  ['provas', 'overwrite: true', 'refazer a parte troca o resultado dela: com dois de mesmo nome, a guarda pode ler o antigo'],
]) assert.ok(porNome.get(job).split('\n').some((texto) => texto.trim() === linha), `${job}: ${porque}`)
assert.doesNotMatch(jobs, /ferramentas\/prova-/, 'prova não entra no workflow à mão: o executor acha todas')
const { scripts } = JSON.parse(ler('../package.json'))
assert.equal(scripts.qualidade, 'npm run verificacoes && npm run provas && npm run build', 'verificação nova entra em verificacoes, que é o que o CI roda')
console.log('ok    no workflow, qualidade espera todos os jobs e nenhuma prova é cadastrada à mão')
