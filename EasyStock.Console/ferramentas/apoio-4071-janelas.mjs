// #4071: o que as duas provas das janelas dividem (uma só estourava o teto de 180 s do runner).
import assert from 'node:assert/strict'
import { mkdirSync } from 'node:fs'
import { createRequire } from 'node:module'
import { join, resolve } from 'node:path'
const { chromium } = createRequire(import.meta.url)(process.env.PLAYWRIGHT_MODULE ?? 'playwright')
const origem = process.env.CONSOLE_URL ?? 'http://127.0.0.1:5824'
export const pasta = resolve(process.env.EVIDENCIAS_4071 ?? join(import.meta.dirname, '../.build/4071'))
mkdirSync(pasta, { recursive: true })
const empresa = '11111111-1111-4111-8111-111111111111', usuario = '22222222-2222-4222-8222-222222222222'
const quando = new Date(Date.now() - 3600000).toISOString()
const conversa = { id: 'v59', canal: 'ChatSite', contatoNome: null, contatoIdExterno: 'visitante-59', clienteId: null, temPedido: null, numeroComanda: 59, situacao: 'Aberta',
  naoLidas: 0, slaRespostaMinutos: 5, dentroDaJanela: true, origem: null, aguardaResposta: true, ultimaMensagemEm: quando, ultimaMensagemEntradaEm: quando, iniciadaEm: quando, ultimaMensagemTexto: 'Oi' }

const browser = await chromium.launch({ headless: true })
const falhas = [], erros = []
// Com `informado` (o formulário do chat do site) a janela fica por conta da prova: há dois caminhos, o cartão e o botão.
export async function abrir(largura = 1596, { informado = null } = {}) {
  const contexto = await browser.newContext({ viewport: { width: largura, height: largura < 600 ? 844 : 760 }, locale: 'pt-BR', reducedMotion: 'reduce' })
  await contexto.addInitScript(({ empresa, usuario }) => sessionStorage.setItem('easystok.sessao', JSON.stringify({ token: 'x', expiraEm: Date.now() + 3600000,
    empresa: { id: empresa, nome: 'Loja de teste' }, usuario: { id: usuario, nome: 'Dona de teste' } })), { empresa, usuario })
  await contexto.route('**/api/**', async (route) => {
    const path = new URL(route.request().url()).pathname
    if (!path.startsWith('/api/')) return route.continue()
    const ok = (data) => route.fulfill({ json: { data } })
    if (path === '/api/auth/me/modulos') return ok({ modulos: [{ id: 'atendimento', liberado: true }], acoes: { editarAtendimento: true } })
    if (path === '/api/atendimento/conversas') return ok([conversa])
    if (path.endsWith('/mensagens')) return ok([{ id: 'm', direcao: 'Entrada', autor: 'Cliente', texto: 'Oi', enviadaEm: quando, tipoConteudo: 'Texto', status: 'Entregue' }])
    if (path.endsWith('/dossie')) return ok(informado && { cliente: { id: null, nome: informado.nome, telefone: null }, enderecos: [], totalPedidos: 0, contatoInformado: informado })
    if (path.endsWith('/pedido')) return ok(null)
    if (path === '/api/atendimento/expediente') return ok({ horarios: [], controleManual: 'ForcarAberta', mensagemLojaFechada: '' })
    if (path === '/api/atendimento/configuracao') return ok({ slaRespostaMinutos: 5 })
    if (path === '/api/atendimento/agenda') return ok({ lojaDisponivel: true, dias: [] })
    return ok(route.request().method() === 'GET' ? [] : {})
  })
  const p = await contexto.newPage()
  p.setDefaultTimeout(8000)
  p.on('pageerror', (e) => erros.push(e.message))
  await p.goto(`${origem}/#/m/atendimento/balcao`, { timeout: 60000 })
  await p.locator('button[data-conversa-id="v59"]').first().click({ timeout: 40000 })
  if (largura < 700) await p.locator('[role="tab"], button, a').filter({ hasText: /^Cliente$/ }).filter({ visible: true }).first().click()
  if (informado) return p
  await p.getByRole('button', { name: 'Cadastrar cliente' }).filter({ visible: true }).first().click()
  await p.locator('dialog[open]').waitFor()
  return p
}
export async function conferir(nome, rodar) {
  try { await rodar(); console.log('ok', nome) } catch (e) { falhas.push(nome); console.log('FALHA', nome, e.message.split('\n').slice(0, 4).join(' | ')) }
}
export const janela = (p) => p.locator('dialog[open]')
export const pergunta = (p) => janela(p).getByText('Sair sem salvar?', { exact: true })
export const sumiu = (p) => janela(p).waitFor({ state: 'detached', timeout: 4000 })
export const gestos = {
  Esc: (p) => p.keyboard.press('Escape'),
  X: (p) => janela(p).getByRole('button', { name: 'Fechar janela' }).click(),
  Cancelar: (p) => janela(p).getByRole('button', { name: 'Cancelar', exact: true }).click(),
  'clique fora': (p) => p.mouse.click(8, 8),
}

export async function encerrar() {
  await browser.close()
  assert.deepEqual(erros, [], 'sem erro na página')
  if (falhas.length) process.exit(1)
}
