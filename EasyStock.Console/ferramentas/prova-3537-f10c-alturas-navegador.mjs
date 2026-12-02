// #3537 F10c2: com comanda aberta + aviso de pedido em andamento, as 3 colunas da página têm altura útil (>= 320 px), o corpo
// rola quando o topo cresce, o último campo do centro é alcançável e clicável e o Registrar fica à vista, sem rolagem lateral.
import assert from 'node:assert/strict'
import { createRequire } from 'node:module'
const { chromium } = createRequire(import.meta.url)(process.env.PLAYWRIGHT_MODULE ?? 'playwright')
const URL_CONSOLE = process.env.CONSOLE_TEST_URL ?? 'http://localhost:5735'
const ANA = { id: 'cli-0', revisao: 1, nome: 'Ana Paula', telefone: '+5511999990000', email: '', ativo: true, orderCount: 0, ehCliente: false }
const enderecosDe = (n) => Array.from({ length: n }, (_, i) => ({ id: `end-${i}`, padrao: i === 0, logradouro: `Rua das Flores ${i}`, numero: `${100 + i}`, bairro: 'Pinheiros', cidade: 'São Paulo', estado: 'SP', cep: '05422010' }))
const NOMES = ['Lasanha Bolonhesa', 'Coxinha', 'Pudim', 'Lasanha Quatro Queijos', 'Empada', 'Brigadeiro', 'Lasanha de Frango', 'Esfiha', 'Torta de Limão', 'Risole', 'Mousse', 'Quibe']
const IDS = ['lasanha', 'coxinha', 'pudim', 'lasanha4', 'empada', 'brigadeiro', 'lasanhaf', 'esfiha', 'torta', 'risole', 'mousse', 'quibe']
const cardapio = { itens: IDS.map((id, i) => ({ id, nome: NOMES[i], categoria: ['Lasanhas', 'Salgados', 'Sobremesas'][i < 4 ? 0 : i < 8 ? 1 : 2], precoCentavos: 1800, estoqueAtual: 9, disponivel: true, linha: 'paraServir', fotoUrl: `/api/fotos/${id}.svg` })), porcoes: {} }
const amanha = new Date(Date.now() + 86400000).toLocaleDateString('en-CA', { timeZone: 'America/Sao_Paulo' })
const janela = { janelaId: 'jan-1', data: amanha, horaInicio: '10:00:00', horaFim: '12:00:00', label: 'Manhã', vagasRestantes: 3, capacidade: 3 }
const comanda = { linkId: 'k-1', nome: 'Mesa da Ana', podeEditar: true, expiraEm: new Date(Date.now() + 3600000).toISOString(), selecao: [{ cardapioItemId: 'lasanha', variacaoId: 'p600', qtd: 1, nome: 'Lasanha Bolonhesa', observacao: null, preco: 48 }] }
const PEDIDO = '11111111-2222-3333-4444-555555555555'
const browser = await chromium.launch({ headless: true })
const falhas = [], erros = [], tabela = []

async function cenario(largura, altura, { comandaAberta, aviso, enderecos }) {
  const nome = `${largura}x${altura} comanda=${comandaAberta} aviso=${aviso} enderecos=${enderecos}`
  const contexto = await browser.newContext({ viewport: { width: largura, height: altura }, locale: 'pt-BR', timezoneId: 'America/Sao_Paulo', reducedMotion: 'reduce', colorScheme: 'light' })
  await contexto.addInitScript(() => sessionStorage.setItem('easystok.sessao', JSON.stringify({ token: 'fixture-controlada', expiraEm: Date.now() + 3600000, empresa: { id: 'empresa', nome: 'Loja' }, usuario: { id: 'tatiana', nome: 'Atendente de teste' } })))
  const conversa = { id: 'conv-cli-0', contatoNome: ANA.nome, contatoIdExterno: ANA.telefone.slice(1), clienteId: ANA.id, vinculoRevisao: 1, canal: 'WhatsApp', situacao: 'Automatica', ultimaMensagemEm: new Date().toISOString(), naoLidas: 0, ultimaMensagemTexto: null, ...(aviso ? { pedidoEmAndamentoId: PEDIDO, pedidoStatus: 'aguardando_pagamento' } : {}) }
  let aberta = false
  await contexto.route('**/api/**', async (route) => {
    const req = route.request(), path = new URL(req.url()).pathname
    if (!path.startsWith('/api/')) return route.continue()
    if (path.startsWith('/api/fotos/')) return route.fulfill({ contentType: 'image/svg+xml', body: '<svg xmlns="http://www.w3.org/2000/svg" width="80" height="80"><rect width="80" height="80" fill="#c96"/></svg>' })
    const ok = (data, extra = {}) => route.fulfill({ json: { data, ...extra } })
    if (path.endsWith('/marcar-lida')) return ok(null)
    if (path.endsWith('/simulacao')) return ok({ frete: 8, total: 26, freteACombinar: false })
    if (req.method() === 'POST' && path === '/api/atendimento/conversas/do-cliente') { aberta = true; return ok(conversa) }
    if (req.method() !== 'GET') return route.fulfill({ status: 500, json: { error: { code: 'HTTP_500', message: 'Escrita fora desta prova' } } })
    if (path.endsWith('/comandas-cliente')) return ok(comandaAberta ? [comanda] : [])
    if (path === '/api/auth/me/modulos') return ok({ modulos: ['atendimento', 'cadastros'].map((id) => ({ id, liberado: true })), acoes: { verPedidos: true, atenderConversas: true } })
    if (path === '/api/clientes') return ok([ANA], { meta: { total: 1, totalCount: 1 } })
    if (path === '/api/clientes/buscar') return ok([ANA])
    if (path === '/api/pedidos') return ok([], { meta: { total: 0, totalCount: 0 } })
    if (path === '/api/clientes/cli-0') return ok({ cliente: ANA, enderecos: enderecosDe(enderecos), alteracoes: [] })
    if (path === '/api/atendimento/conversas') return ok(aberta ? [conversa] : [])
    if (path.endsWith('/mensagens')) return ok([])
    if (path.endsWith('/pedido')) return aviso ? ok({ pedidoId: PEDIDO, numeroComanda: '42', status: 'aguardando_pagamento', itens: [], total: 26, totalPago: 0, frete: 8 }) : ok(null)
    if (path.endsWith('/dossie')) return ok({ cliente: ANA, enderecos: enderecosDe(enderecos), totalPedidos: 0, notas: [], tags: [] })
    if (path === '/api/cadastros/metodos-pagamento') return ok([{ id: 'm1', codigo: 'debito', nome: 'Cartão de débito', ativo: true }])
    if (path === '/api/atendimento/configuracao') return ok({ slaRespostaMinutos: 5 })
    if (path === '/api/atendimento/agenda') return ok({ lojaDisponivel: true, dias: [] })
    if (path === '/api/atendimento/comanda/cardapio') return ok(cardapio)
    if (path === '/api/atendimento/comanda/janelas') return ok({ lojaDisponivel: true, janelas: [janela] })
    if (path === '/api/notificacoes/badge') return ok({ count: 0 })
    return ok([])
  })
  const page = await contexto.newPage()
  page.setDefaultTimeout(15000)
  page.on('pageerror', (e) => erros.push(e.message))
  const conferir = async (rotulo, fn) => { try { await fn() } catch (e) { falhas.push(`${nome} | ${rotulo}: ${e.message.split('\n').slice(0, 3).join(' ').slice(0, 260)}`) } }
  try {
    await page.goto(`${URL_CONSOLE}/#/m/cadastros/pedidos`, { timeout: 120000 })
    await page.getByRole('button', { name: /^(Novo|Continuar) pedido$/ }).first().click()
    await page.getByRole('combobox', { name: 'Buscar cliente' }).fill('ana')
    await page.getByRole('option', { name: /Ana Paula/ }).click()
    const pagina = page.getByRole('region', { name: 'Novo pedido de Ana Paula', exact: true })
    const menu = pagina.getByRole('region', { name: 'Cardápio do dia', exact: true })
    await menu.locator('li[data-prato]').first().waitFor()
    if (comandaAberta) await pagina.getByRole('button', { name: 'Descartar comanda' }).waitFor()
    await page.waitForTimeout(600)
    const medir = () => page.evaluate(() => {
      const area = document.querySelector('[data-area-do-pedido]')
      const h = (e) => Math.round(e?.getBoundingClientRect().height ?? -1)
      const cardapioEl = area.querySelector('[aria-label="Cardápio do dia"]')
      const centro = area.querySelector('[aria-label="Pedido"]').parentElement
      const resumo = area.querySelector('[aria-label="Resumo do pedido"]')
      return { cardapio: h(cardapioEl), centro: h(centro), resumo: h(resumo), lateral: document.documentElement.scrollWidth - window.innerWidth }
    })
    const m = await medir()
    tabela.push(`${nome} => cardápio ${m.cardapio}, centro ${m.centro}, resumo ${m.resumo}, lateral ${m.lateral}`)
    if (process.env.F10C_SAIDA && enderecos === 1 && (largura === 1912 || largura === 1440)) await page.screenshot({ path: `${process.env.F10C_SAIDA}/f10c-comanda-${largura}.png` })
    await conferir('altura útil das 3 colunas (>= 320)', async () => { for (const k of ['cardapio', 'centro', 'resumo']) assert.ok(m[k] >= 320, `${k} com ${m[k]} px`) })
    await conferir('sem rolagem lateral', async () => assert.ok(m.lateral <= 0, `${m.lateral} px`))
    await conferir('clicar um prato e tirar um Coxinha', async () => {
      await menu.getByRole('button', { name: /^Somar Coxinha/ }).first().click({ timeout: 4000 })
      await pagina.getByRole('button', { name: 'Tirar um Coxinha' }).click({ timeout: 4000 })
    })
    await conferir('último campo do centro alcançável e clicável', async () => {
      const r = await page.evaluate(() => {
        const centro = document.querySelector('[data-area-do-pedido] [aria-label="Pedido"]').parentElement
        const alvos = [...centro.querySelectorAll('input:not([type=hidden]):not(:disabled), textarea:not(:disabled), select:not(:disabled), button:not(:disabled)')].filter((e) => e.getClientRects().length > 0)
        const ultimo = alvos.at(-1)
        ultimo.scrollIntoView({ block: 'center' })
        const b = ultimo.getBoundingClientRect()
        const topo = document.elementFromPoint(b.left + b.width / 2, b.top + b.height / 2)
        const rodape = document.querySelector('section[aria-label^="Novo pedido"] > footer')?.getBoundingClientRect()
        return { tem: Boolean(ultimo), clicavel: Boolean(topo) && (ultimo.contains(topo) || topo.closest('label')?.contains(ultimo) === true), bottom: Math.round(b.bottom), rodapeTop: Math.round(rodape?.top ?? 99999) }
      })
      assert.ok(r.tem, 'o centro não tem campo')
      assert.ok(r.clicavel, `coberto por outro elemento: ${JSON.stringify(r)}`)
      assert.ok(r.bottom <= r.rodapeTop + 1, `atrás do rodapé: ${JSON.stringify(r)}`)
    })
    await conferir('Registrar visível', async () => {
      const r = await page.evaluate(() => { const b = document.querySelector('[data-area-do-pedido] button[class*="registrar"]').getBoundingClientRect(); return { top: b.top, bottom: b.bottom, h: b.height, vh: window.innerHeight } })
      assert.ok(r.h > 0 && r.top >= 0 && r.bottom <= r.vh + 1, JSON.stringify(r))
    })
  } catch (e) { falhas.push(`${nome} | ${e.message.split('\n').slice(0, 3).join(' ').slice(0, 260)}`) }
  await contexto.close()
}

for (const [l, a] of [[1912, 914], [1440, 900], [1440, 720], [1280, 640]]) {
  for (const enderecos of [1, 4]) await cenario(l, a, { comandaAberta: true, aviso: true, enderecos })
}
await browser.close()
console.log(tabela.join('\n'))
if (erros.length) falhas.push(`erros de página: ${erros.slice(0, 3).join(' | ')}`)
if (falhas.length) { console.error(`${falhas.length} falha(s):\n${falhas.join('\n')}`); process.exit(1) }
console.log('f10c-alturas ok')
