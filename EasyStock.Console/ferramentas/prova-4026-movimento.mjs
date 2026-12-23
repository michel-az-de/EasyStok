/* eslint-disable no-console */
// Prova da #4026 (T6): movimento pelos tokens e uma declaração só de SAIDA_MS. Estática.
// Roda com: node ferramentas/prova-4026-movimento.mjs
import { readdirSync, readFileSync } from 'node:fs'
import { assert, caso, fim, fonte } from './prova-2944-base.mjs'

const lembretes = fonte('features/lembretes/lembretes.module.css')
const aviso = fonte('componentes/Aviso.jsx')
const toast = fonte('componentes/Toast.jsx')
const saida = fonte('hooks/useSaida.js')

await caso('T6: o balanço do lembrete usa --dur-longa e --ease-padrao, sem duração literal', () => {
  assert.match(lembretes, /\.balanca \{ animation: balancar var\(--dur-longa\) var\(--ease-padrao\); \}/)
})
await caso('T6: SAIDA_MS é declarado só em useSaida; Aviso e Toast importam', () => {
  assert.match(saida, /export const SAIDA_MS = 150/)
  const sem = (t) => t.replace(/\/\*[\s\S]*?\*\//g, '').replace(/(^|[^:'"`])\/\/.*$/gm, '$1')
  const raiz = new URL('../src/', import.meta.url)
  const donos = readdirSync(raiz, { recursive: true }).filter((f) => /\.(js|jsx)$/.test(f)).map((f) => f.replaceAll('\\', '/'))
    .filter((f) => /\bSAIDA_MS\s*=/.test(sem(readFileSync(new URL(f, raiz), 'utf8'))))
  assert.deepEqual(donos, ['hooks/useSaida.js'], 'SAIDA_MS declarado em outro arquivo de src')
  for (const f of [aviso, toast]) {
    assert.doesNotMatch(f, /const SAIDA_MS\s*=/)
    assert.match(f, /import \{[^}]*SAIDA_MS[^}]*\} from '\.\.\/hooks\/useSaida'/)
  }
})
fim()
