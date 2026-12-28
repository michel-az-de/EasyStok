/* eslint-disable no-console */
// Prova da #3470: dentro do app (ponte `EasyStokSession`) o WebView não imprime nem salva arquivo, então o
// Console não pode dizer que imprimiu, dar baixa na fila nem marcar falha. Console real no navegador com a
// ponte simulada e HTTP controlado, sem chamada à loja.
//
//   node ferramentas/rodar-provas.mjs 3470
import { createRequire } from 'node:module'
import assert from 'node:assert/strict'
import { createElement } from 'react'
import { renderToStaticMarkup } from 'react-dom/server'
import { createServer } from 'vite'
import { abrirFilaInteira } from './apoio-fila.mjs'
const require = createRequire(import.meta.url)
const { chromium } = require(process.env.PLAYWRIGHT_MODULE ?? 'playwright')
const origem = process.env.CONSOLE_URL ?? 'http://127.0.0.1:5760'

const NAO_IMPRIME = /O app ainda não imprime/
const NAO_SALVA = /O app ainda não salva arquivos/
const empresa = '11111111-1111-4111-8111-111111111111', usuario = '22222222-2222-4222-8222-222222222222'
const carga = { sub: usuario, empresaId: empresa, dispositivoId: 'aparelho-de-prova', sid: 'sessao-de-prova', sessaoNativa: 'true', exp: Math.floor(Date.now() / 1000) + 3600 }
const conta = { autenticado: true, versao: 1, sessaoId: carga.sid, usuario: { id: usuario, nome: 'Dona de teste' }, empresaId: empresa,
  dispositivoId: carga.dispositivoId, token: `prova.${Buffer.from(JSON.stringify(carga)).toString('base64url')}.controlada` }
const pedido = { id: 'aaaaaaaa-0000-4000-8000-000000000001', status: 'aguardando_pagamento', numero: 71 }
const criada = (minutos) => new Date(Date.now() - minutos * 60000).toISOString()
const escritas = [], leiturasDaFila = [], erros = [], falhas = []
const gravacoes = [], arquivosPedidos = []
// POST que não registra impressão nem arquivo: as duas prévias só desenham o papel; o resto é de abrir a conversa.
const SEM_PAPEL_NEM_ARQUIVO = /\/(previa|resumo-atendimento|marcar-lida|sugestao|api\/atendimento\/ia\/resposta)$/
let downloads = 0
let filaVazia = false
const CELULAR = { width: 360, height: 652 } // tela do celular medida no emulador do APK
const PONTO = Buffer.from('iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==', 'base64')
const anexo = { id: 'mensagem-1', direcao: 'Entrada', texto: 'comprovante.pdf', enviadaEm: new Date(Date.now() - 120000).toISOString(),
  midiaChave: 'anexo-1', midiaMime: 'application/pdf' }
const imagemDoAcervo = { id: 'imagem-1', titulo: 'Lasanha na travessa', origem: 'Upload', natureza: 'Produto', itensJson: '[]', aprovadoEm: null,
  largura: 800, altura: 600, sha256: 'controlado', prompt: '', referencias: '' }
const etiquetas = [1, 2].map((n) => ({ id: `et-${n}`, sequencial: n, produto: { nome: 'Lasanha', pesoG: 500, fichaAlergenos: [] }, loteCodigo: 'LOT-PROVA-001',
  loteCriadoEm: '2026-11-28T12:00:00Z', loteValidadeEm: '2026-12-03T12:00:00Z', codigo: `ET-${n}` }))

const browser = await chromium.launch({ headless: true })
const context = await browser.newContext({ viewport: { width: 1280, height: 720 }, reducedMotion: 'reduce' })
await context.addInitScript(({ conta }) => {
  window.__impressoes = 0
  window.__abas = 0
  window.print = () => { window.__impressoes += 1 }
  window.open = () => { window.__abas += 1; return window }
  localStorage.setItem('easystok.impressao.v1', JSON.stringify({ canhotoAutomatico: true, canhotoAutomaticoDesde: new Date(0).toISOString() }))
  const ponte = { onmessage: null, postMessage(texto) {
    const { id } = JSON.parse(texto)
    setTimeout(() => ponte.onmessage?.({ data: JSON.stringify({ id, dados: conta }) }), 0)
  } }
  window.EasyStokSession = ponte
}, { conta })
await context.route('**/api/**', async (route) => {
  const url = new URL(route.request().url()), path = url.pathname, metodo = route.request().method()
  if (!path.startsWith('/api/')) return route.continue()
  const ok = (data) => route.fulfill({ json: { data } })
  if (metodo !== 'GET' && /impress/.test(path) && !path.endsWith('/previa')) escritas.push(path)
  if (metodo !== 'GET' && !SEM_PAPEL_NEM_ARQUIVO.test(path)) gravacoes.push(`${metodo} ${path}`)
  if (path === '/api/auth/me/modulos') {
    return ok({ modulos: ['atendimento', 'cardapio', 'financeiro', 'producao'].map((id) => ({ id, liberado: true })),
      acoes: Object.fromEntries(['editarAtendimento', 'editarCardapio', 'editarProducao', 'verContas', 'visualizarContasPagar', 'visualizarContasReceber', 'verCadastrosFinanceiros'].map((a) => [a, true])) })
  }
  if (path === '/api/atendimento/conversas') {
    return ok([{ id: 'conversa-0', contatoNome: 'Maria', contatoIdExterno: '5511987650000', clienteId: 'cliente-0', canal: 'WhatsApp', situacao: 'Assumida',
      assumidaPorUsuarioId: usuario, assumidaPorNome: 'Dona de teste', ultimaMensagemEm: criada(1), naoLidas: 0, pedidoEmAndamentoId: pedido.id, pedidoStatus: pedido.status }])
  }
  if (path === '/api/atendimento/conversas/conversa-0/pedido') {
    return ok({ pedidoId: pedido.id, numeroComanda: pedido.numero, status: pedido.status, total: 38, totalPago: 0, frete: 0, cobranca: null,
      itens: [{ cardapioItemId: 'item-1', quantidade: 1, nome: 'Lasanha', precoUnitario: 38 }] })
  }
  if (path === '/api/atendimento/atendentes') return ok([{ id: usuario, nome: 'Dona de teste' }])
  if (path === '/api/atendimento/comanda/cardapio') return ok({ itens: [], porcoes: {} })
  if (path === '/api/atendimento/comanda/janelas') return ok({ lojaDisponivel: true, janelas: [] })
  if (path === '/api/atendimento/agenda') return ok({ lojaDisponivel: true, dias: [] })
  if (path === '/api/impressao/pendentes') {
    leiturasDaFila.push(url.searchParams.get('pedidoId'))
    return ok(filaVazia ? [] : [{ id: 'canhoto-1', pedidoId: pedido.id, status: 'pendente', criadaEm: criada(1), numero: 71 }])
  }
  if (/\/(impressoes\/previa|canhoto|resumo-atendimento)$/.test(path)) return route.fulfill({ contentType: 'text/html; charset=utf-8', body: '<!DOCTYPE html><html><body>Papel de prova</body></html>' })
  if (path === '/api/financeiro/fluxo-caixa') return ok([{ inicioBucket: criada(0), fimBucket: criada(0), rotulo: 'Mês', previstoPagar: 100, previstoReceber: 200, realizadoPagar: 50, realizadoReceber: 200 }])
  if (path === '/api/atendimento/conversas/conversa-0/mensagens') return ok([anexo])
  if (path.endsWith('/midia')) return route.fulfill({ contentType: 'application/pdf', body: '%PDF-1.4 prova' })
  if (path === '/api/atendimento/producao/estoque-do-dia') {
    return ok({ pratos: [{ cardapioItemId: 'item-1', produtoId: 'produto-1', nome: 'Lasanha', saldo: 2, fisico: 2, descoberto: 0, porcoes: [],
      lotes: [{ codigo: 'LOT-PROVA-001', quantidade: 2, validadeEm: '2026-12-03T12:00:00Z', diasParaVencer: 5, vencendo: false, vencido: false }] }], alertas: [] })
  }
  if (path === '/api/lotes') return ok([{ id: 'lote-1', codigo: 'LOT-PROVA-001', origem: 'producao', operadorNome: null, operadorUserId: usuario, dataProducao: '2026-11-28T12:00:00Z' }])
  if (path === '/api/lotes/lote-1/etiquetas/render') return ok({ etiquetas })
  if (path === '/api/acervo/imagens') return ok([imagemDoAcervo])
  if (path.endsWith('/miniatura')) return route.fulfill({ contentType: 'image/png', body: PONTO })
  if (path.endsWith('/arquivo')) { arquivosPedidos.push(path); return route.fulfill({ contentType: 'image/png', body: PONTO }) }
  if (path === '/api/atendimento/configuracao') return ok({ slaRespostaMinutos: 5 })
  return ok([])
})

const page = await context.newPage()
page.setDefaultTimeout(8000)
page.on('pageerror', (erro) => erros.push(erro.message))
page.on('download', () => { downloads += 1 })
const naFila = () => page.getByText('1 via na fila', { exact: true })
// Cada caminho é conferido por conta própria: um vermelho não esconde os outros.
const conferir = async (nome, passo) => {
  try { await passo() } catch (erro) { falhas.push(`${nome}: ${String(erro.message).split('\n').filter(Boolean).slice(0, 2).join(' ')}`) }
}

// "Dentro da tela": inteiro na janela do celular e sem nada por cima do centro.
const dentroDaTela = async (alvo, nome) => {
  await alvo.waitFor()
  await page.waitForTimeout(300)
  const { x, y, width, height } = await alvo.boundingBox()
  assert.ok(x >= 0 && y >= 0 && x + width <= CELULAR.width && y + height <= CELULAR.height,
    `${nome} fora da tela do celular: x=${Math.round(x)} y=${Math.round(y)} ${Math.round(width)}x${Math.round(height)}`)
  assert.equal(await alvo.evaluate((el, p) => el.contains(document.elementFromPoint(p.x, p.y)), { x: x + width / 2, y: y + height / 2 }), true, `${nome} coberto`)
}
// Cada tela no celular começa do zero e termina sem impressão, aba, quadro, download nem gravação.
const noCelular = (nome, passo) => conferir(nome, async () => {
  await page.setViewportSize(CELULAR)
  try {
    await page.goto(origem + '/#/')
    await page.reload()
    downloads = 0
    gravacoes.length = 0
    arquivosPedidos.length = 0
    await passo()
    await page.waitForTimeout(500)
    const papel = await page.evaluate(() => ({ impressoes: window.__impressoes, abas: window.__abas,
      quadrosDeImpressao: document.querySelectorAll('iframe[title="Impressão"]').length }))
    assert.deepEqual({ ...papel, downloads, gravacoes, arquivosPedidos },
      { impressoes: 0, abas: 0, quadrosDeImpressao: 0, downloads: 0, gravacoes: [], arquivosPedidos: [] }, 'nada impresso, baixado nem registrado')
  } finally {
    if (process.env.EVIDENCIAS_3470) await page.screenshot({ path: `${process.env.EVIDENCIAS_3470}/${nome.replace(/\W+/g, '-')}.png` })
    await page.setViewportSize({ width: 1280, height: 720 })
  }
})
const abrirConversa = async () => {
  await page.goto(origem + '/#/m/atendimento/balcao')
  await abrirFilaInteira(page)
  await page.getByText('Maria', { exact: true }).first().click()
}

let vite
try {
  await page.goto(origem + '/#/m/atendimento/balcao')
  await abrirFilaInteira(page)
  await page.getByText('Maria', { exact: true }).first().waitFor()
  await page.waitForTimeout(1500) // a primeira leitura não enfileira: só quem muda para pago depois dela
  pedido.status = 'aguardando'
  await naFila().waitFor()

  await conferir('impressão automática', async () => {
    await page.getByText(/Impressão automática.*o app não imprime/i).waitFor()
    await page.waitForTimeout(1500)
    assert.equal(leiturasDaFila.length, 0, 'não lê a fila para imprimir')
    assert.deepEqual(escritas, [], 'não confirma nem marca falha')
  })

  await conferir('gaveta e modal de impressão', async () => {
    await page.locator('output').filter({ hasText: 'na fila' }).getByRole('button', { name: 'Imprimir via', exact: true }).click()
    const janela = page.getByRole('dialog').filter({ hasText: 'Imprimir pedido' })
    await janela.getByText(NAO_IMPRIME).waitFor()
    assert.equal(await janela.getByRole('button', { name: 'Imprimir', exact: true }).isDisabled(), true, '"Imprimir" desabilitado')
    assert.equal(await janela.getByText('Saiu certo?').count(), 0)
    await janela.getByRole('button', { name: 'Fechar', exact: true }).last().click()
    await janela.waitFor({ state: 'detached' })
    assert.deepEqual(escritas, [], 'nenhum registro de impressão')
    assert.equal(await naFila().count(), 1, 'o canhoto continua na fila')
  })

  await conferir('funções de papel e arquivo', async () => {
    const r = await page.evaluate(async () => {
      const pdf = await import('/src/componentes/pdfNoNavegador.js')
      const html = await import('/src/componentes/htmlNoNavegador.js')
      const csv = await import('/src/componentes/baixarCsv.js')
      const app = await import('/src/componentes/aplicativo.js')
      const imagem = await import('/src/componentes/salvarImagem.js')
      const bytes = new Uint8Array([37, 80, 68, 70])
      const motivo = (f) => { try { f(); return 'passou' } catch (e) { return e.message } }
      const antes = location.href
      window.__impressoes = 0
      window.__abas = 0
      const saida = {
        semPlanoB: pdf.imprimirPdf({ bytes }),
        comPlanoB: pdf.imprimirPdf({ bytes }, { planoB: () => window.print() }),
        baixarPdf: motivo(() => pdf.baixarPdf({ bytes, nomeArquivo: 'prova.pdf' })),
        baixarCsv: motivo(() => csv.baixarCsv('prova.csv', ['a'], [['1']])),
        salvarImagem: motivo(() => imagem.salvarImagem(new Blob(['x'], { type: 'image/png' }), 'prova')),
        imprimirTela: motivo(() => app.imprimirTela()),
        imprimirHtml: await html.imprimirHtml('<p>papel</p>').then(() => 'passou', (e) => e.message),
      }
      await new Promise((ok) => setTimeout(ok, 500))
      return { ...saida, impressoes: window.__impressoes, abas: window.__abas, navegou: location.href !== antes,
        quadros: document.querySelectorAll('iframe[title="Impressão"]').length }
    })
    assert.equal(r.semPlanoB, false)
    assert.equal(r.comPlanoB, false)
    assert.match(r.baixarPdf, NAO_SALVA)
    assert.match(r.baixarCsv, NAO_SALVA)
    assert.match(r.salvarImagem, NAO_SALVA)
    assert.equal(r.imprimirTela, 'passou', 'não imprime e não quebra')
    assert.match(r.imprimirHtml, NAO_IMPRIME)
    assert.deepEqual({ impressoes: r.impressoes, abas: r.abas, navegou: r.navegou, quadros: r.quadros }, { impressoes: 0, abas: 0, navegou: false, quadros: 0 })
  })

  await conferir('Exportar planilha do Financeiro', async () => {
    downloads = 0
    // Tela do celular medida no emulador: o aviso nascia no fim do relatório, fora dela.
    await page.setViewportSize({ width: 360, height: 652 })
    try {
      await page.goto(origem + '/#/m/financeiro/relatorios')
      await page.getByRole('button', { name: 'Exportar planilha', exact: true }).click()
      const aviso = page.getByText(NAO_SALVA)
      await aviso.waitFor()
      await page.waitForTimeout(300)
      const { y, height } = await aviso.boundingBox()
      assert.ok(y >= 0 && y + height <= 652, `aviso fora da tela do celular: y=${Math.round(y)}`)
      assert.equal(downloads, 0)
    } finally { await page.setViewportSize({ width: 1280, height: 720 }) }
  })

  await noCelular('Etiquetas do lote', async () => {
    await page.goto(origem + '/#/m/producao/estoque')
    await page.getByRole('button', { name: /^Etiquetas do lote LOT-PROVA-001/ }).click()
    const janela = page.getByRole('dialog', { name: 'Etiquetas do lote LOT-PROVA-001', exact: true })
    // A folha só existe com a etiqueta desenhada: o botão desabilitado não é "ainda carregando".
    await page.locator('[data-imprimir] img').first().waitFor({ state: 'attached' })
    const imprimir = janela.getByRole('button', { name: 'Imprimir 2 etiquetas', exact: true })
    await dentroDaTela(janela.getByText(NAO_IMPRIME), 'aviso das etiquetas')
    await dentroDaTela(imprimir, 'botão das etiquetas')
    assert.equal(await imprimir.isDisabled(), true, '"Imprimir 2 etiquetas" desabilitado')
    await imprimir.click({ force: true })
  })

  await noCelular('Concluir conversa, resumo', async () => {
    await abrirConversa()
    await page.getByRole('button', { name: 'Mais opções da conversa', exact: true }).click()
    await page.getByRole('menuitem', { name: 'Concluir conversa' }).click()
    await page.getByRole('button', { name: 'Imprimir resumo', exact: true }).click()
    const janela = page.getByRole('dialog').filter({ hasText: NAO_IMPRIME }).last()
    await janela.locator('iframe').first().waitFor() // o papel chegou: não é "ainda carregando"
    const imprimir = janela.getByRole('button', { name: 'Imprimir', exact: true })
    await dentroDaTela(janela.getByText(NAO_IMPRIME), 'aviso do resumo')
    await dentroDaTela(imprimir, 'botão do resumo')
    assert.equal(await imprimir.isDisabled(), true, '"Imprimir" do resumo desabilitado')
    await imprimir.click({ force: true })
  })

  await noCelular('Acervo', async () => {
    await page.goto(origem + '/#/m/cardapio/imagens')
    await page.getByRole('button', { name: /Lasanha na travessa/ }).click()
    const baixar = page.getByRole('button', { name: 'Baixar original para Canva', exact: true })
    // Sem rolar à mão: escolher a imagem já deixa o botão e o motivo à vista.
    await dentroDaTela(page.getByText(NAO_SALVA), 'aviso do acervo')
    await dentroDaTela(baixar, 'botão do acervo')
    assert.equal(await baixar.isDisabled(), true, '"Baixar original para Canva" desabilitado')
    await baixar.click({ force: true })
  })

  await noCelular('anexo recebido no chat', async () => {
    await abrirConversa()
    // O aviso só nasce no cartão final: antes dele o balão mostra um rótulo provisório.
    const aviso = page.getByRole('note').filter({ hasText: NAO_SALVA })
    await aviso.waitFor()
    await page.getByText('comprovante.pdf', { exact: true }).last().click()
    await dentroDaTela(aviso, 'aviso do anexo')
    // Sem a ponte, como no navegador, o mesmo anexo continua sendo um link de download.
    // Fila vazia: no navegador a impressão automática trabalha, e não é ela que se confere aqui.
    filaVazia = true
    try {
      await page.evaluate(() => { delete window.EasyStokSession })
      await page.goto(origem + '/#/m/cardapio/imagens')
      // Espera a outra tela abrir: com o runner lento, a ida e a volta saem juntas e a conversa segue aberta sobre a fila.
      await page.getByRole('button', { name: /Lasanha na travessa/ }).waitFor()
      await abrirConversa()
      await page.locator('a[download]', { hasText: 'comprovante.pdf' }).waitFor()
      assert.equal(await aviso.count(), 0, 'no navegador o anexo não leva o aviso do app')
    } finally { filaVazia = false }
  })

  await conferir('botões "Baixar PDF" e "Imprimir"', async () => {
    // Cache próprio: `hmr: false` muda a configuração, e o Vite apagaria o cache que as provas vizinhas estão usando (#3552).
    vite = await createServer({ cacheDir: '.build/prova-3470/.cache-vite', server: { middlewareMode: true, hmr: false }, appType: 'custom', logLevel: 'silent' })
    const { AcoesPdf } = await vite.ssrLoadModule('/src/componentes/AcoesPdf.jsx')
    const desenhar = () => renderToStaticMarkup(createElement(AcoesPdf, { gerar: () => ({}) }))
    assert.doesNotMatch(desenhar(), /disabled/, 'no navegador os botões ficam livres')
    globalThis.window = { EasyStokSession: { postMessage() {} } }
    try {
      const noApp = desenhar()
      assert.equal(noApp.match(/<button[^>]*disabled/g)?.length, 2, 'os dois desabilitados no app')
      assert.match(noApp, NAO_IMPRIME)
    } finally { delete globalThis.window }
  })

  await conferir('Baixar PDF da ficha', async () => {
    const { useBaixarFicha } = await vite.ssrLoadModule('/src/features/ficha-cliente/useBaixarFicha.js')
    const Motivo = () => createElement('p', null, useBaixarFicha({ clienteId: 'c', fonteApi: true }).motivo ?? 'livre')
    assert.match(renderToStaticMarkup(createElement(Motivo)), />livre</, 'no navegador a ficha baixa')
    globalThis.window = { EasyStokSession: { postMessage() {} } }
    try { assert.match(renderToStaticMarkup(createElement(Motivo)), NAO_SALVA) } finally { delete globalThis.window }
  })

  await conferir('Exportar PDF da folha', async () => {
    const { ExportarFolha } = await vite.ssrLoadModule('/src/features/encerramento/ExportarFolha.jsx')
    const desenhar = () => renderToStaticMarkup(createElement(ExportarFolha))
    assert.doesNotMatch(desenhar(), /disabled/, 'no navegador a folha exporta')
    globalThis.window = { EasyStokSession: { postMessage() {} } }
    try {
      const noApp = desenhar()
      assert.match(noApp, /<button[^>]*disabled/)
      assert.match(noApp, /O app não exporta PDF/)
    } finally { delete globalThis.window }
  })

  assert.deepEqual(erros, [])
  assert.deepEqual(falhas, [])
  console.log('ok    app sem impressora: nada vira "impresso", a fila fica, e imprimir ou baixar dizem que não dá')
} catch (erro) {
  const motivos = falhas.length ? falhas : [String(erro.message).split('\n').filter(Boolean).slice(0, 4).join(' ')]
  console.log('FALHA app sem impressora (#3470)\n      ' + motivos.join('\n      '))
  process.exitCode = 1
} finally {
  await vite?.close()
  await browser.close()
}
