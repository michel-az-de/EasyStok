/* eslint-disable no-console */
// #3552: o cache de dependências do Vite (node_modules/.vite) é dividido entre as provas, que rodam ao mesmo tempo.
// O Vite apaga esse cache quando sobe com outra configuração, e a vizinha que ia abrir a primeira tela recebe 504 e
// nunca monta. Quem sobe o Vite com opção que muda a configuração do cache precisa de `cacheDir` próprio.
//
//   node ferramentas/prova-3552-cache-do-vite.mjs
import assert from 'node:assert/strict'
import { readdirSync, readFileSync } from 'node:fs'

const pasta = new URL('./', import.meta.url)
const MUDA_O_CACHE = /\b(plugins|hmr|define|resolve|mode|configFile|optimizeDeps|assetsInclude)\s*:/
const opcoes = (fonte, inicio) => {
  let abertas = 0, fim = inicio
  do { if (fonte[fim] === '{') abertas++; if (fonte[fim] === '}') abertas--; fim++ } while (abertas > 0 && fim < fonte.length)
  return fonte.slice(inicio, fim)
}
const semCacheProprio = (fonte) => [...fonte.matchAll(/createServer\((?=\{)/g)]
  .map((achado) => opcoes(fonte, achado.index + achado[0].length))
  .filter((texto) => MUDA_O_CACHE.test(texto) && !/\bcacheDir\s*:/.test(texto))

assert.equal(semCacheProprio('await createServer({ server: { middlewareMode: true, hmr: false } })').length, 1, 'a regra pega a configuração da queda')
assert.equal(semCacheProprio('await createServer({ root: raiz, server: { port: 1 } })').length, 0, 'a configuração padrão divide o cache sem apagar')

const soltas = readdirSync(pasta).filter((nome) => nome.endsWith('.mjs') && !import.meta.url.endsWith(nome))
  .flatMap((nome) => semCacheProprio(readFileSync(new URL(nome, pasta), 'utf8')).map((texto) => `${nome}: ${texto}`))
assert.deepEqual(soltas, [], `Vite com configuração própria e cache dividido:\n${soltas.join('\n')}`)
console.log('ok··· cada prova com Vite de configuração própria usa cache próprio')
