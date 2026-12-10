// #3678: densidade do Console. Guarda estática (Node puro): tokens de toque e de região, comanda fora da escala do palco
// e o palco fixando o Atendimento em 14 px.
import assert from 'node:assert/strict'
import { readFileSync } from 'node:fs'
import { test } from 'node:test'

const ler = (caminho) => readFileSync(new URL(`../${caminho}`, import.meta.url), 'utf8')
const tokens = ler('src/estilos/tokens.css')
const raiz = [...tokens.matchAll(/:root\s*\{([^}]*)\}/g)].map((m) => m[1]).join('\n')
const toque = tokens.match(/@media \(max-width: 759px\), \(pointer: coarse\)\s*\{([\s\S]*?)\n\}/)?.[1] ?? ''

test('tokens: 36 px e região de 48 px no desktop; 48 e 64 px no toque', () => {
  assert.match(raiz, /--toque:\s*36px/)
  assert.match(raiz, /--altura-regiao:\s*48px/)
  assert.match(toque, /--toque:\s*48px/)
  assert.match(toque, /--altura-regiao:\s*64px/)
})

test('tokens: a comanda mantém a escala própria (16 e 20 px)', () => {
  assert.match(tokens, /--t-comanda:\s*1rem/)
  assert.match(tokens, /--t-comandatitulo:\s*1\.25rem/)
})

test('comanda não usa a escala do Atendimento nem o título global', () => {
  const comanda = ler('src/features/ficha-cliente/comanda.module.css')
  for (const t of ['--t-atd', '--t-atdforte', '--t-titulo']) assert.ok(!comanda.includes(`var(${t})`), `comanda usa var(${t})`)
})

test('o palco fixa o Atendimento em 14 px', () => {
  assert.match(ler('src/app/moldura.module.css'), /--t-atd:\s*\.875rem/)
})
