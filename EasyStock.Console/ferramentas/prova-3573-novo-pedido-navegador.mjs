// #3573: os três Important da 11ª revisão da PR #3554 no Novo pedido.
// (R) Registrar sem confirmação: a montagem que volta não registra de novo sem a conferência explícita, nem ao reabrir.
// (K) Ctrl+K durante o Registrar não abre a busca, que levaria a outra tela e esconderia o resultado.
// (S) Voltar do Novo pedido para Pedidos devolve a rolagem da lista.
// Prova de navegador: o Playwright (PLAYWRIGHT_MODULE) abre em apoio-3537-formulario.mjs.
import assert from 'node:assert/strict'
import { resolve } from 'node:path'
import { encerrar, ITENS_DO_PEDIDO, escolherSemItens, pagoAgoraDebito, conferir, trava, abrir, aberta, somarLasanha, reabrirAna, CLIENTES, PEDIDOS, PRINTS } from './apoio-3537-formulario.mjs'

const posts = (a) => a.mock.escritas.filter((e) => /^POST .*conv-cli-0\/pedido$/.test(e)).length
const SEM_CONFIRMACAO = /pode já ter virado pedido/

// Registrar sem confirmação; o pedido aparece em andamento e depois é entregue: a montagem volta.
async function registrarSemConfirmacaoEVoltar() {
  const a = await abrir()
  await escolherSemItens(a)
  await a.escolherCliente(a.aberto('Novo pedido'), 'ana', 'Ana Paula')
  const ana = await aberta(a)
  const receber = await pagoAgoraDebito(ana, a)
  a.mock.respostaPerdida = true; a.mock.falharLerPedido = true
  await receber.click()
  await a.page.getByText(/Não foi possível confirmar se o pedido foi criado/).first().waitFor({ timeout: 15000 })
  a.mock.emAndamento = true; a.mock.itensDoPedido = ITENS_DO_PEDIDO; a.mock.falharLerPedido = false
  await a.page.getByRole('button', { name: 'Abrir o pedido em andamento' }).waitFor({ timeout: 40000 })
  a.mock.status = 'entregue'
  await ana.getByText(/1 item · /).first().waitFor({ timeout: 40000 })
  a.mock.respostaPerdida = false
  await a.page.waitForTimeout(500)
  return { a, ana }
}
const registrarDeNovo = async (a, regiao) => {
  // `force`: bloqueado ele tem `aria-disabled`, mas o clique continua valendo (leva ao que falta).
  await regiao.getByRole('button', { name: /^Registrar (e receber|pedido)$/ }).click({ force: true })
  await a.page.waitForTimeout(1500)
}

await conferir('(R1) na mesma tela, a montagem que volta avisa e não registra de novo', async () => {
  const { a, ana } = await registrarSemConfirmacaoEVoltar()
  assert.equal(posts(a), 1, 'esperava 1 POST antes')
  await registrarDeNovo(a, ana)
  assert.equal(posts(a), 1, 'registrou de novo sem conferir')
  await ana.getByText(SEM_CONFIRMACAO).first().waitFor({ timeout: 3000 })
  await a.contexto.close()
})
await conferir('(R2) mexer na montagem, fechar e reabrir: o aviso continua e o Registrar não duplica', async () => {
  const { a, ana } = await registrarSemConfirmacaoEVoltar()
  await ana.getByRole('region', { name: 'Cardápio do dia', exact: true }).getByRole('button', { name: /^Somar Lasanha Bolonhesa/ }).first().click()
  await ana.getByText(/2 itens · /).first().waitFor()
  await a.page.waitForTimeout(500)
  assert.equal((await a.rascunhos())['cli-0']?.itens?.[0]?.qtd, 2, 'a soma não foi guardada')
  await a.irPara(CLIENTES)
  await a.page.reload()
  await a.page.waitForTimeout(800)
  const volta = await reabrirAna(a)
  await volta.getByText(/2 itens · /).first().waitFor({ timeout: 30000 }).catch(async (e) => { await a.page.screenshot({ path: resolve(PRINTS, '3573-r2.png') }); throw e })
  await volta.getByText(SEM_CONFIRMACAO).first().waitFor({ timeout: 3000 })
  await registrarDeNovo(a, volta)
  assert.equal(posts(a), 1, 'registrou de novo sem conferir')
  await a.contexto.close()
})
await conferir('(R3) depois de conferir em Pedidos, o Registrar volta a valer', async () => {
  const { a, ana } = await registrarSemConfirmacaoEVoltar()
  await ana.getByRole('button', { name: /^Conferi/ }).click()
  await a.page.waitForTimeout(300)
  assert.equal(await ana.getByText(SEM_CONFIRMACAO).count(), 0, 'o aviso ficou depois da conferência')
  await registrarDeNovo(a, ana)
  assert.equal(posts(a), 2, 'o Registrar não voltou a valer')
  await a.contexto.close()
})

const busca = (a) => a.page.getByRole('dialog', { name: 'Buscar na Casa', exact: true })
await conferir('(K1) Ctrl+K no meio do Registrar não abre a busca; depois do resultado, abre', async () => {
  const a = await abrir({ travas: { gerar: trava(), pagamento: trava() } })
  await escolherSemItens(a)
  await a.escolherCliente(a.aberto('Novo pedido'), 'ana', 'Ana Paula')
  const ana = await aberta(a)
  const receber = await pagoAgoraDebito(ana, a)
  await receber.click()
  await ana.getByRole('button', { name: 'Registrando…' }).waitFor()
  await a.page.keyboard.press('Control+k')
  await a.page.waitForTimeout(500)
  assert.equal(await busca(a).count(), 0, 'a busca abriu durante o POST')
  a.mock.travas.gerar.soltar()
  await a.aberto('Pedido registrado').waitFor({ timeout: 15000 })
  await a.page.keyboard.press('Control+k')
  await a.page.waitForTimeout(500)
  assert.equal(await busca(a).count(), 0, 'a busca abriu durante o recebimento')
  a.mock.travas.pagamento.soltar()
  await a.page.getByText(/lançado no caixa|consta como pago/).first().waitFor({ timeout: 15000 })
  await a.page.waitForTimeout(500)
  await a.page.keyboard.press('Control+k')
  await busca(a).waitFor({ timeout: 3000 })
  await a.contexto.close()
})

const LISTA = Array.from({ length: 60 }, (_, i) => ({
  id: `pedido-${i + 1}`, numeroDoDia: i + 1, clienteId: 'cli-0', clienteNome: 'Ana Paula', clienteTelefone: '11999990000',
  status: 'aguardando_pagamento', total: 40 + i, totalPago: 0, origem: 'web', criadoEm: new Date(Date.now() - i * 60000).toISOString(),
}))
await conferir('(S1) voltar do Novo pedido devolve a rolagem de Pedidos', async () => {
  const a = await abrir({ tela: PEDIDOS, lista: LISTA })
  await a.page.locator('tbody tr').nth(50).waitFor({ timeout: 90000 })
  const antes = await a.page.evaluate(() => {
    const m = document.querySelector('[data-area-do-pedido]')
    m.scrollTop = 900
    return { area: m.scrollTop, janela: window.scrollY, maximo: m.scrollHeight - m.clientHeight }
  })
  assert.ok(antes.area >= 900, `a lista não rola: ${JSON.stringify(antes)}`)
  // Clique pelo DOM: o do Playwright rolaria até o botão e mudaria a medida.
  await a.page.evaluate(() => [...document.querySelectorAll('button')].find((b) => /^(Novo|Continuar) pedido$/.test(b.textContent.trim())).click())
  await a.aberto('Novo pedido').waitFor()
  await a.page.waitForTimeout(400)
  await a.page.getByRole('button', { name: /^← Voltar para/ }).click()
  await a.aberto('Novo pedido').waitFor({ state: 'hidden' })
  await a.page.waitForTimeout(400)
  const depois = await a.page.evaluate(() => document.querySelector('[data-area-do-pedido]').scrollTop)
  console.log(`(S1) rolagem antes ${antes.area}, depois ${depois}`)
  assert.equal(depois, antes.area, `a lista perdeu a rolagem: ${antes.area} -> ${depois}`)
  await a.contexto.close()
})

await encerrar('ok prova-3573-novo-pedido-navegador: rascunho sem confirmação, Ctrl+K no Registrar e rolagem de Pedidos')
