// #3537 F16 (parte 3), nona revisão: pedido antigo ainda aberto, conversa que muda de pessoa com a tela parada e cartão agrupado.
// Prova de navegador: o Playwright (PLAYWRIGHT_MODULE) abre em apoio-3537-formulario.mjs.
import assert from 'node:assert/strict'
import { resolve } from 'node:path'
import { encerrar, ITENS_DO_PEDIDO, escolherSemItens, pagoAgoraDebito, PRINTS, conferir, abrir, aberta, cardapio } from './apoio-3537-formulario.mjs'

const prontaParaReceber = async (a) => {
  await escolherSemItens(a)
  await a.escolherCliente(a.aberto('Novo pedido'), 'ana', 'Ana Paula')
  return pagoAgoraDebito(await aberta(a), a)
}
for (const [caso, preparar] of [['409', (m) => { m.jaTemPedido = true }], ['resposta perdida', (m) => { m.respostaPerdida = true }]]) {
  await conferir(`(Z19) ${caso} com um pedido antigo aberto que a tela não leu: nada é registrado nem recebido nele`, async () => {
    const a = await abrir()
    a.mock.gerado = true; a.mock.itensDoPedido = ITENS_DO_PEDIDO
    preparar(a.mock)
    const receber = await prontaParaReceber(a)
    await receber.click()
    const aviso = a.regiaoDoPedido.getByRole('alert').filter({ hasText: /pode ser este ou outro/ })
    await aviso.or(a.aberto('Pedido registrado')).first().waitFor({ timeout: 15000 })
    await a.page.waitForTimeout(800)
    const registrado = await a.aberto('Pedido registrado').count()
    const visto = { registrado, baixas: a.mock.baixas.length, recibos: a.mock.escritas.filter((e) => /recibo/.test(e)).length, itens: (await a.rascunhos())['cli-0']?.itens?.length }
    assert.ok(registrado === 0 && visto.baixas === 0 && visto.recibos === 0 && visto.itens === 1, `valeu como o novo: ${JSON.stringify(visto)}`)
    assert.ok(await aviso.first().isVisible(), 'não disse que o pedido não foi confirmado')
    assert.ok(await a.page.getByRole('button', { name: 'Abrir o pedido em andamento' }).isVisible())
    if (caso === '409') for (const [largura, altura] of [[1440, 900], [390, 844]]) {
      await a.page.setViewportSize({ width: largura, height: altura })
      await a.page.waitForTimeout(500)
      const caixa = await aviso.first().boundingBox()
      assert.ok(caixa && caixa.y >= 0 && caixa.y + caixa.height <= altura, `${largura}: o aviso ficou fora da tela: ${JSON.stringify(caixa)}`)
      const abrirPedido = a.page.getByRole('button', { name: 'Abrir o pedido em andamento' })
      await abrirPedido.scrollIntoViewIfNeeded()
      const botao = await abrirPedido.boundingBox(), texto = await a.page.getByText(/^Esta cliente já tem um pedido em andamento/).first().boundingBox()
      assert.ok(texto && botao && botao.y >= texto.y + texto.height && botao.y - texto.y < 240 && texto.height < 200, `${largura}: texto ou botão fora do lugar: ${JSON.stringify({ texto, botao })}`)
      await a.page.screenshot({ path: resolve(PRINTS, `z19-sem-confirmacao-${largura}.png`) })
    }
    await a.contexto.close()
  })
}
await conferir('(Z20) a conversa passa a outra pessoa com a tela parada: o Registrar não gera o pedido', async () => {
  const a = await abrir()
  await escolherSemItens(a)
  await a.escolherCliente(a.aberto('Novo pedido'), 'ana', 'Ana Paula')
  const ana = await aberta(a)
  a.mock.mesmaConversa = true; a.mock.dono = 'cli-1'; a.mock.vinculo = 2
  for (let i = 0; i < 2; i += 1) await a.page.waitForResponse((r) => new URL(r.url()).pathname === '/api/atendimento/conversas', { timeout: 40000 })
  await a.page.waitForTimeout(1000)
  const receber = await pagoAgoraDebito(ana, a)
  await receber.click()
  await ana.getByRole('alert').filter({ hasText: /agora é de outra pessoa/ }).or(a.aberto('Pedido registrado')).first().waitFor({ timeout: 15000 })
  assert.deepEqual(a.mock.escritas.filter((e) => /\/pedido$|pagamentos/.test(e)), [], 'gerou o pedido para a outra pessoa')
  assert.equal(await a.aberto('Pedido registrado').count(), 0)
  await a.contexto.close()
})
await conferir('(Z21) tamanhos agrupados: o primeiro fora do dia não esconde o que vende', async () => {
  const a = await abrir()
  await a.novoDaLista().waitFor({ timeout: 90000 })
  const tamanho = (id, peso, extra) => ({ ...cardapio.itens[0], id, nome: `Lasanha Bolonhesa Clássica ${peso}`, pesoExibicao: peso, ...extra })
  a.mock.cardapio = { itens: [tamanho('lc600', '600 g', { disponivel: false }), tamanho('lc1k', '1 kg', { precoCentavos: 7900 }), cardapio.itens[1]], porcoes: {} }
  await a.page.reload()
  await a.abrirSemCliente()
  const cartao = a.aberto('Novo pedido').locator('[data-prato]').filter({ hasText: 'Lasanha Bolonhesa Clássica' })
  await cartao.first().waitFor({ timeout: 30000 })
  assert.equal(await cartao.count(), 1, 'os tamanhos não ficaram agrupados')
  assert.equal(await cartao.getByRole('button', { name: /^Somar Lasanha Bolonhesa Clássica 600 g/ }).isDisabled(), true, 'a fora do dia não soma')
  assert.equal(await cartao.getByRole('button', { name: /^Somar Lasanha Bolonhesa Clássica 1 kg/ }).isDisabled(), false)
  await a.page.screenshot({ path: resolve(PRINTS, 'z21-agrupado-1440.png') })
  assert.equal(await cartao.getByText('Disponível · 9', { exact: true }).count(), 1, 'o cartão não mostra o tamanho que vende')
  assert.equal(await cartao.getByText('Fora do dia', { exact: true }).count(), 0, 'o cartão diz "Fora do dia" com 1 kg à venda')
  await a.contexto.close()
})
await conferir('(Z22) na tela, a busca do cliente fica acima dos itens', async () => {
  const a = await abrir()
  await a.abrirSemCliente()
  for (const [largura, altura] of [[1912, 914], [1440, 900], [390, 844]]) {
    await a.page.setViewportSize({ width: largura, height: altura })
    await a.page.waitForTimeout(500)
    const busca = await a.aberto('Novo pedido').getByRole('combobox').first().boundingBox()
    const itens = await a.aberto('Novo pedido').getByRole('heading', { name: 'Itens do pedido' }).boundingBox()
    assert.ok(busca && itens && busca.y + busca.height <= itens.y, `${largura}: ${JSON.stringify({ busca, itens })}`)
  }
  await a.contexto.close()
})
await encerrar('ok prova-3537-f16c-navegador: pedido aberto sem confirmação, pessoa trocada e cartão agrupado')
