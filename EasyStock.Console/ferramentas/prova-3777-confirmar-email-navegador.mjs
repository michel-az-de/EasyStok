/* eslint-disable no-console */
// Prova da #3777, com HTTP controlado e sem API real: o link do e-mail abre a página que confirma o endereço novo.
//   - abrir o link não confirma nada; só o botão envia, uma vez, com o token no corpo e nunca na query string;
//   - o token sai da barra de endereço, e recarregar a página não perde o link;
//   - cada resposta da API tem uma saída com o que fazer.
//
//   node ferramentas/rodar-provas.mjs 3777
import assert from 'node:assert/strict'
import { createRequire } from 'node:module'

const require = createRequire(import.meta.url)
const { chromium } = require(process.env.PLAYWRIGHT_MODULE ?? 'playwright')
const origem = process.env.CONSOLE_URL ?? 'http://127.0.0.1:5790'
const TOKEN = 'token-da-prova-3777'

const browser = await chromium.launch({ headless: true })
const falhas = []
let passou = 0
const caso = async (descricao, resposta, fn, { logado = false, hash = `#/confirmar-email?t=${TOKEN}` } = {}) => {
  const context = await browser.newContext({ viewport: { width: 390, height: 780 }, reducedMotion: 'reduce' })
  const pedidos = []
  try {
    await context.grantPermissions(['local-network-access'], { origin: origem })
    if (logado) {
      await context.addInitScript(() => {
        if (sessionStorage.getItem('prova.sessao')) return
        sessionStorage.setItem('prova.sessao', '1')
        sessionStorage.setItem('easystok.sessao', JSON.stringify({
          token: 'teste-ui-controlado', expiraEm: Date.now() + 3600000,
          empresa: { id: '11111111-1111-4111-8111-111111111111', nome: 'Empresa de teste' }, usuario: { id: 'u-outra', nome: 'Outra pessoa', nivel: 'Admin' },
        }))
      })
    }
    await context.route('**/api/**', async (route) => {
      const pedido = route.request()
      const url = new URL(pedido.url())
      if (!url.pathname.startsWith('/api/')) return route.continue()
      if (url.pathname !== '/api/auth/confirmar-email') return route.fulfill({ json: { data: [] } })
      pedidos.push({ busca: url.search, corpo: pedido.postDataJSON(), autorizacao: pedido.headers().authorization ?? null })
      return resposta(route, pedidos.length)
    })
    const page = await context.newPage()
    page.setDefaultTimeout(8000)
    await page.goto(`${origem}/${hash}`, { waitUntil: 'domcontentloaded' })
    await fn(page, pedidos)
    passou += 1
    console.log('ok    ' + descricao)
  } catch (erro) {
    falhas.push(descricao)
    console.log(`FALHA ${descricao}\n      ${erro.message.split('\n').slice(0, 4).join(' ')}`)
  } finally {
    await context.close()
  }
}
const titulo = (page, nome) => page.getByRole('heading', { level: 1, name: nome })
const confirmar = (page) => page.getByRole('button', { name: 'Confirmar e-mail' })
// O atraso deixa o segundo clique do duplo clique cair no botão ainda ocupado.
const ok = async (route) => {
  await new Promise((pronto) => setTimeout(pronto, 150))
  return route.fulfill({ json: { sucesso: true, mensagem: 'Email confirmado com sucesso!' } })
}
const recusa = (status, json) => (route) => route.fulfill({ status, json })

await caso('abrir o link não confirma; o botão envia uma vez, com o token só no corpo', ok, async (page, pedidos) => {
  await titulo(page, 'Confirme o e-mail novo').waitFor()
  await page.waitForFunction(() => window.location.hash === '#/confirmar-email')
  assert.equal(pedidos.length, 0)
  await page.reload({ waitUntil: 'domcontentloaded' })
  await confirmar(page).dblclick()
  await titulo(page, 'E-mail confirmado').waitFor()
  assert.deepEqual(pedidos, [{ busca: '', corpo: { token: TOKEN }, autorizacao: null }])
  assert.equal(await page.evaluate(() => document.activeElement?.tagName), 'H1', 'o foco acompanha a tela nova')
  await page.getByRole('button', { name: 'Entrar' }).click()
  await page.getByLabel('E-mail').waitFor()
  assert.equal(await page.evaluate(() => sessionStorage.getItem('easystok.confirmar-email')), null)
})

await caso('link usado ou vencido diz o que fazer, sem insistir', recusa(400, { erro: 'Token inválido ou expirado.' }), async (page) => {
  await confirmar(page).click()
  await titulo(page, 'Este link já não vale').waitFor()
  assert.equal(await confirmar(page).count(), 0)
})

await caso('muitas tentativas: pede para esperar', recusa(429, {}), async (page) => {
  await confirmar(page).click()
  await titulo(page, 'Muitas tentativas seguidas').waitFor()
})

await caso('falha do servidor avisa e deixa tentar de novo', (route, vez) => (vez === 1 ? route.fulfill({ status: 500, json: {} }) : ok(route)), async (page) => {
  await confirmar(page).click()
  await page.getByRole('alert').waitFor()
  await confirmar(page).click()
  await titulo(page, 'E-mail confirmado').waitFor()
})

await caso('página aberta sem o link pede o e-mail de novo', ok, async (page, pedidos) => {
  await titulo(page, 'Abra o link do e-mail de novo').waitFor()
  assert.equal(pedidos.length, 0)
}, { hash: '#/confirmar-email' })

await caso('com outra pessoa logada no aparelho, confirmar leva para o login', ok, async (page, pedidos) => {
  await confirmar(page).click()
  await titulo(page, 'E-mail confirmado').waitFor()
  assert.equal(pedidos[0].autorizacao, null, 'a confirmação não leva a sessão de quem está no aparelho')
  await page.getByRole('button', { name: 'Entrar' }).click()
  await page.getByLabel('E-mail').waitFor()
}, { logado: true })

await browser.close()
console.log(`\n${passou} passaram, ${falhas.length} falharam.`)
if (falhas.length) process.exit(1)
