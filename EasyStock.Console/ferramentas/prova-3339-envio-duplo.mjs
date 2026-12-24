// #3339 (R1D-09): duplo clique em Enviar manda uma mensagem e não pede o microfone.
// a 2 cliques seguidos no Enviar (dblclick) com texto no campo: 1 balão no fio;
// b nenhum pedido de microfone (getUserMedia) em nenhum dos cliques;
// c o mesmo quando o envio segura a tela por 800 ms entre os dois cliques (#3456, runner lento no CI).
// Antes: o botão virava "Gravar áudio" no mesmo lugar. Desde a #4070 o Enviar fica e desliga; o microfone é outro botão.
// Demonstração local em 1440x900, tema claro. PLAYWRIGHT_MODULE aponta para o runtime externo; sem ele usa o do node_modules.
import assert from 'node:assert/strict'
import { createRequire } from 'node:module'
import { resolve } from 'node:path'

const { chromium } = createRequire(import.meta.url)(process.env.PLAYWRIGHT_MODULE ?? 'playwright')
const pastaConsole = resolve(import.meta.dirname, '..')
let servidor = null
if (!process.env.CONSOLE_DEMO_URL) {
  delete process.env.VITE_FONTE_DADOS
  const { createServer } = await import('vite')
  servidor = await createServer({ root: pastaConsole, logLevel: 'silent', server: { host: '127.0.0.1', port: 0, strictPort: false } })
  await servidor.listen()
}
const origem = process.env.CONSOLE_DEMO_URL ?? servidor.resolvedUrls.local[0].replace(/\/$/, '')

const falhas = []
let passou = 0
const confere = async (descricao, fn) => {
  try { await fn(); passou += 1; console.log('ok ' + descricao) } catch (erro) {
    falhas.push(descricao); console.log(`FALHA ${descricao}\n ${String(erro.message).split('\n').slice(0, 4).join(' ')}`)
  }
}

const navegador = await chromium.launch({ headless: true })
const TEXTO = 'Teste dbl 3339'

// Abre a conversa da demonstração com o motivo pedido (sem responsável), assume e digita o texto.
async function abrirComTexto(motivo) {
  const contexto = await navegador.newContext({ viewport: { width: 1440, height: 900 }, colorScheme: 'light', reducedMotion: 'reduce' })
  // Conta os pedidos de microfone sem abrir microfone nenhum: a prova só precisa saber se o gesto chegou até ali.
  await contexto.addInitScript(() => {
    window.__pedidosDeMicrofone = 0
    if (navigator.mediaDevices) {
      navigator.mediaDevices.getUserMedia = () => {
        window.__pedidosDeMicrofone += 1
        return Promise.reject(new DOMException('prova sem microfone', 'NotAllowedError'))
      }
    }
  })
  const pagina = await contexto.newPage()
  await pagina.goto(`${origem}/#/m/atendimento/balcao`, { waitUntil: 'networkidle', timeout: 120_000 })
  await pagina.waitForSelector('[class*=contextoLinha]', { timeout: 30_000 })
  // #3436: a restrição sobe na fila e a 3ª posição mudou; a prova abre a mesma conversa de antes pelo motivo.
  // #4068: o cartão novo nem sempre escreve o motivo; o nome acessível dele segue dizendo.
  await pagina.getByRole('button', { name: new RegExp(motivo) }).first().click()
  await pagina.getByRole('button', { name: 'Assumir', exact: true }).click()
  await pagina.waitForTimeout(400)
  const campo = pagina.getByRole('textbox', { name: 'Mensagem para o cliente' })
  await campo.click()
  await campo.fill(TEXTO)
  return { contexto, pagina }
}

// --- a, b e c. duplo clique em Enviar -------------------------------------------------------------------------------------
// #3456: a trava contava o tempo no handler; passados 600 ms de render, o 2º clique pedia o microfone.
const RENDER_LENTO_MS = 800
async function duploClique(motivo, segurarMs) {
  const { contexto, pagina } = await abrirComTexto(motivo)
  // O ouvinte da janela roda depois do handler do React: segura a thread como o render lento do envio.
  await pagina.evaluate((ms) => {
    window.__cliques = []
    window.__toques = []
    // #4070: o Enviar fica no lugar e desliga; botão desligado não gera `click`, então o 2º gesto se mede no `pointerdown`.
    window.addEventListener('pointerdown', (e) => {
      window.__toques.push({ em: Date.now(), alvo: e.target.closest('button')?.getAttribute('aria-label') ?? null })
    }, true)
    window.addEventListener('click', () => {
      window.__cliques.push(Date.now())
      if (window.__cliques.length === 1) { const fim = Date.now() + ms; while (Date.now() < fim); }
    })
  }, segurarMs)
  await pagina.getByRole('button', { name: 'Enviar mensagem', exact: true }).dblclick()
  await pagina.waitForTimeout(600)
  const baloes = await pagina.getByText(TEXTO, { exact: true }).count()
  const { pedidos, cliques, toques } = await pagina.evaluate(() => ({ pedidos: window.__pedidosDeMicrofone, cliques: window.__cliques, toques: window.__toques }))
  await contexto.close()
  return { baloes, pedidos, cliques, toques }
}

for (const motivo of ['Problema no pedido', 'Esperando você']) {
  const rapido = await duploClique(motivo, 0)
  await confere(`a. dois cliques seguidos em Enviar mandam 1 mensagem (${motivo})`, () => {
    assert.equal(rapido.baloes, 1, `o fio tem ${rapido.baloes} balão(ões) com o texto`)
  })
  await confere(`b. o duplo clique em Enviar não pede o microfone (${motivo})`, () => {
    assert.equal(rapido.pedidos, 0, `o microfone foi pedido ${rapido.pedidos} vez(es)`)
  })
  const lento = await duploClique(motivo, RENDER_LENTO_MS)
  await confere(`c. com o envio segurando a tela, o duplo clique não pede o microfone (${motivo})`, () => {
    assert.equal(lento.toques.length, 2, `chegaram ${lento.toques.length} toque(s)`)
    assert.equal(lento.toques[1].alvo, 'Enviar mensagem', `o 2º toque caiu em "${lento.toques[1].alvo}"`)
    const intervalo = lento.toques[1].em - lento.cliques[0]
    assert.ok(intervalo >= RENDER_LENTO_MS, `o 2º clique chegou em ${intervalo} ms e não testa o render lento`)
    assert.equal(lento.baloes, 1, `o fio tem ${lento.baloes} balão(ões) com o texto`)
    assert.equal(lento.pedidos, 0, `o microfone foi pedido ${lento.pedidos} vez(es), 2º clique ${intervalo} ms depois`)
  })
}

await navegador.close()
await servidor?.close()
console.log(`\n${passou} ok, ${falhas.length} falha(s)`)
if (falhas.length) { console.log(falhas.map((f) => ' - ' + f).join('\n')); process.exit(1) }
