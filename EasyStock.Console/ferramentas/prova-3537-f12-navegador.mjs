// #3537 F12 (parte 1): recebimento, escolhas da cliente, itens fora do cardápio, aviso de soma e abertura atrasada.
// Dividida para caber no limite de 180 s no CI; nenhum caso mudou na divisão.
// Prova de navegador: o Playwright (PLAYWRIGHT_MODULE) abre em apoio-3537-formulario.mjs.
import assert from 'node:assert/strict'
import { resolve } from 'node:path'
import { encerrar, CLIENTES, PEDIDOS, ITENS_DO_PEDIDO, PRINTS, conferir, trava, ate, abrir, guardarDe, escolherSemItens, somarLasanha, ANA_COXINHA, aberta, pagoAgoraDebito, dinheiro, amanha } from './apoio-3537-formulario.mjs'

// ---- (A) e (5): saídas durante o recebimento ----
await conferir('(A)(5) com o recebimento no ar nada esconde o resultado; no erro a repetição aparece', async () => {
  const a = await abrir()
  await a.abrirSemCliente()
  await a.escolherCliente(a.aberto('Novo pedido'), 'ana', 'Ana Paula')
  const form = await aberta(a)
  const receber = await pagoAgoraDebito(form, a)
  a.mock.travas.pagamento = trava(); a.mock.respostas.push({ recusa: true })
  await receber.click()
  const sucesso = a.aberto('Pedido registrado'); await sucesso.waitFor()
  await ate(() => a.mock.baixas.length === 1, 'o POST de pagamento')
  await a.page.screenshot({ path: resolve(PRINTS, 'f12-recebendo-1440.png') })
  assert.equal(await sucesso.getByRole('button', { name: 'Concluir', exact: true }).isDisabled(), true, 'Concluir livre durante o lançamento')
  assert.equal(await sucesso.getByRole('link', { name: 'Ver na cozinha' }).count(), 0, 'Ver na cozinha segue como link durante o lançamento')
  assert.equal(await sucesso.getByRole('button', { name: 'Abrir a conversa' }).isDisabled(), true, 'Abrir a conversa livre durante o lançamento')
  assert.equal(await sucesso.getByText('Registrando o pedido').count(), 0, 'a tela registrada diz que ainda registra')
  assert.equal(await sucesso.getByText('Lançando o pagamento no caixa…').count(), 2, 'o motivo aparece só no topo e no Pagamento')
  for (const nome of ['Concluir', 'Ver na cozinha', 'Abrir a conversa']) {
    const motivo = await sucesso.getByRole('button', { name: nome, exact: true }).evaluate((b) => document.getElementById(b.getAttribute('aria-describedby'))?.textContent)
    assert.equal(motivo, 'Lançando o pagamento no caixa…', `${nome} sem o motivo para o leitor de tela`)
  }
  await a.page.goBack().catch(() => {})
  await a.page.waitForTimeout(500)
  assert.equal(await a.aberto('Pedido registrado').count(), 1, 'o Voltar do navegador fechou o resultado')
  await a.page.evaluate(() => { window.location.hash = '#/m/cadastros/clientes' })
  await a.page.waitForTimeout(500)
  assert.equal(await a.aberto('Pedido registrado').count(), 1, 'a troca de hash fechou o resultado')
  a.mock.travas.pagamento.soltar()
  await sucesso.getByRole('button', { name: 'Tentar receber de novo' }).waitFor({ timeout: 5000 })
  assert.equal(await sucesso.getByRole('button', { name: 'Concluir', exact: true }).isDisabled(), false, 'Concluir não liberou depois do erro')
  assert.equal(await sucesso.getByRole('link', { name: 'Ver na cozinha' }).count(), 1, 'Ver na cozinha não voltou')
  assert.equal(a.mock.baixas.length, 1, 'lançou mais de uma vez no caixa')
  await a.contexto.close()
})

// ---- (B) escolhas feitas já com a cliente ----
await conferir('(B) o troco mudado na Ana fica da Ana: não vai à montagem sem cliente, não se perde ao sair e volta nela', async () => {
  const a = await abrir()
  await escolherSemItens(a)
  await a.escolherCliente(a.aberto('Novo pedido'), 'ana', 'Ana Paula')
  const e = (await aberta(a)).getByRole('region', { name: 'Entrega e pagamento', exact: true })
  await e.getByLabel(/troco/i).fill('150')
  await a.page.waitForTimeout(300)
  await a.irPara(CLIENTES); await a.irPara(PEDIDOS)
  const r = await a.rascunhos()
  assert.equal(r['sem-cliente'], undefined, `a montagem já entregue à Ana ficou para outra pessoa: ${JSON.stringify(r['sem-cliente'])}`)
  assert.equal(r['escolhas:cli-0']?.trocoPara, 150, `o 150 se perdeu ao sair: ${JSON.stringify(r)}`)
  assert.equal(await a.novoDaLista().textContent(), 'Novo pedido', 'criou "Continuar pedido"')
  await a.abrirSemCliente()
  await a.escolherCliente(a.aberto('Novo pedido'), 'ana', 'Ana Paula')
  const ana = await aberta(a)
  await somarLasanha(ana)
  assert.match(await ana.getByLabel(/troco/i).inputValue(), /150,00/, 'a Ana não recebeu o 150 de volta')
  await a.contexto.close()
})
await conferir('(B2) a montagem já entregue à Ana não chega ao Bruno, nem com o valor original', async () => {
  const a = await abrir()
  await escolherSemItens(a)
  await a.escolherCliente(a.aberto('Novo pedido'), 'ana', 'Ana Paula')
  await (await aberta(a)).getByRole('region', { name: 'Entrega e pagamento', exact: true }).getByLabel(/troco/i).fill('150')
  await a.page.waitForTimeout(300)
  await a.irPara(CLIENTES); await a.irPara(PEDIDOS)
  await a.abrirSemCliente()
  await a.escolherCliente(a.aberto('Novo pedido'), 'bruno', 'Bruno Lima')
  const bruno = a.aberto('Novo pedido de Bruno Lima'); await bruno.waitFor()
  await somarLasanha(bruno)
  await a.page.waitForTimeout(500)
  const r = (await a.rascunhos())['cli-1']
  assert.ok(r?.itens?.length === 1 && !r.janela && !r.meio && !(r.trocoPara > 0), `o Bruno recebeu escolha da Ana: ${JSON.stringify(r)}`)
  await a.contexto.close()
})

// ---- (C) itens guardados que saíram do cardápio ----
// #3572: o id da janela no console é `janelaId|data`; um id fora da lista é desfeito ao abrir.
const JANELA_GUARDADA = `jan-1|${amanha}`
await conferir('(C) rascunho da Ana só com itens fora do cardápio: o item sai com aviso e as escolhas ficam', async () => {
  const a = await abrir()
  await a.abrirSemCliente()
  await guardarDe(a, 'cli-0', { ...ANA_COXINHA, itens: [{ sku: 'torta-fora', qtd: 1, obs: '', nome: 'Torta de limão' }], janela: JANELA_GUARDADA, meio: 'dinheiro-entrega', trocoPara: 30 })
  await a.escolherCliente(a.aberto('Novo pedido'), 'ana', 'Ana Paula')
  const ana = await aberta(a)
  await ana.getByRole('region', { name: 'Cardápio do dia', exact: true }).getByRole('button', { name: /^Somar Lasanha Bolonhesa/ }).first().waitFor({ timeout: 30000 })
  await a.page.waitForTimeout(800)
  await ana.getByText(/Torta de limão saiu do cardápio e foi tirado do pedido/).first().waitFor()
  assert.equal((await a.rascunhos())['cli-0'], undefined, 'o item tirado segue guardado')
  let r = (await a.rascunhos())['escolhas:cli-0']
  assert.equal(r?.trocoPara, 30, 'o troco guardado sumiu'); assert.equal(r?.janela, JANELA_GUARDADA, 'a janela guardada sumiu')
  await somarLasanha(ana)
  assert.match(await ana.getByLabel(/troco/i).inputValue(), /30,00/, 'as escolhas não voltaram à tela')
  await a.page.waitForTimeout(300)
  r = (await a.rascunhos())['cli-0']
  assert.ok(r?.itens?.length === 1 && r.itens[0].sku.startsWith('lasanha') && r.janela === JANELA_GUARDADA && r.trocoPara === 30, `rascunho errado ao somar outro: ${JSON.stringify(r)}`)
  await a.contexto.close()
})

// ---- (D) aviso de soma ----
await conferir('(D) o aviso de soma cita itens e escolhas que entraram', async () => {
  const a = await abrir()
  await a.abrirSemCliente()
  const entrega = await a.montar(a.aberto('Novo pedido'))
  await entrega.getByRole('radiogroup', { name: 'Meio de pagamento' }).getByRole('radio', { name: /Dinheiro/i }).first().click()
  await a.page.waitForTimeout(300)
  await guardarDe(a, 'cli-0', ANA_COXINHA)
  await a.escolherCliente(a.aberto('Novo pedido'), 'ana', 'Ana Paula')
  await aberta(a)
  const aviso = a.page.getByText(/^Somei ao rascunho de Ana Paula/).first()
  await aviso.waitFor({ timeout: 5000 })
  await a.page.screenshot({ path: resolve(PRINTS, 'f12-aviso-soma-1440.png') })
  assert.match(await aviso.innerText(), /montado: 1x Lasanha Bolonhesa · 600 g, janela de entrega e forma de pagamento\.$/, `aviso: ${await aviso.innerText()}`)
  await a.contexto.close()
})
await conferir('(D2) o aviso de soma não fica vazio quando a montagem só tem escolhas', async () => {
  const a = await abrir()
  await escolherSemItens(a)
  await guardarDe(a, 'cli-0', ANA_COXINHA)
  await a.escolherCliente(a.aberto('Novo pedido'), 'ana', 'Ana Paula')
  await aberta(a)
  const aviso = a.page.getByText(/^Somei ao rascunho de Ana Paula/).first()
  await aviso.waitFor({ timeout: 5000 })
  assert.match(await aviso.innerText(), /montado: janela de entrega, forma de pagamento e troco\.$/, `aviso: ${await aviso.innerText()}`)
  await a.contexto.close()
})

// ---- (E) abertura atrasada durante o Registrar ----
await conferir('(E) o Registrar cancela a abertura no ar: a resposta atrasada não troca o formulário nem o recebimento', async () => {
  const a = await abrir()
  await a.abrirSemCliente()
  await a.escolherCliente(a.aberto('Novo pedido'), 'ana', 'Ana Paula')
  const form = await aberta(a)
  const receber = await pagoAgoraDebito(form, a)
  a.mock.travas.doCliente = trava(); a.mock.travas.pagamento = trava()
  await a.escolherCliente(form, 'bruno', 'Bruno Lima')
  await ate(() => a.mock.aberturas === 2, 'a abertura do Bruno')
  await receber.click()
  await a.aberto('Pedido registrado').waitFor()
  await ate(() => a.mock.baixas.length === 1, 'o POST de pagamento')
  a.mock.travas.doCliente.soltar()
  await a.page.waitForTimeout(900)
  assert.equal(await a.aberto('Novo pedido de Bruno Lima').count(), 0, 'a abertura atrasada trocou o formulário')
  assert.equal(await a.aberto('Pedido registrado').count(), 1, 'o recebimento sumiu')
  a.mock.travas.pagamento.soltar()
  await a.contexto.close()
})
await conferir('(E2) se o Registrar falha, a busca volta a funcionar', async () => {
  const a = await abrir()
  await a.abrirSemCliente()
  await a.escolherCliente(a.aberto('Novo pedido'), 'ana', 'Ana Paula')
  const form = await aberta(a)
  const receber = await pagoAgoraDebito(form, a)
  a.mock.travas.doCliente = trava(); a.mock.falharGerar = true
  await a.escolherCliente(form, 'bruno', 'Bruno Lima')
  await ate(() => a.mock.aberturas === 2, 'a abertura do Bruno')
  await receber.click()
  await form.getByRole('alert').filter({ hasText: /recusado|Pedido/i }).first().waitFor({ timeout: 6000 })
  a.mock.travas.doCliente.soltar()
  await a.page.waitForTimeout(700)
  assert.equal(await a.aberto('Novo pedido de Bruno Lima').count(), 0, 'a abertura cancelada trocou o formulário')
  await a.escolherCliente(form, 'bruno', 'Bruno Lima')
  await a.aberto('Novo pedido de Bruno Lima').waitFor({ timeout: 6000 })
  await a.contexto.close()
})

// ---- (F) pedido que chega com a tela aberta e depois é entregue (a leitura sem SSE roda a cada 15 s) ----
await conferir('(F) a montagem guardada volta quando o pedido que chegou depois é entregue', async () => {
  const a = await abrir()
  await a.abrirSemCliente()
  await a.montar(a.aberto('Novo pedido'))
  await a.escolherCliente(a.aberto('Novo pedido'), 'ana', 'Ana Paula')
  const ana = await aberta(a)
  await ana.getByText(/1 item · /).first().waitFor()
  a.mock.gerado = true; a.mock.emAndamento = true; a.mock.itensDoPedido = ITENS_DO_PEDIDO
  await a.page.getByText(/já tem um em andamento/).first().waitFor({ timeout: 40000 })
  const durante = (await a.rascunhos())['cli-0']
  assert.ok(durante?.itens?.length === 1 && durante.janela, `a montagem não ficou guardada com o pedido aberto: ${JSON.stringify(durante)}`)
  a.mock.status = 'entregue'
  await a.page.getByText(/já tem um em andamento/).first().waitFor({ state: 'hidden', timeout: 40000 })
  await ana.getByText(/1 item · /).first().waitFor()
  await a.page.waitForTimeout(1500)
  const depois = (await a.rascunhos())['cli-0']
  assert.ok(depois?.itens?.length === 1 && depois.janela, `a montagem guardada foi apagada: ${JSON.stringify(depois)}; escritas: ${a.mock.escritas.join(', ')}; tela: ${(await a.regiaoDoPedido.first().innerText().catch(() => 'sem tela')).replace(/\s+/g, ' ').slice(0, 160)}`)
  assert.deepEqual(a.mock.escritas.filter((e) => !/do-cliente/.test(e)), [], 'gravou na API')
  await a.contexto.close()
})

// ---- (J) último pedido já entregue: a montagem entra numa comanda nova e nada é gravado no pedido antigo ----
await conferir('(J) cliente com o último pedido entregue recebe a montagem, sem escrita no pedido antigo', async () => {
  const a = await abrir()
  await a.abrirSemCliente()
  await a.montar(a.aberto('Novo pedido'))
  a.mock.gerado = true; a.mock.emAndamento = true; a.mock.itensDoPedido = ITENS_DO_PEDIDO; a.mock.status = 'entregue'
  await a.escolherCliente(a.aberto('Novo pedido'), 'ana', 'Ana Paula')
  const ana = await aberta(a)
  await a.page.waitForTimeout(3000)
  assert.deepEqual(a.mock.escritas.filter((e) => !/do-cliente/.test(e)), [], 'gravou no pedido entregue')
  await ana.getByText(/1 item · /).first().waitFor()
  const r = (await a.rascunhos())['cli-0']
  assert.ok(r?.itens?.length === 1 && r.janela, `a montagem se perdeu: ${JSON.stringify(r)}`)
  await a.contexto.close()
})

// ---- (G) cliente aberta direto, sem itens: a escolha vale na tela e fica guardada só para ela ----
await conferir('(G) janela e pagamento escolhidos antes do primeiro item aparecem e ficam com a cliente', async () => {
  const a = await abrir({ tela: CLIENTES })
  const ficha = await a.abrirFicha('Ana Paula')
  await ficha.getByRole('button', { name: 'Novo pedido', exact: true }).click()
  const ana = await aberta(a)
  const entrega = await a.montar(ana, { itens: false })
  await entrega.getByRole('radiogroup', { name: 'Meio de pagamento' }).getByRole('radio', { name: /Dinheiro/i }).first().click()
  await entrega.getByLabel(/troco/i).fill('70')
  await somarLasanha(ana)
  assert.match(await ana.getByLabel(/troco/i).inputValue(), /70,00/, 'o troco não ficou')
  await a.page.waitForTimeout(300)
  const r = (await a.rascunhos())['cli-0']
  assert.ok(r?.janela && r?.meio && r?.trocoPara === 70, `escolhas perdidas: ${JSON.stringify(r)}`)
  await a.contexto.close()
})

await encerrar('ok prova-3537-f12-navegador: recebimento, escolhas da cliente, aviso de soma e abertura atrasada')
