// #4067: o Console é grafite. O marrom saiu de botão, link, fundo e linha; a cor quente ficou só no destaque
// (conversa nova e contador). A prova mede a cor de cada token nos dois temas, então um marrom de volta reprova.
import assert from 'node:assert/strict'
import { globSync, readFileSync } from 'node:fs'
import { resolve } from 'node:path'

const raiz = resolve(import.meta.dirname, '../src')
const css = readFileSync(resolve(raiz, 'estilos/tokens.css'), 'utf8')
const tokens = Object.fromEntries([...css.matchAll(/^\s*--([\w-]+):\s*([^;]+);/gm)].map((m) => [m[1], m[2]]))
const cores = (nome) => {
  const achadas = tokens[nome]?.match(/#[\da-f]{6}/gi)
  assert.ok(achadas?.length, `token ausente ou sem cor: --${nome}`)
  return achadas
}
// Distância entre o canal mais forte e o mais fraco: 0 é cinza puro; o marrom antigo (#A25803) dava 159.
const vivacidade = (hex) => {
  const canais = [1, 3, 5].map((i) => parseInt(hex.slice(i, i + 2), 16))
  return Math.max(...canais) - Math.min(...canais)
}

const NEUTROS = ['fundo', 'papel', 'elevado', 'creme', 'chao-conversa', 'preenchimento', 'preenchimento-forte', 'atd-fundo', 'atd-superficie', 'atd-realce',
  'linha', 'linha-media', 'linha-forte', 'tinta', 'tinta-2', 'tinta-3', 'marca', 'marca-forte', 'marca-claro', 'marca-contraste', 'acao', 'acao-forte', 'sobre-acao',
  'c-site', 'canal-site-fundo', 'avatar-fundo']
for (const nome of NEUTROS) for (const hex of cores(nome)) assert.ok(vivacidade(hex) <= 14, `--${nome} deixou de ser neutro: ${hex}`)

// O destaque é a única cor quente da marca: aparece no que é novo, e só nele.
for (const nome of ['destaque', 'destaque-claro', 'destaque-pico']) assert.equal(cores(nome).length, 2, `--${nome} precisa das duas cores, claro e escuro`)
assert.ok(vivacidade(cores('destaque')[0]) > 100, 'o destaque é laranja vivo')
assert.equal(tokens['marca-pico'], undefined, 'o pico do pisca é do destaque')

const fila = readFileSync(resolve(raiz, 'features/caixa-de-entrada/caixa.module.css'), 'utf8').replace(/\/\*[\s\S]*?\*\//g, '')
const pisca = fila.match(/@keyframes piscaDoNovo\s*\{[\s\S]*?\n\}/)?.[0] ?? ''
assert.match(pisca, /var\(--destaque-claro\)/, 'a conversa nova pisca no destaque')
assert.match(pisca, /var\(--destaque-pico\)/)
assert.doesNotMatch(pisca, /--marca/)

// O anel de foco é um só, fino e cinza: com a marca em grafite, o anel de 3 px virava moldura preta em volta do campo.
assert.match(tokens['anel-foco'] ?? '', /^var\(--b-2\) solid var\(--tinta-3\)$/, 'o anel de foco sai do token --anel-foco')
for (const arquivo of globSync('**/*.css', { cwd: raiz })) {
  const regras = readFileSync(resolve(raiz, arquivo), 'utf8').replace(/\/\*[\s\S]*?\*\//g, '').matchAll(/([^{}]*:focus[^{}]*)\{([^{}]*)\}/g)
  for (const [, seletor, corpo] of regras) assert.doesNotMatch(corpo, /outline:[^;]*solid var\(--(?:marca|tinta)\)/, `${arquivo}: ${seletor.trim()} desenha anel próprio`)
}

// A barra do navegador acompanha o fundo.
const pagina = readFileSync(resolve(raiz, '../index.html'), 'utf8')
const [claro, escuro] = cores('fundo').map((c) => c.toLowerCase())
assert.match(pagina, new RegExp(`theme-color" content="${claro}" media="\\(prefers-color-scheme: light`))
assert.match(pagina, new RegExp(`theme-color" content="${escuro}" media="\\(prefers-color-scheme: dark`))
console.log(`#4067: ${NEUTROS.length} tokens em grafite nos dois temas; laranja só no destaque.`)
