/* eslint-disable no-console */
// Prova da issue #4003: polimento do Atendimento. Fixa o sistema de movimento (keyframes globais, nada local,
// só tokens, saída animada pelo mesmo hook) e a troca do `title` nativo por Tooltip. Estática, no molde da
// prova-2762: lê o código como texto. Roda sozinha no `npm run provas` (rodar-provas.mjs descobre por glob).
//
//   node ferramentas/prova-4003-movimento.mjs
//
// O escopo mora nas constantes abaixo. Hoje vale para os arquivos do pacote F; o fechamento (F12), depois que A3 e
// B2 estiverem mergeados, liga a lista inteira trocando LIGAR_ESCOPO_COMPLETO para true.

import { readFileSync, readdirSync } from 'node:fs'
import assert from 'node:assert/strict'

const SRC = new URL('../src/', import.meta.url)
const fonte = (caminho) => readFileSync(new URL(caminho, SRC), 'utf8')
const semComentario = (css) => css.replace(/\/\*[\s\S]*?\*\//g, '')
const regra = (css, seletor) => {
  const escapado = seletor.replace(/[.*+?^${}()|[\]\\]/g, '\\$&')
  return [...semComentario(css).matchAll(new RegExp(`(?:^|\\n|\\})\\s*${escapado}\\s*\\{([^}]*)\\}`, 'g'))].map((m) => m[1]).join(' ')
}
const keyframesDe = (css) => new Set([...semComentario(css).matchAll(/@keyframes\s+([\w-]+)/g)].map((m) => m[1]))

let passou = 0
const falhas = []
const confere = (descricao, fn) => {
  try { fn(); passou += 1; console.log(`  ok  ${descricao}`) } catch (erro) { falhas.push(descricao); console.log(`  XX  ${descricao}\n      ${String(erro.message).split('\n').slice(0, 12).join('\n      ')}`) }
}

// ---------- escopo ----------
const LIGAR_ESCOPO_COMPLETO = true
const FOLHAS_DO_PACOTE_F = [
  'componentes/Popover.module.css', 'componentes/Modal.module.css', 'componentes/ModalFrete.module.css', 'componentes/Toast.module.css',
  'componentes/Vazio.module.css', 'componentes/PainelMovel.module.css', 'componentes/Combobox.module.css', 'componentes/MenuDaConta.module.css',
  'componentes/CaminhoDaPessoa.module.css', 'app/moldura.module.css',
]
const PASTAS_DO_ESCOPO_COMPLETO = ['features/atendimento', 'features/ficha-cliente']
const JSX_DO_PACOTE_F_SEM_TITLE = ['componentes/MenuDaConta.jsx', 'componentes/MenuDeAcoes.jsx', 'componentes/NomeDoContato.jsx', 'componentes/Pilula.jsx']

const listar = (pasta, fim) => readdirSync(new URL(pasta + '/', SRC), { withFileTypes: true })
  .filter((e) => e.isFile() && e.name.endsWith(fim)).map((e) => `${pasta}/${e.name}`)
const FOLHAS = [...FOLHAS_DO_PACOTE_F, ...(LIGAR_ESCOPO_COMPLETO ? PASTAS_DO_ESCOPO_COMPLETO.flatMap((p) => listar(p, '.module.css')) : [])]
const JSX_SEM_TITLE = [...JSX_DO_PACOTE_F_SEM_TITLE, ...(LIGAR_ESCOPO_COMPLETO ? PASTAS_DO_ESCOPO_COMPLETO.flatMap((p) => listar(p, '.jsx')) : [])]

const base = fonte('estilos/base.css')
const globais = keyframesDe(base)

// Declarações `animation`/`animation-name`/`transition` de uma folha, com var(...) tirado dos valores.
const declaracoes = (css) => [...semComentario(css).matchAll(/(?<![\w-])(animation(?:-name)?|transition(?:-[a-z-]+)?)\s*:\s*([^;}]+)/g)]
  .map(([, propriedade, valor]) => ({ propriedade, valor: valor.trim() }))
const semVar = (valor) => { let v = valor; while (/var\([^()]*\)/.test(v)) v = v.replace(/var\([^()]*\)/g, ' '); return v }

// ---------- 1. base.css ----------

confere('1. base.css: os 7 keyframes novos, os 9 de antes e o bloco de movimento reduzido intacto', () => {
  for (const nome of ['surgirDeCima', 'surgirDeBaixo', 'surgirDaDireita', 'abrirDoGatilho', 'deslizarDeBaixo', 'deslizarDaDireita', 'sumirParaBaixo',
    'surgir', 'surgirDeLado', 'esmaecer', 'estalar', 'pulsar', 'sumir', 'girar', 'respirar', 'realcar']) assert.ok(globais.has(nome), `falta @keyframes ${nome}`)
  assert.match(base, /@keyframes deslizarDeBaixo\s*\{\s*from\s*\{\s*transform:\s*translateY\(100%\)[^}]*\}\s*to\s*\{\s*transform:\s*none/)
  assert.match(base, /@keyframes sumirParaBaixo\s*\{\s*to\s*\{\s*opacity:\s*0;\s*transform:\s*translateY\(4px\)/)
  const antes = base.slice(0, base.indexOf('@media (prefers-reduced-motion: reduce)'))
  assert.ok(antes.lastIndexOf('@keyframes sumirParaBaixo') > antes.lastIndexOf('@keyframes realcar'), 'os novos ficam depois de realcar e antes do bloco reduzido')
  const bloco = base.slice(base.indexOf('@media (prefers-reduced-motion: reduce)'))
  assert.match(bloco, /animation-duration:\s*\.001ms\s*!important/)
  assert.match(bloco, /animation-iteration-count:\s*1\s*!important/)
  assert.match(bloco, /transition-duration:\s*\.001ms\s*!important/)
  assert.equal(base.match(/prefers-reduced-motion/g).length, 1, 'só o bloco global fala de movimento reduzido')
})

// ---------- 2 a 5. folhas do escopo ----------

confere('2. zero @keyframes nas folhas do escopo (tudo vem de base.css)', () => {
  const locais = FOLHAS.filter((f) => keyframesDe(fonte(f)).size > 0).map((f) => `${f}: ${[...keyframesDe(fonte(f))].join(', ')}`)
  assert.deepEqual(locais, [])
})

confere('3. toda animation usa global(nome) e o nome existe em base.css', () => {
  const erros = []
  for (const f of FOLHAS) {
    for (const { propriedade, valor } of declaracoes(fonte(f)).filter((d) => d.propriedade.startsWith('animation'))) {
      if (/^(none|inherit|initial|unset)$/.test(valor) || propriedade !== 'animation' && propriedade !== 'animation-name') continue
      const nomes = [...valor.matchAll(/\bglobal\(\s*([\w-]+)\s*\)/g)].map((m) => m[1])
      if (!nomes.length) erros.push(`${f}: ${propriedade}: ${valor} (sem global())`)
      for (const nome of nomes) if (!globais.has(nome)) erros.push(`${f}: global(${nome}) não existe em base.css`)
    }
  }
  assert.deepEqual(erros, [])
})

confere('4. infinite só com global(girar) ou global(respirar), no máximo 3 no escopo', () => {
  const todos = FOLHAS.flatMap((f) => declaracoes(fonte(f)).filter((d) => /\binfinite\b/.test(d.valor)).map((d) => ({ f, ...d })))
  const soltos = todos.filter((d) => !/global\((girar|respirar)\)/.test(d.valor)).map((d) => `${d.f}: ${d.valor}`)
  assert.deepEqual(soltos, [], 'animação infinita que não é espera')
  assert.ok(todos.length <= 3, `${todos.length} animações infinitas no escopo (máximo 3)`)
})

confere('5. nenhum tempo em ms/s nem cubic-bezier em animation/transition (só var(--dur-*) e var(--ease-*))', () => {
  const literais = []
  for (const f of FOLHAS) {
    for (const { propriedade, valor } of declaracoes(fonte(f))) {
      if (/(?<![\w.-])\d*\.?\d+m?s(?![\w-])|cubic-bezier\(/.test(semVar(valor))) literais.push(`${f}: ${propriedade}: ${valor}`)
    }
  }
  assert.deepEqual(literais, [])
})

// ---------- 6. title nativo ----------

confere('6. zero title= nativo (exceto iframe) nos arquivos do escopo', () => {
  const achados = []
  for (const f of JSX_SEM_TITLE) {
    const codigo = fonte(f).replace(/\/\*[\s\S]*?\*\//g, ' ').replace(/(^|[^:])\/\/[^\n]*/g, '$1')
    for (const m of codigo.matchAll(/\stitle=/g)) {
      if (/<iframe\b[^<>]*$/.test(codigo.slice(Math.max(0, m.index - 200), m.index))) continue
      achados.push(`${f}:${codigo.slice(0, m.index).split('\n').length}`)
    }
  }
  assert.deepEqual(achados, [])
})

// ---------- 7. saída animada ----------

confere('7. saída: useSaida (150 ms), .saindo no Popover e no MenuDaConta, inert no Popover, donos importam o hook', () => {
  assert.match(fonte('hooks/useSaida.js'), /export const SAIDA_MS = 150\b/)
  assert.match(fonte('hooks/useSaida.js'), /export function useSaida\(/)
  for (const f of ['componentes/Popover.module.css', 'componentes/MenuDaConta.module.css']) {
    const saindo = regra(fonte(f), '.saindo')
    assert.match(saindo, /animation:\s*global\(sumir\)\s+var\(--dur-curta\)\s+var\(--ease-entrada\)/, `${f}: .saindo`)
    assert.match(saindo, /pointer-events:\s*none/, `${f}: .saindo não recebe clique`)
    assert.match(fonte(f), /animation:\s*global\(abrirDoGatilho\)\s+var\(--dur-media\)/, `${f}: a entrada dura mais que a saída (ADR-0063 D4)`)
  }
  const popover = fonte('componentes/Popover.jsx')
  assert.match(popover, /saindo/)
  assert.match(popover, /\binert\b/, 'a cópia que sai fica inerte')
  assert.match(popover, /aria-hidden=\{saindo\s*\?\s*'true'\s*:\s*undefined\}|aria-hidden=\{saindo[^}]*\}|aria-hidden="true"/, 'e escondida do leitor de tela')
  for (const f of ['componentes/MenuDeAcoes.jsx', 'componentes/MenuDaConta.jsx']) assert.match(fonte(f), /import\s*\{[^}]*\buseSaida\b[^}]*\}\s*from\s*'[^']*hooks\/useSaida'/, `${f} usa useSaida`)
})

// ---------- 8. cabeçalho da conversa (liga com o pacote A1) ----------

if (LIGAR_ESCOPO_COMPLETO) {
  confere('8. cabeçalho: sem FaixaVeioDe; marca Novo e small no mesmo h2; CaminhoDaPessoa emLinha dentro do small', () => {
    const painel = fonte('features/atendimento/PainelAtendimento.jsx')
    assert.doesNotMatch(painel, /FaixaVeioDe/)
    assert.throws(() => fonte('features/atendimento/FaixaVeioDe.jsx'), /ENOENT/, 'FaixaVeioDe.jsx foi apagado')
    const h2 = painel.match(/<h2[\s\S]*?<\/h2>/)?.[0] ?? ''
    assert.match(h2, /\{clienteNovo && <span className=\{css\.seloNovo\}>\{novo\}\{restoDoNovo && <span className=\{css\.restoDoSelo\}> · \{restoDoNovo\}<\/span>\}<\/span>\}/)
    assert.match(h2, /<small[\s\S]*<\/small>/)
    assert.match(h2.match(/<small[\s\S]*?<\/small>/)?.[0] ?? '', /<CaminhoDaPessoa[^>]*\bemLinha\b/)
  })
}

// ---------- 9. CaminhoDaPessoa ----------

// A C6 da prova-2185 mede a coluna da conversa na chegada: com o `surgir` (escala .985) ela dava 867 px no lugar de 880.
confere('10. quem ocupa largura no fluxo entra sem escala: coluna, modal, balão, faixas e comanda usam surgirDeBaixo', () => {
  assert.match(base, /@keyframes surgirDeBaixo\s*\{\s*from\s*\{\s*opacity:\s*0;\s*transform:\s*translateY\(8px\);\s*\}\s*to\s*\{\s*opacity:\s*1;\s*transform:\s*none;\s*\}\s*\}/)
  for (const folha of ['app/moldura.module.css', 'componentes/Modal.module.css', 'componentes/ModalFrete.module.css', 'componentes/PainelMovel.module.css', 'componentes/Vazio.module.css',
    'features/atendimento/atendimento.module.css', 'features/atendimento/composerAnexos.module.css', 'features/ficha-cliente/comanda.module.css']) {
    assert.doesNotMatch(semComentario(fonte(folha)), /global\(surgir\)/, `${folha}: entrada com escala`)
  }
  assert.match(regra(fonte('app/moldura.module.css'), '.palcoTres > .coluna'), /global\(surgirDeBaixo\)/)
})

confere('9. CaminhoDaPessoa: a seta mora dentro da etapa, antes do texto, e a etapa não quebra por dentro', () => {
  const jsx = fonte('componentes/CaminhoDaPessoa.jsx')
  const etapa = jsx.match(/<span key=\{[^}]*\} className=\{etapa\}>([\s\S]*?)<\/span>\s*\)/)?.[1] ?? ''
  assert.match(etapa, /arrow-right/, 'o arrow-right está dentro do className={etapa}')
  assert.ok(etapa.indexOf('arrow-right') < etapa.indexOf('<Texto'), 'a seta vem antes do passo')
  assert.match(jsx, /emLinha = false, canalAtual/)
  const css = fonte('componentes/CaminhoDaPessoa.module.css')
  assert.match(regra(css, '.etapa'), /display:\s*inline-flex/)
  assert.match(regra(css, '.passo'), /white-space:\s*nowrap/)
  assert.match(regra(css, '.passo'), /text-overflow:\s*ellipsis/)
})

console.log(`\n${passou} ok, ${falhas.length} falha(s)`)
if (falhas.length) process.exit(1)
