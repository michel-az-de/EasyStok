// #3537 (F3): Novo pedido em tela cheia. Data da janela no campo, "Novo pedido" sem cliente, pedido em andamento com
// caminho para abrir, e comanda nova quando o pedido encerra com a janela aberta. Prova de código: lê as fontes.
//   node --import ./ferramentas/ambienteDoVite.mjs ferramentas/prova-3537-f3.mjs
import assert from 'node:assert/strict'
import { readFileSync } from 'node:fs'

const ler = (p) => readFileSync(new URL(`../src/${p}`, import.meta.url), 'utf8')

// 1. A data do campo é a da janela escolhida; a tecla não limpa a janela; só outra data completa a desfaz.
{
  const seletor = ler('features/ficha-cliente/SeletorJanelaApi.jsx')
  assert.match(seletor, /dataNoCampo\(/, 'o campo mostra a data da janela escolhida')
  assert.match(seletor, /dataLimpaAJanela\(/, 'só outra data completa desfaz a escolha')
  assert.doesNotMatch(seletor, /setData\(e\.target\.value\); aoEscolher\(null\)/, 'digitar a data não pode limpar a janela a cada tecla')
}

// 2. "Novo pedido" de Pedidos abre a tela cheia direto, sem o seletor de cliente; o combo escolhe o cliente.
{
  const pedidos = ler('features/gestao/cadastros/PainelPedidos.jsx')
  assert.doesNotMatch(pedidos, /escolherCliente\(true\)/, 'o botão não abre mais o seletor antes da tela')
  assert.match(pedidos, /novoPedido\.abrirSemCliente\(\)/, 'o botão abre a janela sem cliente')
  assert.match(ler('aplicacao/novoPedidoDoCliente.js'), /abrirSemCliente/, 'o hook expõe a abertura sem cliente')
  assert.match(ler('aplicacao/acoesApi.js'), /abrirJanelaSemCliente:/, 'a ação prepara a janela sem conversa')
}

// 3. Janela sem cliente: a tela mostra o combo (ClienteDoPedido) e não a montagem; o cliente escolhido segue o fluxo existente.
{
  const janela = ler('app/NovoPedidoJanela.jsx')
  assert.match(janela, /const semCliente = !janelaDaApi\.conversaId/, 'a janela sem conversa não busca montagem')
  assert.match(janela, /useAcoesSemCliente\(useAcoes\(\), semCliente\)/, 'a tela sem cliente existe (montagem local)')
  assert.match(janela, /<ClienteDoPedido[\s\S]*?semCliente=\{semCliente\} focarCombo=\{semCliente\}/, 'a tela sem cliente mostra o combo')
}

// 4. Pedido em andamento: o aviso traz o caminho para abrir esse pedido, sem gerar outro.
{
  const janela = ler('app/NovoPedidoJanela.jsx')
  assert.match(janela, /Abrir o pedido em andamento/, 'o aviso tem o botão de abrir o pedido')
  assert.match(janela, /hashDoModulo\('atendimento', 'balcao'\)/, 'o botão leva à conversa do pedido')
}

// 5. Pedido que encerra com a janela aberta: a checagem de comanda nova vem antes da guarda de restauração.
{
  const janela = ler('app/NovoPedidoJanela.jsx')
  const comanda = janela.indexOf('if (precisaNovaComanda(conversa))')
  const guarda = janela.indexOf('if (restaurado.current) return')
  assert.ok(comanda > 0 && guarda > 0, 'as duas checagens existem')
  assert.ok(comanda < guarda, 'restaurado.current não pode impedir a comanda nova (F3 item 4)')
}

console.log('prova-3537-f3: ok')
