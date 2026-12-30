// Prova da #4026 (T2, T3, T5): dica do motivo do Botao, dica da faixa "passou para você" e atraso visível no celular.
// Estática, sem navegador. Roda com: node ferramentas/prova-4026-dicas.mjs
import { registerHooks } from 'node:module'
import { readFileSync } from 'node:fs'
import { fileURLToPath } from 'node:url'
import assert from 'node:assert/strict'

registerHooks({
  resolve(especificador, contexto, proximo) {
    if (especificador.startsWith('.') && !/\.[a-z]+$/i.test(especificador)) {
      try { return proximo(especificador + '.js', contexto) } catch { /* cai no original */ }
    }
    return proximo(especificador, contexto)
  },
})

const ler = (caminho) => readFileSync(fileURLToPath(new URL(`../src/${caminho}`, import.meta.url)), 'utf8')
const semComentarios = (t) => t.replace(/\/\*[\s\S]*?\*\//g, '').replace(/(^|[^:'"`])\/\/.*$/gm, '$1')
const caso = async (nome, fn) => { await fn(); console.log(`ok  ${nome}`) }

await caso('T2  o motivo do Botao fica à vista e no aria-describedby, nunca no title nativo', () => {
  const codigo = semComentarios(ler('componentes/Botao.jsx'))
  assert.doesNotMatch(codigo, /\stitle=/, 'Botao.jsx não escreve title=: o title de quem chama segue por ...resto')
  assert.equal((codigo.match(/aria-describedby=/g) ?? []).length, 1, 'um aria-describedby só')
  assert.match(codigo, /<span id=\{idMotivo\} className=\{css\.motivo\}>\{motivo\}<\/span>/, 'o motivo continua visível')
})

await caso('T2  o motivo visível quebra linha e nunca é cortado: sem Tooltip', () => {
  const css = semComentarios(ler('componentes/Botao.module.css'))
  const motivo = css.match(/\.motivo \{[^}]*\}/)[0]
  assert.doesNotMatch(motivo, /text-overflow|overflow:\s*hidden|white-space:\s*nowrap/, 'o motivo nunca vira reticências')
  assert.doesNotMatch(semComentarios(ler('componentes/Botao.jsx')), /Tooltip/)
})

const { faixaDaTransferencia } = await import('../src/dominio/faixaDeTransferencia.js')

await caso('T3  a faixa expõe a hora só quando a frase longa a traz', () => {
  const base = { motivo: 'Restrição alimentar' }
  assert.equal(faixaDaTransferencia({ ...base }).hora, null, 'padrão sem hora')
  assert.match(faixaDaTransferencia({ ...base, em: '2026-12-23T14:30:00' }).hora, /\d/, 'padrão com hora')
  assert.equal(faixaDaTransferencia({ ...base, origem: 'chat-site', em: '2026-12-23T14:30:00' }).hora, null, 'chat do site: a frase longa é o motivo')
  assert.equal(faixaDaTransferencia({ ...base, origem: 'reabertura', em: '2026-12-23T14:30:00' }).hora, null, 'reabertura: idem')
})

await caso('T3  a faixa lê o campo longoComHora da passagem, sem comparar strings', async () => {
  const { origemDaPassagem } = await import('../src/dominio/passagem.js')
  const base = { motivo: 'Restrição alimentar', em: '2026-12-23T14:30:00' }
  assert.equal(origemDaPassagem(base).longoComHora, true)
  assert.equal(origemDaPassagem({ motivo: 'x' }).longoComHora, false)
  for (const origem of ['chat-site', 'fila', 'reabertura']) assert.ok(!origemDaPassagem({ ...base, origem }).longoComHora, origem)
  assert.doesNotMatch(semComentarios(ler('dominio/faixaDeTransferencia.js')), /longo\s*!==/)
})

await caso('T3  a dica do aviso da conversa só abre sem corte quando diz mais que a frase à vista; os comentários não falam em title', () => {
  const barra = ler('features/atendimento/BarraModo.jsx')
  // #4070: a faixa saiu; o aviso que ficou segue a mesma regra.
  assert.match(barra, /<Tooltip texto=\{dica \|\| frase\} soSeCortado=\{!dica\}>/)
  for (const arquivo of ['dominio/faixaDeTransferencia.js', 'features/atendimento/BarraModo.jsx']) {
    assert.doesNotMatch(semComentarios(ler(arquivo)), /\stitle=/)
  }
  assert.doesNotMatch(ler('dominio/faixaDeTransferencia.js'), /`title`/, 'comentário de faixaDeTransferencia.js')
})

await caso('T5  celular: a espera atrasada do cabeçalho não cede às reticências', () => {
  const css = ler('features/atendimento/atendimento.module.css')
  const celular = css.match(/@media \(max-width: 759px\) \{[\s\S]*?\n\}/)[0]
  assert.match(celular, /\.apoioPrincipal \{[^}]*display:\s*flex/, 'a linha principal reparte o espaço')
  assert.match(celular, /\.identificacaoDoCabecalho \{[^}]*text-overflow:\s*ellipsis/, 'só a identificação leva as reticências')
  // #3437: a regra saiu do bloco do celular e vale em toda largura.
  assert.match(css, /^\.apoioUrgente > \* \{[^}]*flex:\s*none/m, 'a espera e o prazo não encolhem')
  assert.match(ler('features/atendimento/PainelAtendimento.jsx'), /className=\{css\.identificacaoDoCabecalho\}/)
})
