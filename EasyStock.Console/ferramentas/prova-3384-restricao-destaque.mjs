// #3384 (r4 P1-3): a restrição alimentar só tingia a pílula; a frase "Sem lactose: confira os ingredientes" saía
// cinza como qualquer outra. A barra dá à linha da restrição o tom de risco, em vermelho (spec da fatia D), sem laranja.
import assert from 'node:assert/strict'
import { readFileSync } from 'node:fs'
import { registerHooks } from 'node:module'
registerHooks({
  resolve(spec, contexto, proximo) {
    if (spec.startsWith('.') && !/\.[a-z]+$/i.test(spec)) {
      try { return proximo(spec + '.js', contexto) } catch { /* resolução normal */ }
    }
    return proximo(spec, contexto)
  },
})
const { resumoDoModo } = await import('../src/dominio/resumoDoModo.js')
const conversa = { id: 1, mensagens: [{ dir: 'in', texto: 'ela não pode lactose' }] }
const restricao = { chave: 'restricao', rotulo: 'Restrição alimentar', tom: 'aviso', texto: 'Sem lactose: confira os ingredientes' }

const r = resumoDoModo(conversa, false, false, { motivo: restricao })
assert.equal(r.motivo, 'restricao', 'o resumo diz que o motivo é a restrição')
assert.equal(r.linha, 'Sem lactose: confira os ingredientes')
assert.equal(resumoDoModo(conversa, false, false, { motivo: null }).motivo, null, 'sem motivo, nada a destacar')

const barra = readFileSync(new URL('../src/features/atendimento/BarraModo.jsx', import.meta.url), 'utf8')
assert.match(barra, /const restricao = motivo\?\.chave === 'restricao'/, 'a barra reconhece a restrição pelo motivo')
assert.match(barra, /restricao \? `\$\{css\.avisoDaConversa\} \$\{css\.avisoDeRisco\}`/, 'e destaca a linha dela')
const painel = readFileSync(new URL('../src/features/atendimento/PainelAtendimento.jsx', import.meta.url), 'utf8')
assert.match(painel, /\{barraModo\('aviso'\)\}/, 'a linha da restrição é desenhada na conversa')
const estilo = readFileSync(new URL('../src/features/atendimento/atendimento.module.css', import.meta.url), 'utf8')
const regra = estilo.match(/\.avisoDeRisco\s*\{([^}]*)\}/)
assert.ok(regra, 'existe o tom de aviso da frase')
assert.match(regra[1], /color:\s*var\(--erro\)/, 'vermelho, não laranja de ação')
assert.doesNotMatch(regra[1], /border-left|--marca/, 'sem borda só à esquerda e sem a cor de ação')
console.log('prova-3384-restricao-destaque: ok')
