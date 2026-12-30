// Prova da #2258: padrões de sistema da auditoria de UX/UI (Casa da Baba, 05/11) nos componentes.
//
// Cobre as regras que valem para todas as telas: "Sair sem salvar?" ao fechar um
// formulário com dados (F4, T17), botão desabilitado com cara de desabilitado e com o motivo
// escrito (P6, T14), erro sob o campo ligado por aria-describedby e com contorno visível (T12),
// texto à esquerda e dinheiro à direita (T15). O desenho em si é conferido no navegador.
//
// Roda com: node ferramentas/prova-2258-componentes.mjs
// Contra outra árvore (ex.: o master, para ver o Red): PROVA_SRC=<pasta src> node ferramentas/prova-2258-componentes.mjs

import { readFileSync } from 'node:fs'
import { pathToFileURL } from 'node:url'
import assert from 'node:assert/strict'

const base = process.env.PROVA_SRC ? pathToFileURL(process.env.PROVA_SRC.replace(/[\\/]?$/, '/')) : new URL('../src/', import.meta.url)
const ler = (caminho) => readFileSync(new URL(caminho, base), 'utf8')
const regra = (texto, seletor) => {
  const inicio = texto.indexOf(`${seletor} {`)
  assert.notEqual(inicio, -1, `regra ${seletor} não encontrada`)
  return texto.slice(inicio, texto.indexOf('}', inicio))
}
let ok = 0
const falhas = []
const caso = (nome, fn) => {
  try { fn(); ok++; console.log(`ok    ${nome}`) } catch (erro) { falhas.push(nome); console.log(`FALHA ${nome}\n      ${erro.message.split('\n')[0]}`) }
}

caso('F4/T17: o Modal pergunta antes de descartar o que foi digitado', () => {
  const modal = ler('componentes/Modal.jsx')
  assert.match(modal, /confirmarDescarte = false/)
  assert.match(modal, /Sair sem salvar\?/)
  // #4133: a pergunta é a `PerguntaNoRodape`; a opção segura tem o foco e o "sim" nasce como perigo.
  assert.match(modal, /varianteDoSim = 'perigo'/)
  assert.match(modal, /autoFocus onClick=\{aoVoltar\}>\{voltar\}<\/Botao>/)
  assert.match(modal, /voltar="Continuar"/)
  assert.match(modal, /confirmar="Sair"/)
  // Esc (evento cancel/close do <dialog>) e o × passam pela mesma pergunta.
  assert.match(modal, /if \(descarteRef\.current && !perguntandoRef\.current\) \{ abrirPergunta\(\)/)
  // banca a11y: "Continuar" devolve o foco ao campo que estava em edição.
  assert.match(modal, /voltar="Continuar" aoVoltar=\{voltarAEdicao\}/)
  assert.match(modal, /campo\?\.focus\(/)
})

caso('F4/T17: fechar caixa e lançar entrada/saída usam a pergunta', () => {
  assert.match(ler('features/gestao/caixa/ModalFecharCaixa.jsx'), /confirmarDescarte=\{centavosContado != null && !pergunta\}/)
  assert.match(ler('features/gestao/caixa/AbaCaixaApi.jsx'), /confirmarDescarte=\{digitado\}/)
})

caso('P6/T14: desabilitado não tem o mesmo fundo do botão ativo', () => {
  const css = ler('componentes/Botao.module.css')
  const desabilitado = regra(css, '.botao:disabled')
  assert.doesNotMatch(desabilitado, /var\(--preenchimento\)/)
  assert.match(desabilitado, /dashed/)
  assert.match(desabilitado, /cursor: not-allowed/)
})

caso('P6/T14: o motivo do desabilitado fica escrito e é lido pelo leitor de tela', () => {
  const botao = ler('componentes/Botao.jsx')
  assert.match(botao, /motivo/)
  assert.match(botao, /aria-describedby/)
  assert.match(botao, /id=\{idMotivo\}/)
})

caso('T12: erro sob o campo, ligado por aria-describedby, com aria-invalid e contorno', () => {
  const campo = ler('componentes/Campo.jsx')
  assert.match(campo, /\$\{id\}-erro/)
  assert.match(campo, /aria-invalid=\{erro \? true : undefined\}/)
  assert.match(campo, /role="alert"/)
  assert.match(regra(ler('componentes/Campo.module.css'), ".controle[aria-invalid='true']"), /var\(--erro\)/)
})

caso('T12/T13: o nome em edição não some no erro, recebe o foco e tem dica e limite', () => {
  const emLinha = ler('features/ficha-cliente/CampoEmLinha.jsx')
  assert.match(emLinha, /aria-describedby=\{erro \? idErro : undefined\}/)
  // #2734 (A06): o foco volta só quando o erro não vem do blur (semFoco).
  assert.match(emLinha, /if \(erro && editando && !semFoco\.current\) inputRef\.current\?\.focus\(\)/)
  assert.match(emLinha, /placeholder=\{dica\}/)
  // #2734 (A09): sem maxLength; o limite vira mensagem que trava o confirmar.
  assert.doesNotMatch(emLinha, /maxLength=/)
  assert.match(emLinha, /Use até \$\{limite\} caracteres/)
  const comErro = regra(ler('features/ficha-cliente/cliente.module.css'), '.controleComErro')
  // #2185 (R17): os 2 px da borda vêm do token --b-2.
  assert.match(comErro, /box-shadow: inset 0 0 0 var\(--b-2\) var\(--erro\)/)
})

caso('T15: telefone e CEP à esquerda, só dinheiro à direita', () => {
  const css = ler('componentes/CampoMascarado.module.css')
  assert.match(regra(css, '.controle'), /text-align: left/)
  assert.match(regra(css, ".controle[data-tipo='moeda']"), /text-align: right/)
})

console.log(`\n${ok} ok, ${falhas.length} falha(s)`)
if (falhas.length) process.exit(1)
