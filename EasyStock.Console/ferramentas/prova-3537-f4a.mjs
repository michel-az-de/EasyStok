// #3537 F4a: o Novo pedido é um formulário em página única, sem passos Itens, Entrega e Revisar. Grade
// minmax(0,1fr) 360px com resumo e ação à direita; a ação fica no rodapé da janela. O combo abre com foco.
import { readFileSync } from 'node:fs'
import { resolve } from 'node:path'
import assert from 'node:assert/strict'

const raiz = resolve(import.meta.dirname, '../src')
const ler = (caminho) => readFileSync(resolve(raiz, caminho), 'utf8')
const tela = ler('app/NovoPedidoJanela.jsx')
const estilo = ler('app/novoPedidoJanela.module.css')
const combo = ler('features/novo-pedido/ClienteDoPedido.jsx')
const busca = ler('componentes/BuscaComSugestoes.jsx')

assert.ok(!/PASSOS|Continuar|Passos do pedido|'Entrega e pagamento'/.test(tela), 'sem os passos Itens, Entrega e Revisar')
assert.ok(/className=\{css\.formulario\}/.test(tela), 'um formulário rolável em página única')
assert.match(estilo, /\.tres\s*\{[^}]*grid-template-columns:\s*minmax\(0,\s*1\.15fr\)\s*minmax\(0,\s*1fr\)\s*minmax\(0,\s*380px\)/, 'grade cardápio, centro e resumo à direita (380 px)')
assert.match(estilo, /\.tres\s*\{[^}]*grid-template-columns:\s*minmax\(0,\s*1fr\)\s*;[^}]*grid-template-areas:\s*\"cardapio\" \"centro\" \"resumo\"/, 'abaixo de 760 px de contêiner (390 px), uma coluna: cardápio, centro e resumo')
// #3537 F8a: reapontada. Antes exigia o resumo fixo embaixo em 390, que cobria o formulário; agora quem fica à mão é a
// ação, no rodapé fixo da janela, e o resumo não é fixo no celular.
assert.doesNotMatch(estilo, /\.resumoFixo\s*\{[^}]*position:\s*(fixed|sticky)/, 'no celular o resumo não é fixo')
assert.match(tela, /<Casca [^\n]*segurarFechamento=\{registrando\}[^\n]*rodape=\{rodape\}/, 'a ação fica no rodapé fixo da janela')
assert.ok(!/border-left:\s*\d+px\s+solid/.test(estilo), 'sem borda colorida só à esquerda (D14)')
assert.match(tela, /className=\{css\.resumoFixo\}/, 'o resumo fica no lado direito')
assert.match(tela, /focarCombo/, 'sem cliente, o combo recebe o foco ao abrir')
assert.match(combo, /focarCombo/, 'o combo do cliente aceita o foco inicial')
assert.match(busca, /autoFocus/, 'a busca aceita autoFocus sem mudar o padrão')
console.log('ok prova-3537-f4a: formulário em página única, grade 360 px, ação no rodapé e foco no combo')
