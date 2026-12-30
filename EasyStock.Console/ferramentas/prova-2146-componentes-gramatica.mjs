/* eslint-disable no-console */
// Prova da #2146 (Onda 1 do plano de UX do Balcão, #2130, seções 3.3 e 3.4): Tooltip, BotaoIcone,
// Aviso e Selo, com a primeira adoção no Composer.
//
//   1  fonte: os componentes reaproveitam o que existe (Botao, Pilula, Icone), o CSS deles não tem
//      duração nem curva literal (só os tokens --dur-* e --ease-*), e o Composer não tem mais
//      `title` nativo em controle nem <button> cru;
//   2  Composer: todo botão tem nome acessível e todo botão só-ícone é um BotaoIcone (#4093: Enviar,
//      Mensagens e Nota são Botao, e então precisam de Tooltip associado);
//   3  Tooltip: aparece no hover depois de 500 ms (não antes), também no foco por teclado, e some
//      no Escape e ao sair; em toque (hasTouch/isMobile) não aparece;
//   4  alvos do BotaoIcone e do Enviar >= 48 x 48 px a 390 px de largura;
//   5  Aviso: remover o anexo mostra "Desfazer"; um aviso por vez (o novo substitui o anterior);
//      o Desfazer devolve o anexo; fica no pé da tela, centralizado;
//   6  movimento: sem preferência a dica usa 150 ms (--dur-curta); com reducedMotion 'reduce' a
//      duração computada da dica e do aviso é zero (o bloco de base.css).
//
// A parte de tela precisa de Chromium: a prova compila a demonstração numa pasta temporária e a serve
// pelo próprio roteiro, sem servidor de pé.
//
//   node ferramentas/prova-2146-componentes-gramatica.mjs

import assert from 'node:assert/strict'
import { createRequire } from 'node:module'
import { existsSync, mkdtempSync, readFileSync, rmSync } from 'node:fs'
import { tmpdir } from 'node:os'
import { join, resolve } from 'node:path'
import { abrirFilaInteira } from './apoio-fila.mjs'

const RAIZ = resolve(import.meta.dirname, '..')
const fonte = (relativo) => {
  const caminho = resolve(RAIZ, 'src', relativo)
  return existsSync(caminho) ? readFileSync(caminho, 'utf8') : ''
}

let passou = 0
const falhas = []
const confere = async (descricao, fn) => {
  try {
    await fn()
    passou += 1
    console.log('ok    ' + descricao)
  } catch (erro) {
    falhas.push(descricao)
    console.log(`FALHA ${descricao}\n      ${String(erro.message).split('\n').filter(Boolean).slice(0, 3).join(' ')}`)
  }
}

// --- 1. Fonte ---------------------------------------------------------------------------------
await confere('1. os quatro componentes existem e reaproveitam Botao, Pilula e Icone', () => {
  const botaoIcone = fonte('componentes/BotaoIcone.jsx')
  const selo = fonte('componentes/Selo.jsx')
  const aviso = fonte('componentes/Aviso.jsx')
  assert.ok(fonte('componentes/Tooltip.jsx'), 'Tooltip.jsx não existe')
  assert.match(botaoIcone, /from '\.\/Botao'/, 'o BotaoIcone precisa ser um Botao')
  assert.match(botaoIcone, /from '\.\/Tooltip'/, 'o BotaoIcone gera o Tooltip sozinho')
  assert.match(selo, /from '\.\/Pilula'/, 'o Selo precisa ser a Pilula')
  assert.equal(existsSync(resolve(RAIZ, 'src/componentes/Selo.module.css')), false, 'o Selo não tem CSS próprio')
  assert.match(aviso, /from '\.\/Botao'/)
  assert.match(aviso, /export function ProvedorDeAviso/)
  assert.match(aviso, /export function useAviso/)
})

await confere('1. o CSS dos componentes novos só usa os tokens de movimento (nenhuma duração ou curva literal)', () => {
  for (const nome of ['Tooltip', 'BotaoIcone', 'Aviso']) {
    const caminho = resolve(RAIZ, `src/componentes/${nome}.module.css`)
    assert.ok(existsSync(caminho), `${nome}.module.css não existe`)
    const css = readFileSync(caminho, 'utf8').replace(/\/\*[\s\S]*?\*\//g, '')
    const declaracoes = css.match(/(?:animation|transition)[\w-]*\s*:[^;]+/g) ?? []
    for (const linha of declaracoes) {
      const semTokens = linha.replace(/var\(--[\w-]+\)/g, '')
      assert.doesNotMatch(semTokens, /\d(?:ms|s)\b|cubic-bezier|linear\(|\b(?:ease|ease-in|ease-out|ease-in-out|linear)\b/, `${nome}: ${linha.trim()}`)
      assert.match(linha, /var\(--dur-[a-z]+\)/, `${nome}: ${linha.trim()} sem token de duração`)
    }
  }
})

await confere('1. o Composer não tem `title` nativo em controle nem <button> cru', () => {
  const composer = fonte('features/atendimento/Composer.jsx')
  const anexos = fonte('features/atendimento/ComposerAnexos.jsx')
  // A restrição continua em texto acessível; controles usam Tooltip e não title nativo.
  // #2706: a única exceção é o parágrafo "Só texto neste canal" (texto, não controle), que leva a
  // frase inteira no title como antes da #2143 (prova 1868).
  const titulos = [...composer.matchAll(/<(\w+)([^<>]*?)\stitle=/g)]
    .filter((m) => !(m[1] === 'p' && /^ id=\{idRestricao\} className=\{css\.restricao(NaBarra)?\}$/.test(m[2]))) // #3392: o curto mora na barra
    .map((m) => m[1])
  assert.deepEqual(titulos, [], `title em: ${titulos.join(', ')}`)
  assert.equal((composer.match(/<button\b/g) ?? []).length, 0, '<button> cru no Composer')
  assert.doesNotMatch(anexos, /<label[^>]*\stitle=/, 'o Anexar ainda usa title nativo')
  assert.doesNotMatch(anexos, /aria-label=\{`Remover anexo/, 'o Remover anexo ainda é <button> cru')
})

// --- 2 a 6. Tela --------------------------------------------------------------------------------
{
  const { chromium } = createRequire(import.meta.url)(process.env.PLAYWRIGHT_MODULE ?? 'playwright')
  const { build } = await import('vite')
  const pasta = mkdtempSync(join(tmpdir(), 'prova-2146-'))
  await build({ root: RAIZ, logLevel: 'silent', define: { 'import.meta.env.VITE_FONTE_DADOS': JSON.stringify('demo') }, build: { outDir: pasta, emptyOutDir: true } })
  const html = readFileSync(join(pasta, 'index.html'), 'utf8')
  const ORIGEM = 'http://localhost:5199'
  const navegador = await chromium.launch({ headless: true })
  // PNG de 1 x 1 px, só para a prévia do anexo existir.
  const PNG = Buffer.from('iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==', 'base64')

  async function abrir({ largura = 1280, altura = 900, celular = false, reduzir = true } = {}) {
    const contexto = await navegador.newContext({
      viewport: { width: largura, height: altura }, serviceWorkers: 'block',
      reducedMotion: reduzir ? 'reduce' : 'no-preference',
      ...(celular ? { hasTouch: true, isMobile: true } : {}),
    })
    await contexto.route(`${ORIGEM}/**`, (rota) => {
      const url = new URL(rota.request().url())
      if (url.pathname.startsWith('/api/')) return rota.fulfill({ json: { data: [] } })
      // #2254: o build publica JS/CSS separados; servir HTML para assets impede o React de montar.
      if (url.pathname.startsWith('/assets/')) {
        const contentType = url.pathname.endsWith('.js') ? 'text/javascript' : url.pathname.endsWith('.css') ? 'text/css' : undefined
        return rota.fulfill({ body: readFileSync(join(pasta, url.pathname.slice(1))), contentType })
      }
      return rota.fulfill({ body: html, contentType: 'text/html' })
    })
    const pagina = await contexto.newPage()
    await pagina.goto(`${ORIGEM}/#/m/atendimento`)
    await abrirFilaInteira(pagina)
    const cartao = pagina.locator('button[aria-current]').filter({ has: pagina.locator('time') }).filter({ hasText: 'José Moretti' })
    if (celular) await cartao.tap()
    else await cartao.click()
    const campo = pagina.getByRole('textbox', { name: 'Mensagem para o cliente' })
    await campo.waitFor()
    const dispensarAvisos = pagina.getByRole('button', { name: 'Dispensar avisos do aparelho' })
    if (await dispensarAvisos.isVisible()) await dispensarAvisos.click()
    const composer = pagina.locator('[class*="_composer_"]').filter({ has: campo }).last()
    return { contexto, pagina, campo, composer }
  }
  const dicaVisivel = (pagina) => pagina.locator('[role="tooltip"]').filter({ visible: true })
  const esperar = (pagina, ms) => pagina.waitForTimeout(ms)
  async function abrirFerramentas(pagina, celular = false) {
    const gatilho = pagina.getByRole('button', { name: 'Anexar ou programar', exact: true })
    await gatilho.waitFor({ state: 'visible' })
    if (await gatilho.getAttribute('aria-expanded') !== 'true') {
      if (celular) await gatilho.tap()
      else await gatilho.click()
    }
    await pagina.getByRole('menu', { name: 'Anexar ou programar', exact: true }).waitFor({ state: 'visible' })
  }

  try {
    await confere('2. Composer: todo botão tem nome acessível e todo botão só-ícone é BotaoIcone', async () => {
      for (const celular of [false, true]) {
        const { contexto, pagina, composer } = await abrir(celular ? { largura: 390, altura: 844, celular } : {})
        await abrirFerramentas(pagina, celular)
        const arvore = await composer.ariaSnapshot()
        const botoes = [...arvore.matchAll(/^\s*- button(?: "([^"]*)")?/gm)].map((m) => m[1] ?? '')
        assert.ok(botoes.length >= 4, `só ${botoes.length} botões no Composer`)
        assert.deepEqual(botoes.filter((nome) => !nome.trim()), [], 'botão sem nome')
        const soIcone = await composer.evaluate((raiz) => [...raiz.querySelectorAll('button')]
          .filter((b) => {
            if (!b.getClientRects().length || !b.querySelector('svg')) return false
            const textos = document.createTreeWalker(b, NodeFilter.SHOW_TEXT)
            for (let texto = textos.nextNode(); texto; texto = textos.nextNode()) {
              if (!texto.textContent.trim()) continue
              let visivel = true
              for (let no = texto.parentElement; no && no !== b; no = no.parentElement) {
                const estilo = getComputedStyle(no), caixa = no.getBoundingClientRect()
                if (caixa.width <= 1 || caixa.height <= 1 || estilo.visibility === 'hidden' || estilo.clip !== 'auto' || estilo.clipPath !== 'none') visivel = false
              }
              if (visivel) return false
            }
            return true
          })
          .map((b) => ({ nome: b.getAttribute('aria-label'), botaoIcone: b.hasAttribute('data-botao-icone'),
            dica: (b.getAttribute('aria-describedby') ?? '').split(' ').some((id) => document.getElementById(id)?.getAttribute('role') === 'tooltip') })))
        assert.ok(soIcone.length >= 1, 'nenhum botão só-ícone no Composer')
        // #4093, #4071: estes três são Botao com Tooltip próprio (o nome visível de Mensagens e Nota some na coluna estreita).
        const comDicaPropria = ['Enviar e assumir a conversa', 'Enviar mensagem', 'Mensagens', 'Nota interna']
        assert.deepEqual(soIcone.filter((b) => !b.botaoIcone && !(comDicaPropria.includes(b.nome) && b.dica)).map((b) => b.nome), [], `botão só-ícone fora do BotaoIcone ou sem dica (${celular ? '390 toque' : 'desktop'})`)
        const comTitle = await composer.evaluate((raiz) => raiz.querySelectorAll('button[title], label[title]').length)
        assert.equal(comTitle, 0, `${comTitle} controles com title nativo`)
        await contexto.close()
      }
    })

    // #3282: se a conversa não é dela o Enviar avisa que assume; depois do envio passa a ser. #4093: só o ícone, com dica.
    await confere('2. o Enviar se chama "Enviar mensagem" e o atalho Enter aparece na dica', async () => {
      const { contexto, pagina, campo } = await abrir()
      for (const nome of ['Enviar e assumir a conversa', 'Enviar mensagem']) {
        await campo.fill('Oi, tudo certo?')
        const enviar = pagina.getByRole('button', { name: nome, exact: true })
        assert.equal(await enviar.innerText(), '', 'o Enviar é só o ícone')
        assert.equal(await enviar.locator('svg').count(), 1, 'o Enviar tem o ícone')
        assert.equal(await enviar.getAttribute('data-botao-icone'), null, 'o Enviar é o Botao primário, não o BotaoIcone')
        assert.equal(await enviar.getAttribute('aria-keyshortcuts'), 'Enter')
        await enviar.hover()
        await esperar(pagina, 700)
        assert.match(await dicaVisivel(pagina).innerText(), new RegExp(`${nome}\\s*Enter`))
        await enviar.click()
        // #2134: na conversa de outra pessoa o primeiro envio pede a confirmação.
        if (nome !== 'Enviar mensagem') await pagina.getByRole('dialog').getByRole('button', { name: 'Enviar e assumir', exact: true }).click()
        await pagina.mouse.move(5, 5)
      }
      await contexto.close()
    })

    await confere('3. hover: a dica não aparece antes de 500 ms, aparece depois e descreve o botão', async () => {
      const { contexto, pagina, campo } = await abrir()
      await abrirFerramentas(pagina)
      await campo.focus()
      await pagina.mouse.move(5, 5)
      await esperar(pagina, 100)
      assert.equal(await dicaVisivel(pagina).count(), 0, 'nenhuma dica herdada da abertura do menu')
      const nota = pagina.getByRole('button', { name: 'Nota interna', exact: true })
      await nota.evaluate((botao) => {
        const dica = (botao.getAttribute('aria-describedby') ?? '').split(' ')
          .map((id) => document.getElementById(id)).find((no) => no?.getAttribute('role') === 'tooltip')
        if (!dica) throw new Error('Nota sem Tooltip associado')
        window.__tempoDica2146 = { inicio: null, abriu: null }
        botao.addEventListener('pointerover', () => { window.__tempoDica2146.inicio = performance.now() }, { once: true, capture: true })
        dica.addEventListener('beforetoggle', (evento) => {
          if (evento.newState === 'open') window.__tempoDica2146.abriu = performance.now()
        })
      })
      await nota.hover()
      await esperar(pagina, 250)
      const cedo = await pagina.evaluate(() => window.__tempoDica2146)
      assert.notEqual(cedo.inicio, null, 'o hover real começou')
      assert.ok(cedo.abriu == null || Math.round(cedo.abriu - cedo.inicio) >= 500, 'apareceu antes de 500 ms')
      await esperar(pagina, 450)
      const tempo = await pagina.evaluate(() => window.__tempoDica2146)
      assert.notEqual(tempo.abriu, null, 'a dica abriu depois do hover')
      assert.ok(Math.round(tempo.abriu - tempo.inicio) >= 500, 'o relógio do navegador confirmou a espera de500ms')
      const dica = dicaVisivel(pagina)
      assert.equal(await dica.count(), 1, 'não apareceu depois de 500 ms')
      assert.equal(await dica.innerText(), 'Anotar para a equipe sem sair da conversa')
      const descrito = (await nota.getAttribute('aria-describedby')) ?? ''
      assert.ok(descrito.split(' ').includes(await dica.getAttribute('id')), 'o botão não aponta para a dica')
      // Acima do botão (cabe acima).
      const [caixaDica, caixaBotao] = [await dica.boundingBox(), await nota.boundingBox()]
      assert.ok(caixaDica.y + caixaDica.height <= caixaBotao.y, 'a dica não ficou acima do botão')
      await pagina.mouse.move(5, 5)
      await esperar(pagina, 100)
      assert.equal(await dicaVisivel(pagina).count(), 0, 'não sumiu ao sair')
      await contexto.close()
    })

    await confere('3. foco por teclado mostra a dica depois de 500 ms e o Escape a fecha', async () => {
      const { contexto, pagina, campo } = await abrir()
      await campo.click()
      await pagina.keyboard.press('Tab')
      // #3386 (r9): a ordem do teclado é a da fileira: Emoji, Anexar ou programar, Mensagens, Nota.
      const focado = () => pagina.evaluate(() => document.activeElement?.getAttribute('aria-label'))
      assert.equal(await focado(), 'Emoji')
      await pagina.keyboard.press('Tab')
      assert.equal(await focado(), 'Anexar ou programar')
      await pagina.keyboard.press('Tab')
      assert.equal(await focado(), 'Mensagens')
      await esperar(pagina, 700)
      assert.equal(await dicaVisivel(pagina).innerText(), 'Mensagens prontas (atalho: / no campo)')
      await pagina.keyboard.press('Escape')
      await esperar(pagina, 50)
      assert.equal(await dicaVisivel(pagina).count(), 0, 'o Escape não fechou')
      await contexto.close()
    })

    await confere('3. nota direta: teclado mostra a dica e Escape fecha a dica', async () => {
      const { contexto, pagina, campo } = await abrir()
      const nota = pagina.getByRole('button', { name: 'Nota interna', exact: true })
      await campo.click()
      for (let tab = 0; tab < 4; tab += 1) await pagina.keyboard.press('Tab')
      assert.equal(await nota.evaluate((el) => document.activeElement === el), true)
      await esperar(pagina, 700)
      assert.equal(await dicaVisivel(pagina).innerText(), 'Anotar para a equipe sem sair da conversa')
      await pagina.keyboard.press('Escape')
      await esperar(pagina, 50)
      assert.equal(await dicaVisivel(pagina).count(), 0)
      assert.equal(await nota.evaluate((el) => document.activeElement === el), true)
      await contexto.close()
    })

    await confere('3. ferramentas: Escape fecha menu e devolve foco ao abridor', async () => {
      const { contexto, pagina } = await abrir()
      await abrirFerramentas(pagina)
      await pagina.keyboard.press('Escape')
      const gatilho = pagina.getByRole('button', { name: 'Anexar ou programar', exact: true })
      assert.equal(await gatilho.evaluate((el) => document.activeElement === el), true)
      assert.equal(await gatilho.getAttribute('aria-expanded'), 'false')
      await contexto.close()
    })

    async function abrirNota(pagina) {
      await pagina.getByRole('button', { name: 'Nota interna', exact: true }).click()
      await pagina.getByRole('textbox', { name: /^Texto da nota de / }).waitFor({ timeout: 3000 })
    }

    await confere('2178. nota preserva "Rascunho interrompido" e recolhe ferramentas', async () => {
      const { contexto, pagina, campo } = await abrir()
      await campo.fill('Rascunho interrompido')
      await abrirFerramentas(pagina)
      await abrirNota(pagina)
      assert.equal(await campo.inputValue(), 'Rascunho interrompido')
      assert.equal(await pagina.getByRole('button', { name: 'Anexar ou programar', exact: true }).getAttribute('aria-expanded'), 'false')
      await contexto.close()
    })

    // #4163: a "/" é busca, não mensagem. Recolhida pela nota, ela volta por três caminhos, com as setas e o Enter valendo, e
    // não sai para o cliente.
    async function abrirComBarraRecolhida(tela) {
      const aberta = await abrir(tela)
      const lista = aberta.pagina.getByRole('group', { name: 'Mensagens', exact: true })
      await aberta.campo.fill('/cardapio')
      await lista.waitFor()
      await abrirNota(aberta.pagina)
      await lista.waitFor({ state: 'hidden', timeout: 3000 })
      assert.equal(await aberta.campo.inputValue(), '/cardapio')
      return { ...aberta, lista }
    }
    for (const [caminho, voltar] of [
      ['o campo', (p, campo) => campo.click()],
      ['"Mensagens"', (p) => p.getByRole('button', { name: 'Mensagens', exact: true }).click()],
      ['o Enviar', (p) => p.getByRole('button', { name: /^Enviar (mensagem|e assumir)/ }).click()],
    ]) {
      await confere(`2178. nota preserva "/cardapio" e recolhe a lista, que volta com ${caminho}`, async () => {
        const { contexto, pagina, campo, lista } = await abrirComBarraRecolhida()
        await voltar(pagina, campo)
        await lista.waitFor({ timeout: 3000 })
        assert.equal(await campo.inputValue(), '/cardapio')
        await pagina.keyboard.press('Enter')
        await lista.waitFor({ state: 'hidden', timeout: 3000 })
        assert.match(await campo.inputValue(), /^[^/]/, 'o Enter não escolheu a mensagem destacada')
        await contexto.close()
      })
    }

    await confere('2178. no tablet, "Mensagens" devolve a lista da "/" sem levar o foco ao campo (abriria o teclado)', async () => {
      const { contexto, pagina, campo, lista } = await abrirComBarraRecolhida({ largura: 1024, altura: 768, celular: true })
      await pagina.getByRole('button', { name: 'Mensagens', exact: true }).tap()
      await lista.waitFor({ timeout: 3000 })
      assert.equal(await campo.evaluate((el) => document.activeElement === el), false)
      await campo.fill('Bom dia')
      await lista.waitFor({ state: 'hidden', timeout: 3000 })
      await contexto.close()
    })

    await confere('3. toque (hasTouch, isMobile): nem hover nem foco mostram a dica', async () => {
      const { contexto, pagina, campo } = await abrir({ largura: 390, altura: 844, celular: true })
      await abrirFerramentas(pagina, true)
      // #2185: no celular o menu vira folha no pé da tela, por cima da barra; fecha antes do hover.
      await pagina.keyboard.press('Escape')
      await pagina.getByRole('button', { name: 'Nota interna', exact: true }).hover()
      await esperar(pagina, 700)
      assert.equal(await dicaVisivel(pagina).count(), 0, 'apareceu no hover em toque')
      await pagina.getByRole('button', { name: 'Nota interna', exact: true }).focus()
      await esperar(pagina, 700)
      assert.equal(await dicaVisivel(pagina).count(), 0, 'apareceu no foco da nota em toque')
      await campo.focus()
      await pagina.keyboard.press('Tab')
      await esperar(pagina, 700)
      assert.equal(await dicaVisivel(pagina).count(), 0, 'apareceu no foco em toque')
      await contexto.close()
    })

    await confere('4. celular 390: BotaoIcone e Enviar têm alvo de pelo menos 48 x 48 px', async () => {
      const { contexto, pagina, composer } = await abrir({ largura: 390, altura: 844, celular: true })
      await composer.locator('input[type="file"]').setInputFiles({ name: 'prova.png', mimeType: 'image/png', buffer: PNG })
      await pagina.getByRole('button', { name: 'Remover anexo prova.png', exact: true }).waitFor()
      const alvos = await composer.evaluate((raiz) => [...raiz.querySelectorAll('[data-botao-icone]')].map((b) => {
        const caixa = b.getBoundingClientRect()
        return { nome: b.getAttribute('aria-label'), largura: Math.round(caixa.width), altura: Math.round(caixa.height) }
      }))
      assert.ok(alvos.some((a) => a.nome === 'Remover anexo prova.png'), 'o Remover anexo é BotaoIcone')
      const enviar = pagina.getByRole('button', { name: 'Enviar e assumir a conversa', exact: true })
      assert.equal(await enviar.getAttribute('data-botao-icone'), null)
      assert.equal(await enviar.innerText(), '')
      const caixaEnviar = await enviar.boundingBox()
      assert.ok(caixaEnviar, 'Enviar tem caixa visível')
      alvos.push({ nome: 'Enviar e assumir a conversa', largura: Math.round(caixaEnviar.width), altura: Math.round(caixaEnviar.height) })
      assert.ok(alvos.length >= 2, `só ${alvos.length} alvos (esperado Enviar e Remover anexo)`)
      const pequenos = alvos.filter((a) => a.largura < 48 || a.altura < 48)
      assert.deepEqual(pequenos, [], pequenos.map((a) => `${a.nome}: ${a.largura} x ${a.altura}`).join('; '))
      await contexto.close()
    })

    await confere('5. Aviso: um por vez, o novo substitui o anterior, e o Desfazer devolve o anexo', async () => {
      const { contexto, pagina, composer } = await abrir()
      const arquivo = composer.locator('input[type="file"]')
      const anexar = async (nome) => {
        await arquivo.setInputFiles({ name: nome, mimeType: 'image/png', buffer: PNG })
        await pagina.getByRole('button', { name: `Remover anexo ${nome}`, exact: true }).click()
      }
      await anexar('primeira.png')
      const avisos = pagina.locator('[data-aviso]')
      await avisos.first().waitFor({ timeout: 2000 })
      assert.match(await avisos.innerText(), /Anexo removido: primeira\.png/)
      await anexar('segunda.png')
      assert.equal(await avisos.count(), 1, 'mais de um aviso na tela')
      assert.match(await avisos.innerText(), /segunda\.png/)
      assert.ok(await pagina.locator('output').filter({ has: avisos }).count(), 'o aviso não está na região viva educada')
      // No pé da tela, centralizado.
      const caixa = await avisos.boundingBox()
      assert.ok(Math.abs(caixa.x + caixa.width / 2 - 640) <= 2, `fora do centro: ${Math.round(caixa.x + caixa.width / 2)}`)
      assert.ok(caixa.y + caixa.height >= 900 - 60 && caixa.y + caixa.height <= 900, `fora do pé: base em ${Math.round(caixa.y + caixa.height)}`)
      await pagina.getByRole('button', { name: 'Desfazer', exact: true }).click()
      await pagina.getByRole('button', { name: 'Remover anexo segunda.png', exact: true }).waitFor({ timeout: 2000 })
      assert.equal(await avisos.count(), 0, 'o aviso ficou depois do Desfazer')
      await contexto.close()
    })

    await confere('6. movimento: sem preferência a dica entra em 150 ms (--dur-curta)', async () => {
      const { contexto, pagina, campo } = await abrir({ reduzir: false })
      await abrirFerramentas(pagina)
      await campo.focus()
      await pagina.getByRole('button', { name: 'Nota interna', exact: true }).hover()
      await esperar(pagina, 700)
      const duracao = await dicaVisivel(pagina).evaluate((el) => getComputedStyle(el).animationDuration)
      assert.equal(duracao, '0.15s')
      await contexto.close()
    })

    await confere('6. movimento: com reducedMotion "reduce" a duração computada da dica e do aviso é zero', async () => {
      const { contexto, pagina, campo, composer } = await abrir({ reduzir: true })
      await abrirFerramentas(pagina)
      await campo.focus()
      await pagina.getByRole('button', { name: 'Nota interna', exact: true }).hover()
      await esperar(pagina, 700)
      const segundos = (texto) => parseFloat(texto) * (texto.endsWith('ms') ? 0.001 : 1)
      const dica = await dicaVisivel(pagina).evaluate((el) => getComputedStyle(el).animationDuration)
      assert.ok(segundos(dica) <= 0.00001, `dica com ${dica}`)
      await composer.locator('input[type="file"]').setInputFiles({ name: 'prova.png', mimeType: 'image/png', buffer: PNG })
      await pagina.getByRole('button', { name: 'Remover anexo prova.png', exact: true }).click()
      const aviso = await pagina.locator('[data-aviso]').evaluate((el) => getComputedStyle(el).animationDuration)
      assert.ok(segundos(aviso) <= 0.00001, `aviso com ${aviso}`)
      await contexto.close()
    })
  } finally {
    await navegador.close()
    rmSync(pasta, { recursive: true, force: true })
  }
}

console.log(`\n${passou} ok, ${falhas.length} falha(s)`)
if (falhas.length) process.exit(1)
