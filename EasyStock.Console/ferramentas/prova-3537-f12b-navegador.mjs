// #3537 F12 (parte 2): escolhas desfeitas, cardápio lento, Descartar e pedido já entregue.
// Dividida para caber no limite de 180 s no CI; nenhum caso mudou na divisão.
// Prova de navegador: o Playwright (PLAYWRIGHT_MODULE) abre em apoio-3537-formulario.mjs.
import assert from 'node:assert/strict'
import { encerrar, ANA_COXINHA, CLIENTES, PEDIDOS, amanha, ITENS_DO_PEDIDO, conferir, trava, abrir, guardarDe, escolherSemItens, somarLasanha, aberta, abrirAnaPelaFicha, dinheiro, tirarLasanha, reabrirAna, depoisDeAmanha, pix, cardapio } from './apoio-3537-formulario.mjs'

// ---- (H) a montagem sem cliente mudada depois vale mais que a escolha antiga da cliente ----
await conferir('(H) escolha antiga da Ana não substitui a montagem sem cliente mudada depois', async () => {
  const a = await abrir()
  await escolherSemItens(a)
  await a.escolherCliente(a.aberto('Novo pedido'), 'ana', 'Ana Paula')
  await (await aberta(a)).getByLabel(/troco/i).fill('150')
  await a.page.waitForTimeout(300)
  await a.irPara(CLIENTES); await a.irPara(PEDIDOS)
  await a.abrirSemCliente()
  await dinheiro(a.aberto('Novo pedido').getByRole('region', { name: 'Entrega e pagamento', exact: true }), '200')
  await a.page.waitForTimeout(300)
  await a.escolherCliente(a.aberto('Novo pedido'), 'ana', 'Ana Paula')
  const ana = await aberta(a)
  await somarLasanha(ana)
  assert.match(await ana.getByLabel(/troco/i).inputValue(), /200,00/, 'o valor antigo da Ana substituiu o novo')
  await a.contexto.close()
})

// ---- (I) descartar leva junto o item guardado que saiu do cardápio ----
await conferir('(I) Descartar não deixa voltar o item que saiu do cardápio', async () => {
  const a = await abrir()
  await a.abrirSemCliente()
  await guardarDe(a, 'cli-0', { ...ANA_COXINHA, itens: [{ sku: 'torta-fora', qtd: 1, obs: '', nome: 'Torta de limão' }] })
  await a.escolherCliente(a.aberto('Novo pedido'), 'ana', 'Ana Paula')
  const ana = await aberta(a)
  await somarLasanha(ana)
  await ana.getByRole('button', { name: 'Descartar rascunho' }).click()
  await ana.getByRole('button', { name: 'Confirmar descarte' }).click()
  await a.page.waitForTimeout(700)
  assert.equal((await a.rascunhos())['cli-0'], undefined, 'o rascunho descartado voltou')
  await a.contexto.close()
})

// ---- Terceira revisão (F13) ----
await conferir('(K) janela e troco desfeitos com a comanda vazia não voltam com o próximo prato', async () => {
  const { a, ana } = await abrirAnaPelaFicha()
  const entrega = await a.montar(ana)
  await dinheiro(entrega, '100')
  await a.page.waitForTimeout(300)
  assert.ok((await a.rascunhos())['cli-0']?.janela, 'a janela não entrou no começo da prova')
  await tirarLasanha(ana)
  await entrega.getByLabel('Ver janelas do dia').fill(depoisDeAmanha)
  await entrega.getByLabel(/troco/i).fill('')
  await a.page.waitForTimeout(300)
  await somarLasanha(ana)
  await a.page.waitForTimeout(500)
  const r = (await a.rascunhos())['cli-0']
  assert.equal(r?.janela ?? null, null, `a janela desfeita voltou: ${JSON.stringify(r)}`)
  assert.ok(!(r?.trocoPara > 0), `o troco apagado voltou: ${JSON.stringify(r)}`)
  assert.equal(await entrega.getByLabel(/troco/i).inputValue(), '', 'o troco apagado voltou ao campo')
  await ana.getByText('Escolha a janela', { exact: false }).first().waitFor()
  assert.deepEqual(a.mock.escritas.filter((e) => !/do-cliente/.test(e)), [], 'gravou na API')
  await a.contexto.close()
})

await conferir('(K2) janela desfeita não volta ao fechar e reabrir antes do próximo prato', async () => {
  const { a, ana } = await abrirAnaPelaFicha()
  const entrega = await a.montar(ana)
  await tirarLasanha(ana)
  await entrega.getByLabel('Ver janelas do dia').fill(depoisDeAmanha)
  await a.page.waitForTimeout(300)
  await a.irPara(PEDIDOS); await a.irPara(CLIENTES)
  const volta = await reabrirAna(a)
  await somarLasanha(volta)
  await a.page.waitForTimeout(500)
  assert.equal((await a.rascunhos())['cli-0']?.janela ?? null, null, 'a janela desfeita voltou ao reabrir')
  await a.contexto.close()
})

await conferir('(L) item que saiu do cardápio sai do rascunho: não volta nem dobra quando o prato retorna', async () => {
  const a = await abrir()
  await a.abrirSemCliente()
  await guardarDe(a, 'cli-0', { ...ANA_COXINHA, itens: [...ANA_COXINHA.itens, { sku: 'torta-fora', qtd: 1, obs: '', nome: 'Torta de limão' }] })
  await a.escolherCliente(a.aberto('Novo pedido'), 'ana', 'Ana Paula')
  const ana = await aberta(a)
  await ana.getByText(/Torta de limão saiu do cardápio e foi tirado do pedido/).first().waitFor({ timeout: 30000 })
  await a.page.waitForTimeout(500)
  assert.deepEqual((await a.rascunhos())['cli-0']?.itens?.map((l) => l.sku), ['coxinha'], 'o item tirado segue guardado')
  a.mock.cardapio = { ...cardapio, itens: [...cardapio.itens, { id: 'torta-fora', nome: 'Torta de limão', categoria: 'Doces', precoCentavos: 1800, estoqueAtual: 9, disponivel: true, linha: 'paraServir' }] }
  await a.page.reload()
  await a.abrirSemCliente()
  await a.escolherCliente(a.aberto('Novo pedido'), 'ana', 'Ana Paula')
  const volta = await aberta(a)
  await volta.getByRole('button', { name: /^Somar Torta de limão/ }).first().waitFor({ timeout: 30000 })
  await volta.getByText(/2 itens · /).first().waitFor()
  await a.page.waitForTimeout(500)
  assert.deepEqual((await a.rascunhos())['cli-0']?.itens?.map((l) => [l.sku, l.qtd]), [['coxinha', 2]], 'o item tirado voltou com o prato')
  await a.contexto.close()
})

await conferir('(M) Descartar apaga também as escolhas guardadas da cliente', async () => {
  const { a, ana } = await abrirAnaPelaFicha()
  await dinheiro(await a.montar(ana, { itens: false }), '70')
  await a.page.waitForTimeout(300)
  await a.irPara(PEDIDOS)
  await a.abrirSemCliente()
  await somarLasanha(a.aberto('Novo pedido'))
  await a.escolherCliente(a.aberto('Novo pedido'), 'ana', 'Ana Paula')
  const outra = await aberta(a)
  await outra.getByText(/1 item · /).first().waitFor()
  await a.page.waitForTimeout(400)
  assert.equal((await a.rascunhos())['cli-0']?.trocoPara, 70, 'não há o que descartar')
  await outra.getByRole('button', { name: 'Descartar rascunho' }).click()
  await outra.getByRole('button', { name: 'Confirmar descarte' }).click()
  await a.page.waitForTimeout(700)
  const r = await a.rascunhos()
  assert.ok(!r['cli-0'] && !r['escolhas:cli-0'], `sobrou rascunho: ${JSON.stringify(r)}`)
  await a.irPara(CLIENTES)
  const volta = await reabrirAna(a)
  await somarLasanha(volta)
  await a.page.waitForTimeout(500)
  const novo = (await a.rascunhos())['cli-0']
  assert.ok(!novo?.janela && !novo?.meio && !(novo?.trocoPara > 0), `as escolhas descartadas voltaram: ${JSON.stringify(novo)}`)
  await a.contexto.close()
})

await conferir('(N) escolha feita antes de o cardápio chegar vale mais que a guardada e fica salva', async () => {
  const a = await abrir({ travas: { cardapio: trava() } })
  await a.novoDaLista().waitFor({ timeout: 90000 })
  await guardarDe(a, 'sem-cliente', { ...ANA_COXINHA, clienteId: 'sem-cliente', nome: '', meio: 'pix' })
  await a.abrirSemCliente()
  const form = a.aberto('Novo pedido')
  await dinheiro(form.getByRole('region', { name: 'Entrega e pagamento', exact: true }))
  await a.page.waitForTimeout(300)
  const antes = (await a.rascunhos())['sem-cliente']
  assert.ok(antes?.itens?.length === 1 && /dinheiro/.test(antes.meio), `a escolha nova não foi guardada: ${JSON.stringify(antes)}`)
  a.mock.travas.cardapio.soltar()
  await form.getByText(/2 itens · /).first().waitFor({ timeout: 30000 })
  await a.page.waitForTimeout(500)
  assert.match((await a.rascunhos())['sem-cliente']?.meio ?? '', /dinheiro/, 'a restauração trocou a escolha nova')
  await a.contexto.close()
})

await conferir('(O) pedido já entregue que chega depois não apaga as escolhas em espera', async () => {
  const { a, ana } = await abrirAnaPelaFicha()
  await dinheiro(await a.montar(ana, { itens: false }), '70')
  await a.page.waitForTimeout(300)
  a.mock.gerado = true; a.mock.emAndamento = true; a.mock.itensDoPedido = ITENS_DO_PEDIDO; a.mock.status = 'entregue'
  await a.page.waitForResponse((r) => /conv-cli-0\/pedido$/.test(new URL(r.url()).pathname), { timeout: 40000 })
  await a.page.waitForTimeout(2500)
  const r = (await a.rascunhos())['escolhas:cli-0']
  assert.ok(r?.janela && r.trocoPara === 70, `a cópia das escolhas foi apagada: ${JSON.stringify(r)}`)
  assert.match(await ana.getByLabel(/troco/i).inputValue(), /70,00/, 'o troco saiu da tela')
  await somarLasanha(ana)
  await a.page.waitForTimeout(500)
  const nova = (await a.rascunhos())['cli-0']
  assert.ok(nova?.itens?.length === 1 && nova.janela && /dinheiro/.test(nova.meio) && nova.trocoPara === 70, `as escolhas não entraram na comanda nova: ${JSON.stringify(nova)}`)
  assert.deepEqual(a.mock.escritas.filter((e) => !/do-cliente/.test(e)), [], 'gravou na API')
  await a.contexto.close()
})

await conferir('(N2) com a cliente, a escolha feita antes de o cardápio chegar vale e o resto do rascunho fica', async () => {
  const a = await abrir({ tela: CLIENTES, travas: { cardapio: trava() } })
  const ficha = await a.abrirFicha('Ana Paula')
  await guardarDe(a, 'cli-0', { ...ANA_COXINHA, janela: `jan-1|${amanha}`, meio: 'pix' })
  await ficha.getByRole('button', { name: /^(Novo|Continuar) pedido$/ }).click()
  const ana = await aberta(a)
  await dinheiro(ana.getByRole('region', { name: 'Entrega e pagamento', exact: true }))
  await a.page.waitForTimeout(300)
  assert.match((await a.rascunhos())['cli-0']?.meio ?? '', /dinheiro/, 'a escolha nova não foi guardada')
  a.mock.travas.cardapio.soltar()
  await ana.getByText(/2 itens · /).first().waitFor({ timeout: 30000 })
  await a.page.waitForTimeout(500)
  const r = (await a.rascunhos())['cli-0']
  assert.ok(r?.janela === `jan-1|${amanha}` && /dinheiro/.test(r.meio), `rascunho errado depois do cardápio: ${JSON.stringify(r)}`)
  await a.contexto.close()
})

await encerrar('ok prova-3537-f12b-navegador: escolhas desfeitas, cardápio lento, Descartar e pedido entregue')
