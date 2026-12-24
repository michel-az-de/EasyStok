/* eslint-disable no-console */
// #3552: o cache de dependências do Vite (node_modules/.vite) é dividido entre as provas, que rodam ao mesmo tempo.
// O Vite apaga esse cache quando sobe com outra configuração, e a vizinha que ia abrir a primeira tela recebe 504 e
// nunca monta. Quem sobe o Vite com opção que muda a configuração do cache, ou com opções que não dá para ler aqui,
// precisa de `cacheDir` próprio. A regra lê o texto da chamada e não enxerga `root` de outra pasta.
//
//   node ferramentas/prova-3552-cache-do-vite.mjs
import assert from 'node:assert/strict'
import { readdirSync, readFileSync } from 'node:fs'

const pasta = new URL('./', import.meta.url)
const MUDA_O_CACHE = /\b(plugins|hmr|define|resolve|mode|configFile|optimizeDeps|assetsInclude)\s*[:,}]|\.\.\./
const opcoes = (fonte, inicio) => {
  let abertas = 0, fim = inicio
  do { if (fonte[fim] === '{') abertas++; if (fonte[fim] === '}') abertas--; fim++ } while (abertas > 0 && fim < fonte.length)
  return fonte.slice(inicio, fim)
}
const semCacheProprio = (fonte) => [...fonte.matchAll(/create(?:Vite)?Server\(\s*/g)]
  .map((achado) => opcoes(fonte, achado.index + achado[0].length))
  .filter((texto) => (!texto.startsWith('{') || MUDA_O_CACHE.test(texto)) && !/\bcacheDir\s*[:,}]/.test(texto))

for (const chamada of ['createServer({ server: { middlewareMode: true, hmr: false } })', 'createServer({ root, plugins })', 'createServer({ ...base })', 'createServer(opcoesDoVite)', 'createViteServer({ mode: "x" })'])
  assert.equal(semCacheProprio(chamada).length, 1, `a regra pega ${chamada}`)
for (const chamada of ['createServer({ root: raiz, server: { port: 1 } })', 'createServer({ cacheDir, plugins: [x] })'])
  assert.equal(semCacheProprio(chamada).length, 0, `a regra deixa passar ${chamada}`)

const soltas = readdirSync(pasta).filter((nome) => nome.endsWith('.mjs') && !import.meta.url.endsWith(nome))
  .flatMap((nome) => semCacheProprio(readFileSync(new URL(nome, pasta), 'utf8')).map((texto) => `${nome}: ${texto}`))
assert.deepEqual(soltas, [], `Vite com configuração própria e cache dividido:\n${soltas.join('\n')}`)
console.log('ok··· cada prova com Vite de configuração própria usa cache próprio')
