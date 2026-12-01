// #3537 F12 (parte 3): comanda vazia, escolhas antigas e a resposta com erro depois de sair da tela.
// Dividida para caber no limite de 180 s no CI; nenhum caso mudou na divisão.
// Prova de navegador: o Playwright (PLAYWRIGHT_MODULE) abre em apoio-3537-formulario.mjs.
import assert from 'node:assert/strict'
import { encerrar, CLIENTES, PEDIDOS, conferir, trava, ate, abrir, guardarDe, somarLasanha, aberta, abrirAnaPelaFicha, dinheiro, tirarLasanha, reabrirAna, depoisDeAmanha, pix, entregaDe, rascunhoDaAnaComItem, semClienteSo } from './apoio-3537-formulario.mjs'

// ---- Quarta revisão (F14): a cópia é sempre completa e a montagem que volta vale inteira, inclusive o vazio ----
await conferir('(P) o que havia na comanda vazia só entra na montagem nova com aviso do que saiu e do que ficou', async () => {
  const { a, ana } = await abrirAnaPelaFicha()
  await dinheiro(await a.montar(ana), '100')
  await tirarLasanha(ana)
  await a.page.waitForTimeout(300)
  await a.irPara(PEDIDOS)
  await a.abrirSemCliente()
  const form = a.aberto('Novo pedido')
  await somarLasanha(form)
  await dinheiro(form.getByRole('region', { name: 'Entrega e pagamento', exact: true }))
  await a.page.waitForTimeout(300)
  await a.escolherCliente(form, 'ana', 'Ana Paula')
  const outra = await aberta(a)
  await outra.getByText(/1 item · /).first().waitFor()
  await a.page.waitForTimeout(700)
  const r = (await a.rascunhos())['cli-0']
  assert.ok(/dinheiro/.test(r?.meio ?? '') && !(r?.trocoPara > 0) && r?.janela, `soma errada com a comanda antiga: ${JSON.stringify(r)}`)
  await outra.getByText(/Retirei: troco de R\$\s100,00\. Ficou: janela de entrega e forma de pagamento\./).first().waitFor()
  assert.equal(await outra.getByLabel(/troco/i).inputValue(), '', 'o troco antigo apareceu')
  await a.contexto.close()
})

await conferir('(Q) mudar só uma escolha com a comanda vazia mantém as outras ao reabrir, mesmo depois de recarregar', async () => {
  for (const recarregar of [false, true]) {
    const { a, ana } = await abrirAnaPelaFicha()
    const entrega = await a.montar(ana)
    await dinheiro(entrega, '100')
    await tirarLasanha(ana)
    await entrega.getByLabel('Ver janelas do dia').fill(depoisDeAmanha)
    await a.page.waitForTimeout(300)
    const copia = (await a.rascunhos())['escolhas:cli-0']
    assert.ok(/dinheiro/.test(copia?.meio ?? '') && copia.trocoPara === 100 && !copia.janela, `cópia incompleta: ${JSON.stringify(copia)}`)
    await a.irPara(PEDIDOS)
    await a.irPara(CLIENTES)
    if (recarregar) { await a.page.reload(); await a.page.waitForTimeout(500) }
    const volta = await reabrirAna(a)
    await somarLasanha(volta)
    await a.page.waitForTimeout(500)
    const r = (await a.rascunhos())['cli-0']
    assert.ok(/dinheiro/.test(r?.meio ?? '') && r.trocoPara === 100 && !r.janela, `recarregar=${recarregar}: ${JSON.stringify(r)}`)
    await a.contexto.close()
  }
})

// ---- Quinta revisão (F15): a comanda vazia e a cópia da cliente são sempre o que a tela mostra ----
await conferir('(R) montagem só com escolhas substitui a comanda vazia antiga, também ao reabrir pela Ficha', async () => {
  const { a, ana } = await abrirAnaPelaFicha()
  await dinheiro(await a.montar(ana), '100')
  await tirarLasanha(ana)
  await semClienteSo(a, pix)
  await a.irPara(CLIENTES)
  const r = await rascunhoDaAnaComItem(a, await reabrirAna(a))
  assert.ok(/cartao-link/.test(r?.meio ?? '') && r.janela && !(r.trocoPara > 0), `voltou valor antigo: ${JSON.stringify(r)}`)
  assert.deepEqual(a.mock.escritas.filter((e) => !/do-cliente/.test(e)), [], 'gravou na API')
  await a.contexto.close()
})

await conferir('(R2) escolha da montagem desfeita na Ana não volta, pela Ficha nem pelo combo', async () => {
  for (const porCombo of [false, true]) {
    const { a, ana } = await abrirAnaPelaFicha()
    await dinheiro(await a.montar(ana), '100')
    await tirarLasanha(ana)
    const outra = await semClienteSo(a, (entrega) => entrega.getByRole('combobox', { name: 'Dia e horário' }).selectOption({ index: 1 }))
    await entregaDe(outra).getByLabel('Ver janelas do dia').fill(depoisDeAmanha)
    await a.page.waitForTimeout(300)
    await a.irPara(CLIENTES)
    let volta
    if (porCombo) {
      await a.irPara(PEDIDOS); await a.abrirSemCliente()
      await a.escolherCliente(a.aberto('Novo pedido'), 'ana', 'Ana Paula')
      volta = await aberta(a)
    } else volta = await reabrirAna(a)
    const r = await rascunhoDaAnaComItem(a, volta)
    assert.ok(r && !r.janela && /dinheiro/.test(r.meio ?? '') && r.trocoPara === 100, `porCombo=${porCombo}, voltou: ${JSON.stringify(r)}`)
    await a.contexto.close()
  }
})

await conferir('(S) escolhas da cliente só completam a montagem nova com itens quando o aviso diz', async () => {
  for (const comMeio of [true, false]) {
    const { a, ana } = await abrirAnaPelaFicha()
    const entrega = await a.montar(ana)
    await dinheiro(entrega, '100')
    await tirarLasanha(ana)
    await entrega.getByLabel(/troco/i).fill('50')
    await a.page.waitForTimeout(300)
    assert.ok((await a.rascunhos())['escolhas:cli-0']?.janela, 'a cópia antiga não existe no começo')
    const outra = await semClienteSo(a, async (e, form) => { await somarLasanha(form); if (comMeio) await dinheiro(e) })
    await outra.getByText(/1 item · /).first().waitFor()
    await a.page.waitForTimeout(500)
    const r = (await a.rascunhos())['cli-0']
    assert.ok(r?.janela && /dinheiro/.test(r.meio ?? '') && (comMeio ? !(r.trocoPara > 0) : r.trocoPara === 50), `comMeio=${comMeio}, soma errada: ${JSON.stringify(r)}`)
    await outra.getByText(comMeio ? /Retirei: troco de R\$\s50,00\. Ficou: janela de entrega e forma de pagamento\./ : /Ficou: janela de entrega, forma de pagamento e troco de R\$\s50,00\./).first().waitFor()
    await a.contexto.close()
  }
})

await conferir('(T) cópia antiga trocada pela montagem só com escolhas não volta pela Ficha', async () => {
  const { a, ana } = await abrirAnaPelaFicha()
  await dinheiro(await a.montar(ana, { itens: false }), '70')
  await a.page.waitForTimeout(300)
  await semClienteSo(a, pix)
  await a.irPara(CLIENTES)
  const r = await rascunhoDaAnaComItem(a, await reabrirAna(a))
  assert.ok(/cartao-link/.test(r?.meio ?? '') && r.janela && !(r.trocoPara > 0), `a soma não ficou com a cliente: ${JSON.stringify(r)}`)
  await a.contexto.close()
})

// A cópia que sobra de uma abertura com "comanda de fora" (a restauração sai antes dela) é posta direto no navegador.
await conferir('(U) cópia que sobrou some quando a montagem tem itens e não volta depois do Descartar', async () => {
  const { a, ana } = await abrirAnaPelaFicha()
  await a.montar(ana, { itens: false, janela: false })
  await guardarDe(a, 'escolhas:cli-0', { clienteId: 'cli-0', nome: 'Ana Paula', itens: [], janela: null, meio: 'pix', trocoPara: null })
  await somarLasanha(ana)
  await a.page.waitForTimeout(500)
  assert.equal((await a.rascunhos())['escolhas:cli-0'], undefined, 'a cópia continua com itens na montagem')
  await ana.getByRole('button', { name: 'Descartar rascunho' }).click()
  await ana.getByRole('button', { name: 'Confirmar descarte' }).click()
  await a.page.waitForTimeout(700)
  const r = await rascunhoDaAnaComItem(a, await reabrirAna(a))
  assert.ok(r && !r.meio, `a escolha descartada voltou: ${JSON.stringify(r)}`)
  await a.contexto.close()
})

await conferir('(V) mudança feita antes de o cardápio chegar não apaga o resto da cópia da cliente', async () => {
  const a = await abrir()
  await a.abrirSemCliente()
  await dinheiro(await a.montar(a.aberto('Novo pedido'), { itens: false, janela: false }), '100')
  await a.page.waitForTimeout(300)
  await a.escolherCliente(a.aberto('Novo pedido'), 'ana', 'Ana Paula')
  await entregaDe(await aberta(a)).getByRole('combobox', { name: 'Dia e horário' }).selectOption({ index: 1 })
  await a.page.waitForTimeout(300)
  assert.ok((await a.rascunhos())['escolhas:cli-0']?.janela, 'a cópia não tem a janela no começo')
  a.mock.travas.cardapio = trava()
  await a.page.reload()
  await a.abrirSemCliente()
  await a.escolherCliente(a.aberto('Novo pedido'), 'ana', 'Ana Paula')
  const ana = await aberta(a)
  await pix(entregaDe(ana))
  await a.page.waitForTimeout(300)
  a.mock.travas.cardapio.soltar()
  const r = await rascunhoDaAnaComItem(a, ana)
  assert.ok(r?.janela && /cartao-link/.test(r.meio ?? ''), `perdeu a janela ou a mudança: ${JSON.stringify(r)}`)
  await a.contexto.close()
})

await conferir('(W) só reabrir pela Ficha não faz a cópia antiga valer mais que a montagem mudada depois', async () => {
  const { a, ana } = await abrirAnaPelaFicha()
  await dinheiro(await a.montar(ana, { itens: false }), '70')
  await a.page.waitForTimeout(300)
  await a.irPara(PEDIDOS)
  await a.abrirSemCliente()
  await pix(await a.montar(a.aberto('Novo pedido'), { itens: false, janela: false }))
  await a.page.waitForTimeout(300)
  await a.irPara(CLIENTES)
  await reabrirAna(a)
  await a.page.waitForTimeout(500)
  await a.irPara(PEDIDOS)
  await a.abrirSemCliente()
  await a.escolherCliente(a.aberto('Novo pedido'), 'ana', 'Ana Paula')
  const r = await rascunhoDaAnaComItem(a, await aberta(a))
  assert.ok(/cartao-link/.test(r?.meio ?? '') && r.janela && !(r.trocoPara > 0), `a escolha antiga venceu: ${JSON.stringify(r)}`)
  await a.contexto.close()
})

// ---- (6) resposta com erro ----
await conferir('(6) Ficha: sair da tela antes de uma resposta com erro não mostra erro em outra tela', async () => {
  const a = await abrir({ tela: CLIENTES, travas: { doCliente: trava() } })
  a.mock.erroDoCliente = true
  const ficha = await a.abrirFicha('Ana Paula')
  await ficha.getByRole('button', { name: 'Novo pedido', exact: true }).click()
  await ate(() => a.mock.aberturas === 1, 'o POST da abertura')
  await a.irPara(PEDIDOS)
  a.mock.travas.doCliente.soltar()
  await a.page.waitForTimeout(900)
  assert.equal(await a.regiaoDoPedido.count(), 0, 'a resposta com erro abriu o formulário')
  const alertas = (await a.page.getByRole('alert').allInnerTexts()).filter((t) => /Falha desta prova|pedido deste cliente|Não consegui abrir|servidor/i.test(t))
  assert.equal(alertas.length, 0, `erro em outra tela: ${alertas.join(' | ').slice(0, 200)}`)
  await a.contexto.close()
})

await encerrar('ok prova-3537-f12c-navegador: comanda vazia, escolhas antigas e saída da Ficha')
