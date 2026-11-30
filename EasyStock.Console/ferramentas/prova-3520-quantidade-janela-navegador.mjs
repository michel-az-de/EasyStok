// #3520: na janela "Novo pedido" de verdade, a quantidade é digitável no computador e no toque: grava ao sair ou no
// Enter, Continuar leva o digitado, vazio não remove e um rascunho de 1.200 unidades volta inteiro. HTTP controlado.
import assert from 'node:assert/strict'
import { createRequire } from 'node:module'
import { mkdirSync } from 'node:fs'
import { resolve, join } from 'node:path'
const { chromium } = createRequire(import.meta.url)(process.env.PLAYWRIGHT_MODULE ?? 'playwright')
const URL_CONSOLE = process.env.CONSOLE_TEST_URL ?? 'http://localhost:5735'
const saida = resolve(import.meta.dirname, '../../.build/3520/prints')
mkdirSync(saida, { recursive: true })

const pessoa = { id: 'cli-0', revisao: 1, nome: 'Ana Paula', telefone: '+5511999990000', email: '', ativo: true, orderCount: 0 }
const conversa = () => ({ id: 'conv-cli-0', contatoNome: pessoa.nome, contatoIdExterno: pessoa.telefone.slice(1), clienteId: pessoa.id, vinculoRevisao: 1, canal: 'WhatsApp', situacao: 'Automatica', ultimaMensagemEm: new Date().toISOString(), naoLidas: 0, ultimaMensagemTexto: null })
const bolo = { id: 'bolo', nome: 'Bolo de pote', precoCentavos: 1200, estoqueAtual: 5, disponivel: true, linha: 'paraServir' }

const browser = await chromium.launch({ headless: true })
const erros = []
try {
  for (const largura of [1280, 360]) {
    const toque = largura < 500
    const contexto = await browser.newContext({ viewport: { width: largura, height: 800 }, isMobile: toque, hasTouch: toque, locale: 'pt-BR', timezoneId: 'America/Sao_Paulo', reducedMotion: 'reduce' })
    await contexto.addInitScript(() => sessionStorage.setItem('easystok.sessao', JSON.stringify({ token: 'fixture-controlada', expiraEm: Date.now() + 3600000, empresa: { id: 'empresa', nome: 'Loja da quantidade' }, usuario: { id: 'tatiana', nome: 'Atendente de teste' } })))
    let aberta = false
    await contexto.route('**/api/**', async (route) => {
      const req = route.request(), path = new URL(req.url()).pathname
      if (!path.startsWith('/api/')) return route.continue()
      const ok = (data, extra = {}) => route.fulfill({ json: { data, ...extra } })
      if (req.method() === 'POST' && path === '/api/atendimento/conversas/do-cliente') { aberta = true; return ok(conversa()) }
      if (path.endsWith('/simulacao')) return route.fulfill({ status: 409, json: { error: { code: 'SEM_SIMULACAO', message: 'Simulação fora desta prova' } } })
      assert.ok(req.method() === 'GET' || path.endsWith('/marcar-lida'), `Escrita inesperada: ${req.method()} ${path}`)
      if (path === '/api/auth/me/modulos') return ok({ modulos: ['atendimento', 'cadastros'].map((id) => ({ id, liberado: true })), acoes: { verPedidos: true, atenderConversas: true } })
      if (path === '/api/clientes') return ok([pessoa], { meta: { total: 1, totalCount: 1 } })
      if (path === '/api/clientes/buscar') return ok([pessoa])
      if (path === '/api/pedidos') return ok([], { meta: { total: 0, totalCount: 0 } })
      if (path === '/api/clientes/cli-0') return ok({ cliente: pessoa, alteracoes: [] })
      if (path === '/api/atendimento/conversas') return ok(aberta ? [conversa()] : [])
      if (path.endsWith('/mensagens')) return ok([])
      if (path.endsWith('/pedido')) return ok(null)
      if (path.endsWith('/dossie')) return ok({ cliente: pessoa, enderecos: [], totalPedidos: 0, notas: [], tags: [] })
      if (path === '/api/atendimento/configuracao') return ok({ slaRespostaMinutos: 5 })
      if (path === '/api/atendimento/agenda') return ok({ lojaDisponivel: true, dias: [] })
      if (path === '/api/atendimento/comanda/cardapio') return ok({ itens: [bolo], porcoes: {} })
      if (path === '/api/notificacoes/badge') return ok({ count: 0 })
      return ok([])
    })
    const page = await contexto.newPage()
    page.setDefaultTimeout(12000)
    page.on('pageerror', (e) => erros.push(e.message))
    const tocar = (alvo) => (toque ? alvo.tap() : alvo.click())
    const janela = page.getByRole('dialog', { name: 'Novo pedido de Ana Paula' })
    const campo = janela.getByRole('textbox', { name: 'Unidades de Bolo de pote' })
    async function abrir() {
      await page.goto(`${URL_CONSOLE}/#/m/cadastros/pedidos`)
      await tocar(page.getByRole('button', { name: 'Novo pedido', exact: true }))
      const escolha = page.getByRole('dialog', { name: 'Novo pedido', exact: true })
      await escolha.getByRole('searchbox', { name: 'Cliente' }).fill('ana')
      await tocar(escolha.getByRole('button', { name: /pedido de Ana Paula$/ }))
      await janela.waitFor()
    }
    await abrir()
    await tocar(janela.getByRole('button', { name: 'Somar Bolo de pote', exact: true }))
    assert.equal(await campo.inputValue(), '1')

    // Tocar seleciona tudo; Continuar logo depois de digitar leva o digitado.
    await tocar(campo); await page.keyboard.type('150')
    assert.equal(await campo.inputValue(), '150', `substitui o valor (${largura})`)
    await tocar(janela.getByRole('button', { name: 'Continuar', exact: true }))
    await janela.getByText('150 itens', { exact: false }).waitFor()
    await janela.getByRole('heading', { name: 'Endereço de entrega' }).waitFor()
    await tocar(janela.getByRole('button', { name: 'Voltar', exact: true }))
    assert.equal(await campo.inputValue(), '150')

    // Vazio e zero não removem o prato; o campo volta ao que estava. O Enter grava sem tirar o foco.
    await tocar(campo); await page.keyboard.press('Control+A'); await page.keyboard.press('Backspace')
    assert.equal(await campo.inputValue(), '')
    await page.keyboard.press('Enter')
    assert.equal(await campo.inputValue(), '150', 'vazio volta ao anterior')
    await campo.fill('0'); await page.keyboard.press('Enter')
    assert.equal(await campo.inputValue(), '150', 'zero volta ao anterior')
    await campo.fill('12'); await page.keyboard.press('Enter')
    await janela.getByText('12 itens', { exact: false }).waitFor()
    assert.equal(await campo.evaluate((el) => el === document.activeElement), true, 'o Enter não perde o foco')
    // O botão age sobre o que acabou de ser digitado.
    await campo.fill('20')
    await tocar(janela.getByRole('button', { name: 'Somar um Bolo de pote' }))
    assert.equal(await campo.inputValue(), '21', `o + soma sobre o digitado (${largura})`)
    await tocar(janela.getByRole('button', { name: 'Tirar um Bolo de pote' }))
    assert.equal(await campo.inputValue(), '20')

    // Quatro dígitos cabem inteiros; letra e quinto dígito não entram.
    await tocar(campo); await page.keyboard.type('9999'); await page.keyboard.type('9a')
    assert.equal(await campo.inputValue(), '9999')
    const medida = await campo.evaluate((el) => ({ cabe: el.scrollWidth <= el.clientWidth, fonte: parseFloat(getComputedStyle(el).fontSize), largura: el.getBoundingClientRect().width, altura: el.getBoundingClientRect().height }))
    assert.ok(medida.cabe && medida.fonte >= 16 && medida.largura < 120 && medida.altura >= 44, JSON.stringify(medida))
    assert.equal(await page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth), true, 'sem rolagem lateral')
    await page.keyboard.press('Enter')
    await page.screenshot({ path: join(saida, `janela-${largura}.png`) })

    // Rascunho grande: recarregar e reabrir devolve a quantidade.
    await campo.fill('1200'); await page.keyboard.press('Enter')
    await janela.getByText('1200 itens', { exact: false }).waitFor()
    await page.reload()
    await page.evaluate(() => { Object.keys(sessionStorage).filter((k) => k.startsWith('easystok.visita')).forEach((k) => sessionStorage.removeItem(k)) })
    await abrir()
    await campo.waitFor()
    assert.equal(await campo.inputValue(), '1200', `o rascunho volta inteiro (${largura})`)
    await contexto.close()
  }
  assert.deepEqual(erros, [])
  console.log('prova-3520-quantidade-janela-navegador: ok em 1280 e 360 (digitar, Continuar, vazio e zero, botões, 9999 e rascunho de 1200).')
} finally {
  await browser.close()
}
