// #3537 F16 (parte 2): avisos que ficam, Descartar, último item, restauração e comanda mais nova.
// Dividida para caber no limite de 180 s no CI; nenhum caso mudou na divisão.
// Prova de navegador: o Playwright (PLAYWRIGHT_MODULE) abre em apoio-3537-formulario.mjs.
import assert from 'node:assert/strict'
import { resolve } from 'node:path'
import { encerrar, somarLasanha, CLIENTES, PEDIDOS, amanha, ITENS_DO_PEDIDO, escolherSemItens, pagoAgoraDebito, CHAVE, PRINTS, conferir, trava, abrir, guardarDe, ANA_COXINHA, aberta, abrirAnaPelaFicha, dinheiro, tirarLasanha, reabrirAna, rascunhoDaAnaComItem } from './apoio-3537-formulario.mjs'

await conferir('(Z7) o aviso da soma continua depois que um pedido entregue chega', async () => {
  const a = await abrir()
  await a.abrirSemCliente()
  await a.montar(a.aberto('Novo pedido'))
  await guardarDe(a, 'cli-0', ANA_COXINHA)
  await a.escolherCliente(a.aberto('Novo pedido'), 'ana', 'Ana Paula')
  const ana = await aberta(a)
  await ana.getByText(/^Somei ao rascunho de Ana Paula/).first().waitFor()
  a.mock.gerado = true; a.mock.emAndamento = true; a.mock.itensDoPedido = ITENS_DO_PEDIDO; a.mock.status = 'entregue'
  await a.page.waitForResponse((r) => /conv-cli-0\/pedido$/.test(new URL(r.url()).pathname), { timeout: 40000 })
  await a.page.waitForTimeout(2500)
  await ana.getByText(/3 itens · /).first().waitFor()
  assert.equal(await ana.getByText(/^Somei ao rascunho de Ana Paula/).count(), 1, 'o aviso sumiu ou se repetiu')
  assert.deepEqual(a.mock.escritas.filter((e) => !/do-cliente/.test(e)), [], 'gravou na API')
  await a.contexto.close()
})
await conferir('(Z8) Descartar também apaga o que só tem escolhas', async () => {
  const { a, ana } = await abrirAnaPelaFicha()
  await dinheiro(await a.montar(ana, { itens: false }), '70')
  await a.page.waitForTimeout(300)
  assert.equal((await a.rascunhos())['escolhas:cli-0']?.trocoPara, 70, 'não há o que descartar')
  await ana.getByRole('button', { name: 'Descartar rascunho' }).click()
  await a.page.screenshot({ path: resolve(PRINTS, 'z-descartar-1440.png') })
  await ana.getByRole('button', { name: 'Confirmar descarte' }).click()
  await a.page.waitForTimeout(500)
  assert.equal((await a.rascunhos())['escolhas:cli-0'], undefined, 'as escolhas ficaram')
  const r = await rascunhoDaAnaComItem(a, await reabrirAna(a))
  assert.ok(r && !r.janela && !r.meio && !(r.trocoPara > 0), `voltou: ${JSON.stringify(r)}`)
  await a.contexto.close()
})
await conferir('(Z9) tirar o último item e recarregar mantém as escolhas', async () => {
  const { a, ana } = await abrirAnaPelaFicha()
  await dinheiro(await a.montar(ana), '100')
  await tirarLasanha(ana)
  await a.page.waitForTimeout(300)
  await a.page.reload()
  await a.page.waitForTimeout(500)
  const r = await rascunhoDaAnaComItem(a, await reabrirAna(a))
  assert.ok(r?.janela && /dinheiro/.test(r.meio ?? '') && r.trocoPara === 100, `perdeu: ${JSON.stringify(r)}`)
  await a.contexto.close()
})
await conferir('(Z10) restaurar e somar não apagam o rascunho da cliente nem por um instante', async () => {
  const a = await abrir()
  await a.abrirSemCliente()
  await a.montar(a.aberto('Novo pedido'))
  await guardarDe(a, 'cli-0', ANA_COXINHA)
  await a.page.evaluate((k) => {
    window.sumiu = 0
    const gravar = Storage.prototype.setItem, tirar = Storage.prototype.removeItem
    Storage.prototype.setItem = function (c, v) { if (c === k && !JSON.parse(v)['cli-0']) window.sumiu += 1; return gravar.call(this, c, v) }
    Storage.prototype.removeItem = function (c) { if (c === k) window.sumiu += 1; return tirar.call(this, c) }
  }, CHAVE)
  await a.escolherCliente(a.aberto('Novo pedido'), 'ana', 'Ana Paula')
  await (await aberta(a)).getByText(/3 itens · /).first().waitFor()
  await a.page.waitForTimeout(500)
  assert.equal(await a.page.evaluate(() => window.sumiu), 0, 'o rascunho sumiu durante a restauração')
  await a.contexto.close()
})
await conferir('(Z11) só item fora do cardápio na montagem: as escolhas ficam com a cliente', async () => {
  const a = await abrir()
  await a.novoDaLista().waitFor({ timeout: 90000 })
  a.mock.travas.cardapio = trava()
  await guardarDe(a, 'sem-cliente', { ...ANA_COXINHA, clienteId: 'sem-cliente', nome: '', itens: [{ sku: 'torta-fora', qtd: 1, obs: '', nome: 'Torta de limão' }], janela: `jan-1|${amanha}`, meio: 'dinheiro-entrega', trocoPara: 100 })
  await a.page.reload()
  await a.abrirSemCliente()
  await a.escolherCliente(a.aberto('Novo pedido'), 'ana', 'Ana Paula')
  const ana = await aberta(a)
  a.mock.travas.cardapio.soltar()
  await ana.getByText(/Torta de limão saiu do cardápio/).first().waitFor({ timeout: 30000 })
  await a.page.waitForTimeout(500)
  const r = await a.rascunhos()
  assert.ok(!r['cli-0'] && !r['sem-cliente'] && r['escolhas:cli-0']?.janela && r['escolhas:cli-0'].trocoPara === 100, `perdeu: ${JSON.stringify(r)}`)
  await a.contexto.close()
})
await conferir('(Z12) sem rascunho, a comanda mais nova vale sobre a escolha guardada, com aviso', async () => {
  const { a, ana } = await abrirAnaPelaFicha()
  await dinheiro(await a.montar(ana), '100')
  await tirarLasanha(ana)
  await a.page.waitForTimeout(300)
  await a.irPara(PEDIDOS)
  await guardarDe(a, 'escolhas:cli-0', { clienteId: 'cli-0', nome: 'Ana Paula', itens: [], janela: null, meio: 'cartao-link', trocoPara: null })
  await a.irPara(CLIENTES)
  const volta = await reabrirAna(a)
  await volta.getByText(/Troquei: forma de pagamento\./).first().waitFor({ timeout: 30000 })
  const r = await rascunhoDaAnaComItem(a, volta)
  assert.ok(r?.janela && /dinheiro/.test(r.meio ?? '') && r.trocoPara === 100, `a escolha antiga venceu: ${JSON.stringify(r)}`)
  await a.contexto.close()
})
await conferir('(Z13) soma com rascunho e troco só na comanda: o troco fica e o aviso diz', async () => {
  const { a, ana } = await abrirAnaPelaFicha()
  await dinheiro(await a.montar(ana), '100')
  await a.page.waitForTimeout(300)
  const { trocoPara: _t, ...semTroco } = (await a.rascunhos())['cli-0']
  await tirarLasanha(ana)
  await a.page.waitForTimeout(300)
  await a.irPara(PEDIDOS)
  await guardarDe(a, 'cli-0', semTroco)
  await a.abrirSemCliente()
  await somarLasanha(a.aberto('Novo pedido'))
  await a.page.waitForTimeout(300)
  await a.escolherCliente(a.aberto('Novo pedido'), 'ana', 'Ana Paula')
  const volta = await aberta(a)
  await volta.getByText(/^Somei ao rascunho de Ana Paula.*Ficou: janela de entrega, forma de pagamento e troco de R\$\s100,00\.$/).first().waitFor()
  await a.page.waitForTimeout(500)
  const r = await a.rascunhos()
  assert.ok(r['cli-0']?.trocoPara === 100 && r['cli-0'].itens[0].qtd === 2, `troco ou item perdido: ${JSON.stringify(r['cli-0'])}`)
  assert.ok(!r['sem-cliente'] && !r['escolhas:cli-0'], 'sobrou cópia da montagem')
  await a.contexto.close()
})

// Sétima revisão: o aviso de "Ficaram de fora" só aparece para pedido que não é o deste Registrar, e com o que está guardado agora.
const escolherAnaComDinheiro = async (a) => {
  await escolherSemItens(a)
  await a.escolherCliente(a.aberto('Novo pedido'), 'ana', 'Ana Paula')
  return aberta(a)
}
await conferir('(Z14) Registrar sem confirmação: o pedido que chega depois não diz que os itens ficaram de fora', async () => {
  const a = await abrir()
  const ana = await escolherAnaComDinheiro(a)
  const receber = await pagoAgoraDebito(ana, a)
  a.mock.respostaPerdida = true; a.mock.falharLerPedido = true
  await receber.click()
  await a.page.getByText(/Não foi possível confirmar se o pedido foi criado/).first().waitFor({ timeout: 15000 })
  a.mock.emAndamento = true; a.mock.itensDoPedido = ITENS_DO_PEDIDO; a.mock.falharLerPedido = false
  await a.page.getByRole('button', { name: 'Abrir o pedido em andamento' }).waitFor({ timeout: 40000 })
  await a.page.waitForTimeout(500)
  assert.equal(await a.page.getByText(/Ficaram de fora do pedido/).count(), 0, 'disse que ficou de fora o que pode estar no pedido')
  await a.contexto.close()
})
await conferir('(Z15) recusa clara: outro pedido que chega depois ainda avisa, com o que está guardado agora', async () => {
  const a = await abrir()
  const ana = await escolherAnaComDinheiro(a)
  const receber = await pagoAgoraDebito(ana, a)
  a.mock.falharGerar = true
  await receber.click()
  await a.page.getByText(/Pedido recusado nesta prova/).first().waitFor({ timeout: 15000 })
  a.mock.gerado = true; a.mock.emAndamento = true; a.mock.itensDoPedido = ITENS_DO_PEDIDO
  await a.page.getByText(/Ficaram de fora do pedido.*Continuam guardados/).first().waitFor({ timeout: 40000 })
  const texto = await a.page.getByText(/Ficaram de fora do pedido/).first().innerText()
  assert.match(texto, /1x Lasanha/, `o aviso não cita o item posto depois: ${texto}`)
  await a.contexto.close()
})

// Oitava revisão: pedido antigo, pedido que pode ser o deste Registrar e troca de pessoa na mesma conversa.
await conferir('(Z16) resposta perdida com o último pedido entregue: o pedido antigo não vale como o novo', async () => {
  const a = await abrir()
  await escolherSemItens(a)
  a.mock.gerado = true; a.mock.emAndamento = true; a.mock.itensDoPedido = ITENS_DO_PEDIDO; a.mock.status = 'entregue'
  await a.escolherCliente(a.aberto('Novo pedido'), 'ana', 'Ana Paula')
  const ana = await aberta(a)
  await a.page.waitForTimeout(3000)
  const receber = await pagoAgoraDebito(ana, a)
  a.mock.respostaPerdida = true
  await receber.click()
  await a.page.getByText(/Não foi possível confirmar se o pedido foi criado/).or(a.aberto('Pedido registrado')).first().waitFor({ timeout: 15000 })
  await a.page.waitForTimeout(800)
  assert.equal(await a.aberto('Pedido registrado').count(), 0, 'mostrou o pedido antigo como registrado')
  assert.deepEqual(a.mock.baixas, [], 'lançou o pagamento no pedido antigo')
  assert.equal((await a.rascunhos())['cli-0']?.itens?.length, 1, 'a montagem foi apagada')
  await a.contexto.close()
})
await conferir('(Z17) Registrar sem confirmação e pedido já entregue: a montagem volta com o aviso de não confirmado', async () => {
  const a = await abrir()
  const ana = await escolherAnaComDinheiro(a)
  const receber = await pagoAgoraDebito(ana, a)
  a.mock.respostaPerdida = true; a.mock.falharLerPedido = true
  await receber.click()
  const naoConfirmado = a.regiaoDoPedido.getByRole('alert').filter({ hasText: /Não foi possível confirmar se o pedido foi criado/ })
  await naoConfirmado.first().waitFor({ timeout: 15000 })
  a.mock.emAndamento = true; a.mock.itensDoPedido = ITENS_DO_PEDIDO; a.mock.falharLerPedido = false
  await a.page.getByRole('button', { name: 'Abrir o pedido em andamento' }).waitFor({ timeout: 40000 })
  a.mock.status = 'entregue'
  await ana.getByText(/1 item · /).first().waitFor({ timeout: 40000 })
  assert.ok(await naoConfirmado.first().isVisible(), 'a montagem voltou sem dizer que o pedido pode já existir')
  await a.contexto.close()
})
await conferir('(Z18) a mesma conversa passa a outra pessoa com a tela aberta: as escolhas não vão para ela', async () => {
  const a = await abrir()
  await escolherAnaComDinheiro(a)
  await a.page.waitForTimeout(500)
  a.mock.mesmaConversa = true; a.mock.vinculo = 2
  await a.escolherCliente(a.aberto('Novo pedido de Ana Paula'), 'bruno', 'Bruno')
  const bruno = a.page.getByRole('region', { name: /^Novo pedido de Bruno/ })
  await bruno.waitFor()
  await somarLasanha(bruno)
  await a.page.waitForTimeout(800)
  const r = (await a.rascunhos())['cli-1']
  assert.ok(r?.itens?.length === 1 && !r.janela && !r.meio && !(r.trocoPara > 0), `veio da Ana: ${JSON.stringify(r)}`)
  await a.contexto.close()
})

await encerrar('ok prova-3537-f16b-navegador: avisos, Descartar, último item, restauração e comanda mais nova')
