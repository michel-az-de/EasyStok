// #3537 F4a2: a mensagem de bloqueio do Registrar leva o foco à parte do formulário que falta resolver.
//   node ferramentas/prova-3537-foco-bloqueio.mjs
import { assert, caso, fim, fonte } from './prova-2944-base.mjs'

const j = await import('../src/aplicacao/janelaDoPedido.js')
const tela = fonte('app/NovoPedidoJanela.jsx')

await caso('01. cada bloqueio de entrega aponta para a seção de entrega', () => {
  assert.equal(typeof j.campoDoBloqueio, 'function', 'campoDoBloqueio ainda não existe')
  for (const motivo of ['Escolha a janela de entrega', 'Escolha a forma de pagamento', 'Falta o endereço de entrega', 'Informe o frete combinado']) {
    assert.equal(j.campoDoBloqueio(motivo), 'entrega', motivo)
  }
})

await caso('02. bloqueio sem campo (cálculo, sem bloqueio) não move o foco', () => {
  assert.equal(j.campoDoBloqueio('Calculando o frete…'), null)
  assert.equal(j.campoDoBloqueio(null), null)
})

await caso('03. a tela move o foco ao tocar o Registrar bloqueado', () => {
  assert.match(tela, /campoDoBloqueio\(motivoAvancar\)/, 'a tela consulta o mapa com o motivo')
  assert.match(tela, /entregaRef\.current\?\.focus\(/, 'o foco vai para a seção de entrega')
})

await caso('04. comanda, cardápio, itens e "Como recebeu" têm destino próprio (F8b)', () => {
  for (const [motivo, destino] of [
    ['Decida sobre a comanda aberta antes de gerar', 'comanda'],
    ['Some ao menos um item', 'cardapio'], ['O cardápio não carregou', 'cardapio'], ['Loja online desligada', 'cardapio'],
    ['Tire do pedido o que está fora do cardápio de hoje: Nhoque', 'itens'],
    ['Escolha como recebeu o pagamento', 'pagamento'],
  ]) assert.equal(j.campoDoBloqueio(motivo), destino, motivo)
})

await fim()
