/* eslint-disable no-console */
// #3648: remover uma foto da galeria no editor do prato, no Console real com HTTP controlado (sem chamada à loja).
// Cada foto tem o seu Remover; nada sai sem confirmar; o contador cai; a capa removida passa a vez para a próxima;
// o que foi digitado na ficha continua. EVIDENCIAS_3648 muda a pasta das capturas.
import assert from 'node:assert/strict'
import { createRequire } from 'node:module'
import { mkdirSync } from 'node:fs'
import { join, resolve } from 'node:path'
import { abrirFilaInteira } from './apoio-fila.mjs'
const { chromium } = createRequire(import.meta.url)(process.env.PLAYWRIGHT_MODULE ?? 'playwright')
const pasta = resolve(process.env.EVIDENCIAS_3648 ?? join(import.meta.dirname, '../.build/3648'))
mkdirSync(pasta, { recursive: true })
const origem = process.env.CONSOLE_URL ?? 'http://127.0.0.1:5790'
const empresa = '11111111-1111-4111-8111-111111111111', usuario = '22222222-2222-4222-8222-222222222222'
const PIXEL = Buffer.from('iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==', 'base64')
// O endereço que a API guarda (original) e o que a tela mostra (exibição) são diferentes: a remoção manda o original.
const original = (n) => `https://arquivos.exemplo/files/cardapios/loja/vitrine/prato/${n}.webp`
const exibicao = (n) => `/api/public/cardapio/fotos/loja/vitrine/prato/${n}.webp`
const browser = await chromium.launch({ headless: true })
const erros = []

async function abrir(quantidade, { falhar = false } = {}) {
  const contexto = await browser.newContext({ viewport: { width: 1440, height: 1000 }, locale: 'pt-BR', timezoneId: 'America/Sao_Paulo', reducedMotion: 'reduce' })
  await contexto.addInitScript(({ empresa, usuario }) => sessionStorage.setItem('easystok.sessao', JSON.stringify({ token: 'prova-controlada', expiraEm: Date.now() + 3600000,
    empresa: { id: empresa, nome: 'Loja de teste' }, usuario: { id: usuario, nome: 'Dona de teste' } })), { empresa, usuario })
  const fotos = Array.from({ length: quantidade }, (_, i) => original(i + 1))
  const prato = { id: 'prato', nome: 'Lasanha de teste', linha: 'ParaServir', porcao: '500 g', preco: 38, porcoes: [], descricao: '', fotoUrl: fotos[0], fotos }
  const remocoes = []
  await contexto.route('**/api/**', async (route) => {
    const req = route.request(), path = new URL(req.url()).pathname
    if (!path.startsWith('/api/')) return route.continue()
    const ok = (data) => route.fulfill({ json: { data } })
    if (path.startsWith('/api/public/cardapio/fotos/')) return route.fulfill({ contentType: 'image/png', body: PIXEL })
    if (path === '/api/auth/me/modulos') return ok({ modulos: ['atendimento', 'cardapio'].map((id) => ({ id, liberado: true })), acoes: { editarAtendimento: true, editarCardapio: true } })
    if (path === '/api/atendimento/conversas') return ok([{ id: 'conversa', contatoNome: 'Maria', contatoIdExterno: '5511987650000', clienteId: 'cliente', canal: 'WhatsApp', situacao: 'Assumida', assumidaPorUsuarioId: usuario, assumidaPorNome: 'Dona de teste', ultimaMensagemEm: new Date().toISOString(), naoLidas: 0 }])
    if (path === '/api/atendimento/atendentes') return ok([{ id: usuario, nome: 'Dona de teste' }])
    if (path === '/api/atendimento/configuracao') return ok({ slaRespostaMinutos: 5 })
    if (path === '/api/atendimento/agenda') return ok({ lojaDisponivel: true, dias: [] })
    if (path === '/api/atendimento/comanda/cardapio' && req.method() === 'GET') return ok({ itens: [{ id: prato.id, nome: prato.nome, pesoExibicao: '500 g', precoCentavos: 3800, disponivel: true, estoqueAtual: 10, categoria: 'Massas' }], porcoes: {} })
    if (path === `/api/atendimento/comanda/cardapio/${prato.id}/foto/remover`) {
      const { url } = req.postDataJSON()
      remocoes.push(url)
      if (falhar) return route.fulfill({ status: 400, json: { error: { code: 'VALIDACAO', message: 'Não foi possível remover a foto.' } } })
      // Mesma regra do servidor: a capa removida passa a vez para a próxima.
      prato.fotos = prato.fotos.filter((f) => f !== url)
      if (prato.fotoUrl === url) prato.fotoUrl = prato.fotos[0] ?? null
      return route.fulfill({ status: 204 })
    }
    if (path === `/api/atendimento/comanda/cardapio/${prato.id}`) return ok(prato)
    if (path.endsWith('/pedido')) return ok(null)
    if (path.endsWith('/estornos-manuais')) return ok({ pagamentos: [], estornos: [] })
    if (path.endsWith('/dossie')) return ok({ cliente: { id: 'cliente', nome: 'Maria', telefone: '+5511987650000' }, enderecos: [], totalPedidos: 0, notas: [], tags: [] })
    return ok([])
  })
  const page = await contexto.newPage()
  page.setDefaultTimeout(12000)
  page.setDefaultNavigationTimeout(60000)
  page.on('pageerror', (e) => erros.push(e.message))
  await page.goto(`${origem}/#/m/atendimento/balcao`)
  await abrirFilaInteira(page, { timeout: 30000 })
  await page.getByRole('button', { name: /^Maria/ }).first().click()
  await page.getByRole('button', { name: 'Adicionar itens', exact: true }).click()
  await page.getByRole('heading', { name: 'Cardápio de hoje', exact: true }).waitFor()
  await page.getByRole('button', { name: /Ingredientes e detalhes/ }).first().click()
  await page.getByRole('button', { name: 'Editar prato e fotos' }).click()
  const editor = page.getByRole('dialog', { name: 'Editar prato' })
  await editor.getByRole('textbox', { name: 'Nome do prato' }).waitFor()
  const remover = (n) => editor.getByRole('button', { name: `Remover a foto ${n} da galeria`, exact: true })
  const confirmacao = editor.getByRole('alert').filter({ hasText: 'da galeria?' })
  const capturar = async (nome) => { await page.evaluate(() => document.fonts.ready); await page.screenshot({ path: join(pasta, `${nome}.png`) }) }
  return { contexto, page, editor, remover, confirmacao, remocoes, capturar }
}

try {
  {
    const { contexto, page, editor, remover, confirmacao, remocoes, capturar } = await abrir(4)
    await editor.getByText('Galeria · 4 de 5 fotos').waitFor()
    assert.equal(await editor.getByRole('button', { name: /^Remover a foto \d da galeria$/ }).count(), 4, 'cada foto tem o seu Remover')
    // O que foi digitado antes de remover precisa continuar na ficha.
    const descricao = editor.getByRole('textbox', { name: 'Descrição para o cliente' })
    await descricao.fill('Massa fresca da casa')
    await capturar('1-galeria-com-4')

    // Desistir não grava.
    await remover(3).click()
    await confirmacao.getByText('Remover a foto 3 da galeria?').waitFor()
    await confirmacao.getByText('Ela deixa de aparecer no cardápio.').waitFor()
    assert.equal(await confirmacao.evaluate((el) => el === document.activeElement), true, 'o foco vai para a confirmação')
    // D14: destaque por contorno uniforme, nunca barra só à esquerda.
    const bordas = await confirmacao.evaluate((el) => { const s = getComputedStyle(el); return [s.borderLeftWidth, s.borderTopWidth, s.borderRightWidth, s.borderBottomWidth, s.borderLeftColor, s.borderTopColor] })
    assert.deepEqual(bordas.slice(0, 4), Array(4).fill(bordas[0]), 'contorno uniforme nos quatro lados')
    assert.equal(bordas[4], bordas[5], 'a borda esquerda tem a mesma cor das outras')
    await capturar('2-confirmacao')
    await confirmacao.getByRole('button', { name: 'Manter foto' }).click()
    await confirmacao.waitFor({ state: 'hidden' })
    assert.deepEqual(remocoes, [], 'Manter foto não grava')
    await editor.getByText('Galeria · 4 de 5 fotos').waitFor()

    // Confirmar tira a foto e o contador cai.
    await remover(3).click()
    await confirmacao.getByRole('button', { name: 'Remover foto', exact: true }).click()
    await editor.getByText('Galeria · 3 de 5 fotos').waitFor()
    assert.deepEqual(remocoes, [original(3)], 'a remoção manda o endereço original, não o de exibição')
    const aviso = editor.getByText('Foto removida. Ela saiu do cardápio.')
    await aviso.waitFor()
    assert.equal(await aviso.evaluate((el) => el === document.activeElement), true, 'o foco vai para o aviso da remoção')
    assert.deepEqual(await editor.locator('img[alt^="Ângulo"]').evaluateAll((imgs) => imgs.map((i) => new URL(i.src).pathname)), [1, 2, 4].map(exibicao))
    assert.equal(await descricao.inputValue(), 'Massa fresca da casa', 'o que foi digitado continua')
    await editor.getByText('Alterações ainda não salvas').waitFor()
    await capturar('3-galeria-com-3')

    // A capa removida passa a vez para a próxima foto.
    await remover(1).click()
    await confirmacao.getByText('Ela é a capa do prato. A próxima foto vira a capa.').waitFor()
    await confirmacao.getByRole('button', { name: 'Remover foto', exact: true }).click()
    await editor.getByText('Galeria · 2 de 5 fotos').waitFor()
    assert.equal(new URL(await editor.getByRole('img', { name: 'Foto de Lasanha de teste' }).getAttribute('src'), origem).pathname, exibicao(2), 'a foto 2 virou a capa')
    await capturar('4-capa-promovida')

    // Com uma foto só a galeria some: a última não sai por esta tela.
    await remover(2).click()
    await confirmacao.getByRole('button', { name: 'Remover foto', exact: true }).click()
    await editor.getByText(/Galeria ·/).waitFor({ state: 'hidden' })
    assert.equal(await editor.getByRole('button', { name: /^Remover a foto/ }).count(), 0)
    assert.deepEqual(remocoes, [original(3), original(1), original(4)])
    await page.evaluate(() => document.documentElement.setAttribute('data-theme', 'dark'))
    await capturar('5-uma-foto-tema-escuro')
    await contexto.close()
    console.log('ok  galeria: confirma antes de remover, contador cai de 4 a 2, capa passa a vez e a ficha digitada continua')
  }
  {
    const { contexto, editor, remover, confirmacao, remocoes, capturar } = await abrir(3, { falhar: true })
    await remover(2).click()
    await confirmacao.getByRole('button', { name: 'Remover foto', exact: true }).click()
    await editor.getByRole('alert').filter({ hasText: 'Não foi possível remover a foto.' }).waitFor()
    await editor.getByText('Galeria · 3 de 5 fotos').waitFor()
    assert.equal(await editor.getByText('Foto removida. Ela saiu do cardápio.').count(), 0, 'falha não anuncia remoção')
    assert.deepEqual(remocoes, [original(2)])
    await capturar('6-falha')
    await contexto.close()
    console.log('ok  falha do servidor: a mensagem aparece e a galeria fica como estava')
  }
  assert.deepEqual(erros, [], 'sem erro de página')
  console.log(`Prova #3648 concluída. Evidências em ${pasta}`)
} finally { await browser.close() }
