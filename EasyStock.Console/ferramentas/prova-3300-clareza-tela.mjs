/* eslint-disable no-console */
// Prova da #3300 (F2, F4, F5, F6) por leitura do código. A medida no navegador (390 e 1440) está na PR.
import { assert, caso, fim, fonte } from './prova-2944-base.mjs'

const thread = fonte('features/atendimento/Thread.jsx')
const css = fonte('features/atendimento/atendimento.module.css')
const composer = fonte('features/atendimento/Composer.jsx')

await caso('F2: a divisória tem a parte longa separada, que some no celular', () => {
  assert.match(thread, /className=\{css\.divisoriaResto\}/)
  assert.match(css, /@media \(max-width: 759px\)[^}]*\{\s*\.divisoriaResto \{ display: none; \}/)
})

await caso('F2: a divisória fica numa linha só, com reticência', () => {
  assert.match(css, /\.divisoriaAtendimento > span \{[^}]*white-space: nowrap;[^}]*text-overflow: ellipsis;/)
})

await caso('F4: o Assumir do cabeçalho é secundário e não disputa com o Enviar (#4070)', () => {
  assert.match(fonte('features/atendimento/BarraModo.jsx'), /variante="secundario" className=\{css\.assumir\}/)
})


await caso('F6: o rótulo visível da nota cede em coluna estreita e o aria-label segue completo', () => {
  assert.match(composer, /aria-label=\{notaEmRascunho \? 'Retomar nota interna' : 'Nota interna'\}/)
  assert.match(composer, /<span className=\{css\.rotuloBotao\}>\{notaEmRascunho \? 'Retomar nota' : 'Nota'\}<\/span>/)
  // #4070: quem decide é a largura da coluna do campo, não a da janela.
  assert.match(css, /@container composer \(max-width: 519px\) \{\s*\.rotuloBotao \{ display: none; \}/)
})

fim()
