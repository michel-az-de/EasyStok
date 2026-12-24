// #4069: abrir o sino marca como visto; o número conta só o que chegou depois.
import assert from 'node:assert/strict'
import { chaveDoVisto, contadorDeNovos, maisNovoEntre, novosDesde } from '../src/dominio/vistoDosAvisos.js'

const aviso = (id, createdAt) => ({ id, createdAt })
const antigos = [aviso('a', '2026-12-20T10:00:00Z'), aviso('b', '2026-12-21T10:00:00Z')]

// Primeira vez: sem registro, nada é novo, e o ponto de partida é o aviso mais novo.
assert.deepEqual(novosDesde(antigos, null), [])
const visto = maisNovoEntre(antigos)
assert.equal(visto, '2026-12-21T10:00:00Z')
assert.deepEqual(novosDesde(antigos, visto), [])

// Só o criado depois da última abertura conta.
const comNovo = [aviso('c', '2026-12-22T09:00:00Z'), ...antigos]
assert.deepEqual(novosDesde(comNovo, visto).map((a) => a.id), ['c'])
assert.deepEqual(novosDesde(comNovo, maisNovoEntre(comNovo, visto)), [])
// Lido o mais novo, o ponto de partida não volta atrás.
assert.equal(maisNovoEntre(antigos, '2026-12-22T09:00:00Z'), '2026-12-22T09:00:00Z')
// Casa sem aviso na primeira vez: o que vier depois é novo.
assert.equal(novosDesde(antigos, maisNovoEntre([])).length, 2)

assert.equal(contadorDeNovos(9), '9')
assert.equal(contadorDeNovos(10), '9+')

// Troca de usuário ou de empresa: cada um tem o seu registro.
const sessao = (u, e) => ({ usuario: { id: u }, empresa: { id: e } })
assert.notEqual(chaveDoVisto(sessao('u1', 'e1')), chaveDoVisto(sessao('u2', 'e1')))
assert.notEqual(chaveDoVisto(sessao('u1', 'e1')), chaveDoVisto(sessao('u1', 'e2')))
assert.equal(chaveDoVisto(null), null)
console.log('ok #4069: sino conta só o que chegou depois da última abertura')

// --- Navegador: abrir zera, aviso novo acende de novo, recarregar não ressuscita ------------------------------
if (!process.env.CONSOLE_URL) {
  console.log('--  prova de navegador pulada: defina CONSOLE_URL (o rodar-provas.mjs sobe o Vite) e PLAYWRIGHT_MODULE')
  process.exit(0)
}
const { createRequire } = await import('node:module')
const { chromium } = createRequire(import.meta.url)(process.env.PLAYWRIGHT_MODULE ?? 'playwright')
const origem = process.env.CONSOLE_URL
const novo = (id, createdAt) => ({ id, titulo: `Aviso ${id}`, mensagem: 'Texto', severidade: 'Media', tipo: 'Sistema', lida: false, createdAt })
const naoLidas = [novo('a', '2026-12-20T10:00:00Z')]
const browser = await chromium.launch({ headless: true })
try {
  const context = await browser.newContext({ viewport: { width: 1440, height: 900 }, reducedMotion: 'reduce' })
  await context.grantPermissions(['local-network-access'], { origin: origem }).catch(() => {})
  await context.addInitScript(() => sessionStorage.setItem('easystok.sessao', JSON.stringify({ token: 'teste-ui-controlado', expiraEm: Date.now() + 3600000, empresa: { id: 'e1', nome: 'Empresa de teste' }, usuario: { id: 'u1', nome: 'Dona de teste' } })))
  await context.route('**/api/**', (route) => {
    const caminho = new URL(route.request().url()).pathname
    if (!caminho.startsWith('/api/')) return route.continue()
    assert.equal(route.request().method() === 'POST' && caminho.includes('marcar-todas'), false, 'abrir o sino não marca tudo no servidor')
    const data = caminho === '/api/auth/me/modulos' ? { modulos: ['atendimento'].map((id) => ({ id, liberado: true })), acoes: {} }
      : caminho === '/api/notificacoes/badge' ? { count: 639 }
        : caminho === '/api/notificacoes/recentes' ? naoLidas : []
    return route.fulfill({ json: { data, meta: {} } })
  })
  const pagina = await context.newPage()
  const sino = pagina.getByRole('button', { name: /^Avisos/ })
  const numero = sino.locator('[data-contador-sino]')
  await pagina.goto(origem + '/#/')
  await sino.waitFor()
  await pagina.waitForFunction(() => Object.keys(localStorage).some((k) => k.startsWith('easystok.avisos-vistos')))
  assert.equal(await numero.count(), 0, 'primeira vez: o que já existe conta como visto')

  naoLidas.unshift(novo('b', '2026-12-22T10:00:00Z'), novo('c', '2026-12-22T11:00:00Z'))
  await pagina.reload()
  await numero.waitFor()
  assert.equal(await sino.getAttribute('aria-label'), 'Avisos, 2 novos')
  assert.equal(await numero.innerText(), '2')

  await sino.click()
  await pagina.locator('[data-painel-avisos] [data-novo]').first().waitFor()
  assert.equal(await pagina.locator('[data-painel-avisos] [data-novo]').count(), 2, 'só os novos levam ponto')
  assert.equal(await numero.count(), 0, 'abrir zera')
  const painel = pagina.locator('[data-painel-avisos]')
  assert.equal(await painel.getByRole('tab', { name: 'Novos, 2', exact: true }).getAttribute('aria-selected'), 'true')
  assert.equal(await painel.locator('[data-aviso]').count(), 2, 'Novos mostra só o que chegou depois da última abertura')
  assert.doesNotMatch(await painel.innerText(), /Não lidas|99\+/)
  await painel.getByRole('tab', { name: 'Todos', exact: true }).waitFor()
  await pagina.keyboard.press('Escape')
  await sino.click()
  await painel.getByText('Nada novo.', { exact: true }).waitFor()
  assert.equal(await painel.locator('[data-aviso]').count(), 0, 'o já visto não aparece de novo em Novos')
  await pagina.keyboard.press('Escape')
  await pagina.reload()
  await sino.waitFor()
  await pagina.waitForTimeout(800)
  assert.equal(await numero.count(), 0, 'recarregar não ressuscita')

  naoLidas.unshift(novo('d', '2026-12-23T09:00:00Z'))
  await pagina.reload()
  await numero.waitFor()
  assert.equal(await sino.getAttribute('aria-label'), 'Avisos, 1 novo', 'aviso novo acende de novo')
  console.log('ok navegador #4069: abrir zera, aviso novo acende, recarregar não ressuscita')
} finally {
  await browser.close()
}
