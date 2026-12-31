// Telas do Console com a API simulada e dado de exemplo, para as provas de navegador (#3637, #4129).
// Cada item faz o gesto da pessoa e confere o que ela lê e o que vai para o EasyStok. Um item que falha não esconde os outros.
// Roda também contra a produção, porque nada sai do navegador: CONSOLE_URL=https://… node ferramentas/<prova>.mjs
// EVIDENCIAS_UX=<pasta> guarda uma foto por item. SO=<trecho do nome> roda só os itens que casam.
import assert from 'node:assert/strict'
import { createRequire } from 'node:module'
import { mkdirSync } from 'node:fs'
import { join } from 'node:path'

const { chromium } = createRequire(import.meta.url)(process.env.PLAYWRIGHT_MODULE ?? 'playwright')
const BASE = process.env.CONSOLE_URL ?? process.env.CONSOLE_TEST_URL ?? 'http://localhost:5735'
const ORIGEM = new URL(BASE).origin
const FOTOS = process.env.EVIDENCIAS_UX ?? null
if (FOTOS) mkdirSync(FOTOS, { recursive: true })

const MODULOS = ['cadastros', 'cardapio', 'producao', 'atendimento', 'cozinha', 'financeiro', 'campanhas', 'configuracoes', 'entregas']
export const GERENCIA = {
  editarCardapio: true, editarProducao: true, ajustarEntrega: true, editarAtendimento: true, controlarLoja: true, gerenciarCaixa: true,
  visualizarContasPagar: true, visualizarContasReceber: true, verPedidos: true, verCadastrosProdutos: true, verCadastrosFinanceiros: true,
}
const VAZIO = { totalCount: 0, total: 0, page: 1, limit: 100 }
export const C = '/api/atendimento/comanda/cardapio'
export const P = '/api/atendimento/producao'

const navegador = await chromium.launch({ headless: true })

// `rotas`: 'GET /api/x' → dado, ou função (pedido) que devolve { status, json }. Leitura que não está aqui volta lista vazia;
// gravação que não está aqui não sai do navegador e derruba o item.
async function abrir(hash, { acoes = GERENCIA, rotas = {}, agora = null, largura = 1366, altura = 820 } = {}) {
  const contexto = await navegador.newContext({
    viewport: { width: largura, height: altura }, locale: 'pt-BR', timezoneId: 'America/Sao_Paulo', reducedMotion: 'reduce', serviceWorkers: 'block',
  })
  if (agora) await contexto.clock.setFixedTime(agora)
  await contexto.addInitScript(() => {
    sessionStorage.setItem('easystok.sessao', JSON.stringify({
      token: 'prova-controlada', expiraEm: Date.now() + 7 * 86400000, persistente: false,
      empresa: { id: 'empresa-exemplo', nome: 'Loja de exemplo' }, usuario: { id: 'pessoa-exemplo', nome: 'Pessoa de teste' },
    }))
  })
  const pedidos = []
  const quebras = []
  await contexto.route((url) => url.origin !== ORIGEM, (rota) => rota.abort())
  await contexto.route('**/api/**', async (rota) => {
    const pedido = rota.request()
    const url = new URL(pedido.url())
    if (!url.pathname.startsWith('/api/')) return rota.continue()
    const chamada = { metodo: pedido.method(), caminho: url.pathname, busca: url.searchParams, corpo: pedido.postDataJSON?.() ?? null }
    pedidos.push(chamada)
    const ok = (data, meta = VAZIO) => rota.fulfill({ json: { data, meta } })
    const resposta = rotas[`${chamada.metodo} ${chamada.caminho}`]
    if (typeof resposta === 'function') {
      const { status = 200, json } = await resposta(chamada)
      return rota.fulfill({ status, json })
    }
    if (resposta !== undefined) return ok(resposta, { ...VAZIO, total: resposta?.length ?? 0, totalCount: resposta?.length ?? 0 })
    if (chamada.caminho === '/api/auth/me/modulos') return ok({ modulos: MODULOS.map((id) => ({ id, liberado: true })), acoes })
    if (chamada.caminho === '/api/notificacoes/badge') return ok({ count: 0 })
    if (chamada.caminho === '/api/atendimento/agenda') return ok({ lojaDisponivel: true, dias: [] })
    if (chamada.caminho === '/api/mobile/devices') return rota.fulfill({ json: [] })
    if (chamada.caminho.endsWith('/eventos')) return rota.abort()
    if (chamada.metodo !== 'GET') {
      quebras.push(`gravação não simulada: ${chamada.metodo} ${chamada.caminho}`)
      return rota.abort()
    }
    return ok([])
  })
  const pagina = await contexto.newPage()
  pagina.setDefaultTimeout(15000)
  pagina.on('pageerror', (erro) => quebras.push(erro.message))
  await pagina.goto(`${BASE}/${hash}`, { waitUntil: 'domcontentloaded', timeout: 60000 })
  return { contexto, pagina, pedidos, quebras }
}
export const recusa = (status, message) => () => ({ status, json: { error: { code: 'RECUSADO', message } } })
export const gravacoes = (pedidos) => pedidos.filter((p) => p.metodo !== 'GET')
export const texto = async (local) => (await local.innerText()).replace(/\s+/g, ' ').trim()
export const temFoco = (local) => local.evaluate((no) => no === document.activeElement)

const itens = []
export const item = (nome, corpo) => itens.push({ nome, corpo })

export async function rodar() {
  const escolhidos = itens.filter(({ nome }) => !process.env.SO || nome.includes(process.env.SO))
  const falhas = []
  const fila = [...escolhidos.entries()]
  await Promise.all(Array.from({ length: 3 }, async () => {
    for (let v; (v = fila.shift());) {
      const [i, { nome, corpo }] = v
      const abertas = []
      const abrirNoItem = async (...args) => { const tela = await abrir(...args); abertas.push(tela); return tela }
      const foto = (pagina) => (FOTOS ? pagina.screenshot({ path: join(FOTOS, `${String(i + 1).padStart(2, '0')}-${nome.replace(/[^\p{L}\d]+/gu, '-').slice(0, 60)}.png`) }) : null)
      try {
        await corpo({ abrir: abrirNoItem, foto })
        const quebras = abertas.flatMap((t) => t.quebras)
        assert.deepEqual(quebras, [], 'a tela não pode quebrar')
        console.log(`ok     ${nome}`)
      } catch (erro) {
        falhas.push(nome)
        console.log(`FALHA  ${nome}\n         ${erro.message.split('\n').slice(0, 6).join('\n         ')}`)
        if (FOTOS && abertas.length) await abertas.at(-1).pagina.screenshot({ path: join(FOTOS, `FALHA-${String(i + 1).padStart(2, '0')}.png`) }).catch(() => {})
      } finally { await Promise.all(abertas.map((t) => t.contexto.close())) }
    }
  }))
  await navegador.close()
  console.log(`\n${escolhidos.length - falhas.length} de ${escolhidos.length} itens certos.`)
  process.exitCode = falhas.length > 0 ? 1 : 0
}
