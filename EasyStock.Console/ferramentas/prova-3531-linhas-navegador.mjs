// #3531: na tela de verdade, o mesmo prato em duas linhas muda uma de cada vez na janela "Novo pedido", na Ficha e no
// cardápio, e as linhas continuam separadas depois de recarregar. HTTP controlado.
import assert from 'node:assert/strict'
import { createRequire } from 'node:module'
import { mkdirSync } from 'node:fs'
import { resolve, join } from 'node:path'
import { abrirFilaInteira } from './apoio-fila.mjs'
const { chromium } = createRequire(import.meta.url)(process.env.PLAYWRIGHT_MODULE ?? 'playwright')
const URL_CONSOLE = process.env.CONSOLE_TEST_URL ?? 'http://localhost:5735'
const saida = resolve(import.meta.dirname, '../../.build/3531/prints')
mkdirSync(saida, { recursive: true })

const pessoa = { id: 'cli-0', revisao: 1, nome: 'Ana Paula', telefone: '+5511999990000', email: '', ativo: true, orderCount: 0 }
const conversa = () => ({ id: 'conv-cli-0', contatoNome: pessoa.nome, contatoIdExterno: pessoa.telefone.slice(1), clienteId: pessoa.id, vinculoRevisao: 1, canal: 'WhatsApp', situacao: 'Assumida', ultimaMensagemEm: new Date().toISOString(), naoLidas: 0, ultimaMensagemTexto: null })
const bolo = { id: 'bolo', nome: 'Bolo de pote', precoCentavos: 1200, estoqueAtual: 20, disponivel: true, linha: 'paraServir' }

const browser = await chromium.launch({ headless: true })
const erros = []
try {
  for (const largura of [1280, 360]) {
    const toque = largura < 500
    const contexto = await browser.newContext({ viewport: { width: largura, height: 800 }, isMobile: toque, hasTouch: toque, locale: 'pt-BR', timezoneId: 'America/Sao_Paulo', reducedMotion: 'reduce' })
    await contexto.addInitScript(() => sessionStorage.setItem('easystok.sessao', JSON.stringify({ token: 'fixture-controlada', expiraEm: Date.now() + 3600000, empresa: { id: 'empresa', nome: 'Loja das linhas' }, usuario: { id: 'tatiana', nome: 'Atendente de teste' } })))
    await contexto.addInitScript(() => {
      if (!sessionStorage.getItem('prova.semVisita')) return
      Object.keys(sessionStorage).filter((k) => k.startsWith('easystok.visita') || k === 'prova.semVisita').forEach((k) => sessionStorage.removeItem(k))
    })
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
    page.on('console', (m) => { if (m.type() === 'error' && m.text().includes('same key')) erros.push(m.text()) })
    const tocar = (alvo) => (toque ? alvo.tap() : alvo.click())
    const janela = page.getByRole('region', { name: 'Novo pedido de Ana Paula', exact: true })
    const linhas = janela.getByRole('region', { name: 'Pedido', exact: true }).getByRole('listitem')
    const unidades = (i) => linhas.nth(i).getByRole('textbox', { name: 'Unidades de Bolo de pote' })
    const anotacao = (i) => linhas.nth(i).getByRole('textbox', { name: 'Observação de Bolo de pote' })
    const somarPrato = () => tocar(janela.getByRole('button', { name: /^Somar Bolo de pote, R\$/ }))
    const ler = async () => {
      const lidas = []
      for (let i = 0; i < await linhas.count(); i += 1) lidas.push([await unidades(i).inputValue(), await anotacao(i).inputValue()])
      return lidas
    }
    async function abrir() {
      await page.goto(`${URL_CONSOLE}/#/m/cadastros/pedidos`)
      await tocar(page.getByRole('button', { name: /^(Novo|Continuar) pedido$/ }).first())
      const escolha = page.getByRole('region', { name: 'Novo pedido', exact: true })
      await escolha.getByRole('combobox', { name: 'Buscar cliente' }).fill('ana')
      await tocar(escolha.getByRole('option', { name: /Ana Paula/ }))
      await janela.waitFor()
    }

    await abrir()
    await somarPrato()
    await anotacao(0).pressSequentially('sem coco')
    await somarPrato()
    assert.deepEqual(await ler(), [['1', 'sem coco'], ['1', '']], `duas linhas (${largura})`)
    assert.equal(await janela.getByRole('region', { name: 'Cardápio do dia', exact: true }).getByRole('button', { name: /^Somar Bolo de pote, R\$ .*, 2 no pedido$/ }).count(), 1, 'a cápsula do prato soma as linhas')
    await unidades(0).fill('2'); await unidades(0).press('Enter')
    await unidades(1).fill('3'); await unidades(1).press('Enter')
    await tocar(linhas.nth(1).getByRole('button', { name: 'Somar um Bolo de pote' }))
    assert.deepEqual(await ler(), [['2', 'sem coco'], ['4', '']], `o + muda só a segunda (${largura})`)
    await anotacao(1).pressSequentially('sem calda')
    assert.deepEqual(await ler(), [['2', 'sem coco'], ['4', 'sem calda']])
    assert.equal(await anotacao(1).evaluate((el) => el === document.activeElement), true, 'digitar não perde o foco')
    await page.screenshot({ path: join(saida, `janela-${largura}.png`) })

    // Sem a comanda guardada, só o rascunho da janela: a ordem "sem anotação primeiro" também volta inteira.
    await anotacao(0).fill('')
    await page.evaluate(() => sessionStorage.setItem('prova.semVisita', '1'))
    await page.reload()
    await abrir()
    await linhas.nth(1).waitFor()
    assert.deepEqual(await ler(), [['2', ''], ['4', 'sem calda']], `restaurar o rascunho mantém (${largura})`)
    // Recarregar: a comanda guardada na visita volta com as duas linhas, cada uma mudando sozinha.
    await page.reload()
    await abrir()
    await linhas.nth(1).waitFor()
    await tocar(linhas.nth(1).getByRole('button', { name: 'Somar um Bolo de pote' }))
    assert.deepEqual(await ler(), [['2', ''], ['5', 'sem calda']], `recarregar mantém (${largura})`)
    await tocar(linhas.nth(1).getByRole('button', { name: 'Tirar um Bolo de pote' }))
    await tocar(linhas.nth(0).getByRole('button', { name: 'Tirar um Bolo de pote' }))
    await tocar(linhas.nth(0).getByRole('button', { name: 'Tirar um Bolo de pote' }))
    assert.deepEqual(await ler(), [['4', 'sem calda']], 'zerar a primeira deixa a segunda')

    if (!toque) {
      // Ficha e cardápio do Atendimento, com duas linhas do prato.
      await somarPrato()
      await page.goto(`${URL_CONSOLE}/#/m/atendimento/balcao`)
      await abrirFilaInteira(page)
      await page.getByRole('button', { name: /Ana Paula/ }).first().click()
      await page.getByRole('button', { name: /^Revisar pedido/ }).first().click()
      const itens = page.getByRole('listitem').filter({ has: page.getByRole('button', { name: 'Anotação para Bolo de pote' }) })
      await itens.nth(1).waitFor()
      const quantidades = async () => [await itens.nth(0).locator('b[aria-live]').innerText(), await itens.nth(1).locator('b[aria-live]').innerText()]
      assert.deepEqual(await quantidades(), ['4', '1'])
      await itens.nth(1).getByRole('button', { name: 'Mais um', exact: true }).click()
      assert.deepEqual(await quantidades(), ['4', '2'], 'a Ficha muda só a linha tocada')
      await itens.nth(1).getByRole('button', { name: 'Anotação para Bolo de pote' }).click()
      const campos = page.getByRole('textbox', { name: 'Observação de Bolo de pote' })
      assert.equal(await campos.count(), 1, 'só a anotação tocada abre')
      await campos.pressSequentially('bem gelado')
      await campos.blur()
      await itens.nth(0).getByText('sem calda').waitFor()
      await itens.nth(1).getByText('bem gelado').waitFor()
      await page.screenshot({ path: join(saida, 'ficha.png') })

      // A janela do pedido fica por cima do botão igual do painel: vale o de dentro dela.
      await page.getByRole('complementary', { name: /^Pedido · / }).getByRole('button', { name: 'Adicionar itens', exact: true }).click()
      const cardapio = page.getByRole('complementary', { name: 'Cardápio de hoje' })
      await cardapio.getByText('6 no pedido').waitFor()
      // Sem linha lisa, o "−" do cartão age na última do prato.
      await cardapio.getByRole('button', { name: 'Tirar uma unidade de Bolo de pote' }).click()
      await cardapio.getByText('5 no pedido').waitFor()
      assert.deepEqual(await quantidades(), ['4', '1'])
      await page.screenshot({ path: join(saida, 'cardapio.png') })
    }
    await contexto.close()
  }
  assert.deepEqual(erros, [])
  console.log('prova-3531-linhas-navegador: ok em 1280 e 360 (janela, recarga, rascunho; Ficha e cardápio em 1280).')
} finally {
  await browser.close()
}
