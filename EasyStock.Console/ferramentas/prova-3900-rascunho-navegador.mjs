// Prova de navegador da #3900: o cartão "Rascunho da Baba" acima do campo, no console real (Vite sobe e morre aqui),
// HTTP controlado por page.route. Confere em 390 px e 1280 px: cartão com texto e tempo, Enviar (POST com o texto e o
// cartão some), Editar (texto no campo, Desfazer devolve o anterior), Descartar (Desfazer não chama o DELETE; sem Desfazer chama),
// e a outra conversa sem cartão. Salva capturas em EVIDENCIAS_UX (padrão: .build/3900).
import { createRequire, registerHooks } from 'node:module'
import { mkdirSync } from 'node:fs'
import assert from 'node:assert/strict'
import { join, resolve } from 'node:path'
import { abrirFilaInteira } from './apoio-fila.mjs'
const require = createRequire(import.meta.url)
registerHooks({ resolve(spec, contexto, proximo) {
  if (spec.startsWith('.') && !/\.[a-z]+$/i.test(spec)) {
    try { return proximo(spec + '.js', contexto) } catch { /* resolução normal */ }
  }
  return proximo(spec, contexto)
} })
process.env.VITE_FONTE_DADOS = 'api'
const { MODULOS } = await import('../src/dominio/modulos.js')
const { createServer } = await import('vite')
const { chromium } = require('playwright')
const pasta = resolve(process.env.EVIDENCIAS_UX ?? resolve(import.meta.dirname, '../../.build/3900'))
mkdirSync(pasta, { recursive: true })

const empresa = '11111111-1111-4111-8111-111111111111', usuario = '22222222-2222-4222-8222-222222222222'
const ha = (min) => new Date(Date.now() - min * 60000).toISOString()
const TEXTO = 'Oi! A lasanha de hoje sai às 18h. Quer que eu reserve uma porção para você?'
const conversas = [
  { id: 'c1', contatoNome: 'Maria', contatoIdExterno: '5511987650000', canal: 'WhatsApp' },
  { id: 'c2', contatoNome: 'Joana', contatoIdExterno: '5511987650001', canal: 'WhatsApp' },
].map((c, i) => ({ ...c, situacao: 'Assumida', assumidaPorUsuarioId: usuario, assumidaPorNome: 'Dona de teste', ultimaMensagemEm: ha(2 + i), naoLidas: 0 }))
const mensagens = Object.fromEntries(conversas.map((c) => [c.id, [
  { id: `${c.id}-m1`, direcao: 'Entrada', autor: 'Cliente', status: 'Recebida', tipoConteudo: 'Texto', texto: 'Oi, a lasanha sai hoje?', enviadaEm: ha(6), externoId: `x-${c.id}` },
]]))
const rascunhos = { c1: { texto: TEXTO, em: ha(5), persona: 'Baba' }, c2: { texto: null, em: null, persona: 'Baba' } }

const servidor = await createServer({ root: resolve(import.meta.dirname, '..'), logLevel: 'error', server: { host: '127.0.0.1', port: 5793, strictPort: false } })
await servidor.listen()
const origem = servidor.resolvedUrls.local[0].replace(/\/$/, '')
const browser = await chromium.launch({ headless: true })
const erros = []
try {
  for (const [largura, altura] of [[1280, 800], [390, 844]]) {
    const context = await browser.newContext({ viewport: { width: largura, height: altura }, reducedMotion: 'reduce' })
    await context.addInitScript(({ empresa, usuario }) => {
      sessionStorage.setItem('easystok.sessao', JSON.stringify({ token: 'prova-3900', expiraEm: Date.now() + 3600000,
        empresa: { id: empresa, nome: 'Casa da Baba' }, usuario: { id: usuario, nome: 'Dona de teste' } }))
    }, { empresa, usuario })
    const chamadas = []
    await context.route('**/api/**', async (route) => {
      const req = route.request(), path = new URL(req.url()).pathname, metodo = req.method()
      if (!path.startsWith('/api/')) return route.continue()
      chamadas.push({ path, metodo, corpo: req.postData() })
      const ok = (data) => route.fulfill({ json: { data } })
      if (path === '/api/auth/me/modulos') return ok({ modulos: MODULOS.map(({ id }) => ({ id, liberado: true })), acoes: { editarAtendimento: true } })
      if (path === '/api/atendimento/conversas') return ok(conversas)
      if (path === '/api/atendimento/atendentes') return ok([{ id: usuario, nome: 'Dona de teste' }])
      const rasc = /^\/api\/atendimento\/conversas\/([^/]+)\/rascunho-assistente$/.exec(path)
      if (rasc) return metodo === 'DELETE' ? route.fulfill({ status: 204 }) : ok(rascunhos[rasc[1]])
      const lista = /^\/api\/atendimento\/conversas\/([^/]+)\/mensagens$/.exec(path)
      if (lista && metodo === 'GET') return ok(mensagens[lista[1]])
      if (lista && metodo === 'POST') {
        const m = { id: `n-${chamadas.length}`, direcao: 'Saida', autor: 'Dona', status: 'Enviada', tipoConteudo: 'Texto', texto: JSON.parse(req.postData()).texto, enviadaEm: new Date().toISOString(), enviadaPorUsuarioId: usuario }
        return ok(m)
      }
      if (path.endsWith('/dossie')) return ok({ cliente: null, enderecos: [], totalPedidos: 0, notas: [], tags: [] })
      if (path.endsWith('/pedido')) return ok(null)
      if (path === '/api/atendimento/configuracao') return ok({ slaRespostaMinutos: 5 })
      return ok([])
    })
    const page = await context.newPage()
    page.setDefaultTimeout(60000)
    page.on('pageerror', (e) => erros.push(e.message))
    const foto = async (nome) => { await page.evaluate(() => document.fonts.ready); await page.screenshot({ path: join(pasta, `${nome}-${largura}.png`) }) }
    const cartao = () => page.locator('[data-rascunho-assistente]')
    const campo = () => page.locator('textarea:visible').first()
    const abrir = async (nome) => {
      const voltar = page.getByRole('button', { name: 'Voltar para as conversas' })
      if (await voltar.isVisible()) await voltar.click()
      await abrirFilaInteira(page)
      await page.getByText(nome, { exact: true }).first().click(); await campo().waitFor()
    }
    const vezes = (metodo, fim) => chamadas.filter((c) => c.metodo === metodo && c.path.endsWith(fim)).length

    await page.goto(`${origem}/#/m/atendimento/balcao`)
    await page.waitForTimeout(3000)
    if (process.env.DEPURAR) { console.log(page.url(), (await page.locator('body').innerText()).slice(0, 600)); await foto('depuracao') }
    await abrir('Maria')
    await cartao().waitFor()
    assert.match(await cartao().innerText(), /Rascunho da Baba/)
    assert.ok((await cartao().innerText()).includes(TEXTO), 'texto inteiro')
    assert.match(await cartao().innerText(), /há 5 min/)
    await foto('cartao')
    const alvo = await cartao().getByRole('button', { name: 'Enviar rascunho' }).boundingBox()
    assert.ok(alvo.height >= 36, `área de toque ${alvo.height}`)
    assert.equal(await page.evaluate(() => document.documentElement.scrollWidth > document.documentElement.clientWidth), false, 'sem rolagem horizontal')

    // Editar com texto já digitado: troca, avisa, Desfazer devolve texto e cartão.
    await campo().fill('Bom dia, tudo bem?')
    await cartao().getByRole('button', { name: 'Editar no campo' }).click()
    assert.equal(await campo().inputValue(), TEXTO)
    assert.equal(await cartao().count(), 0, 'cartão some com o texto no campo')
    await page.getByRole('button', { name: 'Desfazer' }).click()
    assert.equal(await campo().inputValue(), 'Bom dia, tudo bem?')
    await cartao().waitFor()
    await campo().fill('')

    // Descartar com Desfazer: sem DELETE; o cartão volta.
    await cartao().getByRole('button', { name: 'Descartar rascunho' }).click()
    assert.equal(await cartao().count(), 0)
    await foto('descartado-com-desfazer')
    await page.getByRole('button', { name: 'Desfazer' }).click()
    await cartao().waitFor()
    await page.waitForTimeout(500)
    assert.equal(vezes('DELETE', '/rascunho-assistente'), 0, 'Desfazer não chama o DELETE')

    // Outra conversa: sem cartão, e o da primeira não vaza.
    await abrir('Joana')
    await page.waitForTimeout(400)
    assert.equal(await cartao().count(), 0, 'c2 sem cartão')
    await abrir('Maria')
    await cartao().waitFor()

    // Enviar: POST com o texto do rascunho e o cartão some.
    await cartao().getByRole('button', { name: 'Enviar rascunho' }).click()
    await page.waitForFunction(() => !document.querySelector('[data-rascunho-assistente]'))
    await page.waitForTimeout(400)
    const posts = chamadas.filter((c) => c.metodo === 'POST' && c.path.endsWith('/c1/mensagens'))
    assert.equal(posts.length, 1)
    assert.equal(JSON.parse(posts[0].corpo).texto, TEXTO)
    assert.equal(await cartao().count(), 0)
    await foto('depois-de-enviar')

    // #4163: a "/" que a nota recolheu é busca, não texto dela: Editar põe o rascunho no campo sem avisar de troca.
    // Só no computador: no celular a nota cobre o campo e o cartão.
    if (largura === 1280) {
      rascunhos.c2 = { ...rascunhos.c2, texto: TEXTO, em: ha(1) }
      await abrir('Joana')
      await cartao().waitFor()
      await campo().fill('/pix')
      await page.getByRole('button', { name: 'Nota interna' }).click()
      assert.equal(await campo().inputValue(), '/pix')
      await cartao().getByRole('button', { name: 'Editar no campo' }).click()
      assert.equal(await campo().inputValue(), TEXTO)
      assert.equal(await page.getByText('O texto que você digitou foi trocado pelo rascunho').count(), 0, 'a busca contou como texto digitado')
      rascunhos.c2 = { ...rascunhos.c2, texto: null, em: null }
    }
    await context.close()
  }
  assert.deepEqual(erros, [])
  console.log('prova-3900-rascunho-navegador: ok (390 e 1280 px) em ' + pasta)
} finally {
  await browser.close()
  await servidor.close()
}
