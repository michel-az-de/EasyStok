/* eslint-disable no-console */
// Prova de tela da #3959 (B4 da revisão do iFood): o CartaoIfood de verdade, no navegador (Playwright + Vite no modo API),
// com GET/PUT/DELETE de /api/conexoes/ifood simulados por page.route, em 375 e 1280 px. Nada de regex no código-fonte:
// o que se confere é o que a dona vê e ouve (texto, foco, role, cor, rolagem). Nenhuma chamada real ao iFood.
//
//   npm run provas -- 3959   (sobe o Vite no modo API e passa CONSOLE_URL)
import assert from 'node:assert/strict'
import { createRequire } from 'node:module'
import { mkdirSync, writeFileSync } from 'node:fs'
import { resolve, join } from 'node:path'

const require = createRequire(import.meta.url)
const { chromium } = require(process.env.PLAYWRIGHT_MODULE ?? 'playwright')
const origem = process.env.CONSOLE_URL ?? 'http://127.0.0.1:5790'
const fixture = resolve(import.meta.dirname, '../.build/ifood-cartao')
const pasta = process.env.EVIDENCIAS_UX ?? resolve(import.meta.dirname, '../.build/ifood-cartao-browser')
mkdirSync(fixture, { recursive: true })
mkdirSync(pasta, { recursive: true })

writeFileSync(join(fixture, 'index.html'), '<html lang="pt-BR"><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1"><div id="root"></div><script type="module" src="/.build/ifood-cartao/index.jsx"></script></html>')
writeFileSync(join(fixture, 'index.jsx'), `
import React from 'react'
import { createRoot } from 'react-dom/client'
import { gravarSessao } from '/src/infra/api/sessao.js'
import { CartaoIfood } from '/src/features/gestao/integracoes/CartaoIfood.jsx'
import css from '/src/features/gestao/integracoes/AbaIntegracoes.module.css'
import '/src/estilos/base.css'
gravarSessao({ token: 'teste-controlado', expiraEm: Date.now() + 60000, empresa: { id: 'empresa-controlada' } })
createRoot(document.getElementById('root')).render(<main style={{ padding: 16 }}><ul className={css.lista}><CartaoIfood /></ul></main>)
`)

const ID = '3f2b8c1e-5d4a-4b7e-9c10-0a1b2c3d4e5f'
const conexao = (extra) => ({ modo: 'producao', saude: 'saudavel', identificadorExterno: ID, ultimoTesteEm: '2026-12-20T15:00:00Z', falhasSeguidas: 0, ...extra })
const ok = (data) => ({ json: { data } })
const erroApi = (status, code, message) => ({ status, json: { error: { code, message } } })
const GENERICA = 'Não deu certo. Tente de novo.'

// `roteiro.get/put/del` recebem a requisição e devolvem o que o route.fulfill entrega (ou uma Promise dela).
async function abrir(browser, width, roteiro) {
  const context = await browser.newContext({ viewport: { width, height: 900 }, reducedMotion: 'reduce' })
  await context.grantPermissions(['local-network-access'], { origin: origem })
  const page = await context.newPage()
  page.setDefaultTimeout(10000)
  const chamadas = []
  const erros = []
  page.on('pageerror', (e) => erros.push(e.message))
  await page.route((url) => url.pathname.startsWith('/api/'), async (route) => {
    const req = route.request()
    chamadas.push({ metodo: req.method(), corpo: req.postData() })
    if (req.url().endsWith('/api/conexoes/ifood/testar') && roteiro.testar) return route.fulfill(await roteiro.testar(req))
    if (!req.url().endsWith('/api/conexoes/ifood')) return route.fulfill(ok(null))
    const quem = { GET: roteiro.get, PUT: roteiro.put, DELETE: roteiro.del }[req.method()]
    return route.fulfill(await quem(req))
  })
  await page.goto(origem + '/.build/ifood-cartao/index.html')
  return { context, page, chamadas, erros }
}
const gets = (chamadas) => chamadas.filter((c) => c.metodo === 'GET').length
const cartao = (page) => page.locator('li').first()
const textoDoCartao = (page) => cartao(page).innerText()
const focado = (page) => page.evaluate(() => document.activeElement?.textContent?.trim() || document.activeElement?.id || document.activeElement?.tagName)
const semRolagemLateral = (page) => page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth)
// Cor que o navegador calcula para um token, para comparar com a cor real de um elemento.
const corDoToken = (page, token) => page.evaluate((t) => {
  const sonda = document.createElement('span'); sonda.style.color = `var(${t})`; document.body.append(sonda)
  const cor = getComputedStyle(sonda).color; sonda.remove(); return cor
}, token)
const corDe = (locator) => locator.evaluate((el) => getComputedStyle(el).color)
const indice = []
const foto = async (page, nome, width) => {
  const arquivo = `${nome}-${width}.png`
  await page.screenshot({ path: join(pasta, arquivo), fullPage: true })
  indice.push({ nome, width, arquivo })
}
const pronto = async (page) => { await page.getByRole('button', { name: /Vincular ao iFood|Desconectar o iFood|Religar o iFood|Trocar a loja/ }).first().waitFor() }

const browser = await chromium.launch({ headless: true })
try {
  for (const width of [375, 1280]) {
    const sufixo = `(${width})`

    // D-6: o cartão não some enquanto carrega; "Tentar de novo" mostra andamento e não repete o GET.
    {
      let solta; const preso = new Promise((r) => { solta = r })
      const { context, page, chamadas, erros } = await abrir(browser, width, { get: async () => { await preso; return ok(null) } })
      await page.getByText('Carregando a conexão com o iFood').waitFor({ state: 'attached' })
      assert.equal(await cartao(page).locator('strong', { hasText: 'iFood' }).count(), 1, 'o cartão já ocupa o lugar')
      await foto(page, '01-carregando', width)
      solta(); await pronto(page)
      assert.equal(gets(chamadas), 1)
      assert.deepEqual(erros, [])
      await context.close()
      console.log('ok  carregando mostra o cartão com esqueleto ' + sufixo)
    }
    {
      let n = 0; let solta; const preso = new Promise((r) => { solta = r })
      const { context, page, chamadas } = await abrir(browser, width, {
        get: async () => { if (n++ === 0) return erroApi(500, 'ERRO', GENERICA); await preso; return ok(null) },
      })
      const alerta = cartao(page).getByRole('alert')
      await alerta.waitFor()
      assert.equal((await alerta.innerText()).trim(), 'Não foi possível ler a conexão com o iFood.', 'frase curta, sem repetir o "Tente de novo"')
      assert.equal(await cartao(page).getByText('Desconectado').count(), 0, 'falha de leitura não vira Desconectado')
      assert.ok(await corDe(alerta) === await corDoToken(page, '--erro'), 'erro de leitura na cor de erro (D-8)')
      await foto(page, '02-falha-de-leitura', width)
      const tentar = cartao(page).getByRole('button', { name: 'Tentar de novo' })
      await tentar.click()
      const andando = cartao(page).getByRole('button', { name: 'Tentando…' })
      await andando.waitFor()
      assert.equal(await andando.isDisabled(), true, 'o botão não deixa um segundo clique')
      await andando.click({ force: true, timeout: 500 }).catch(() => {})
      solta(); await pronto(page)
      assert.equal(gets(chamadas), 2, 'um GET da carga e um do Tentar de novo')
      await context.close()
      console.log('ok  falha de leitura: frase curta, cor de erro, Tentar de novo com andamento e sem GET repetido ' + sufixo)
    }

    // M-8 (#3986): "Com falha" e "Autorização vencida" oferecem "Testar de novo" (POST /api/conexoes/ifood/testar, simulado).
    for (const [saude, pilula, extra] of [['falhando', 'Com falha', { falhasSeguidas: 3 }], ['vencida', 'Autorização vencida', {}]]) {
      let atual = conexao({ saude, ...extra })
      const { context, page, chamadas, erros } = await abrir(browser, width, {
        get: async () => ok(atual),
        testar: async () => { atual = conexao({ saude: 'saudavel' }); return ok(atual) },
      })
      await pronto(page)
      assert.match(await textoDoCartao(page), new RegExp(pilula))
      if (saude === 'vencida') assert.match(await textoDoCartao(page), /Portal do Parceiro do iFood, abra a aba Permissões/, 'a instrução da reautorização (M-8)')
      await foto(page, `05-testar-${saude}`, width)
      assert.equal(await semRolagemLateral(page), true, 'sem rolagem lateral')
      const testar = cartao(page).getByRole('button', { name: 'Testar de novo' })
      await testar.click()
      await cartao(page).getByText('Conectado', { exact: true }).waitFor()
      assert.equal(chamadas.filter((c) => c.metodo === 'POST').length, 1, 'um POST em /testar')
      assert.equal(await cartao(page).getByRole('button', { name: 'Testar de novo' }).count(), 0, 'saudável não oferece o botão')
      assert.deepEqual(erros, [])
      await context.close()
      console.log(`ok  M-8 ${pilula}: Testar de novo chama a API e o cartão volta a Conectado ${sufixo}`)
    }

    // M-8 (#3986), caminho de erro: o testar falha; o cartão mostra a frase, mantém a pílula e libera o botão.
    for (const [saude, pilula] of [['falhando', 'Com falha'], ['vencida', 'Autorização vencida']]) {
      const { context, page, chamadas, erros } = await abrir(browser, width, {
        get: async () => ok(conexao({ saude, falhasSeguidas: 3 })),
        testar: async () => erroApi(502, 'ERRO_NO_TESTE', 'O iFood não respondeu ao teste.'),
      })
      await pronto(page)
      await cartao(page).getByRole('button', { name: 'Testar de novo' }).click()
      await cartao(page).getByText('O iFood não respondeu ao teste.').waitFor()
      assert.match(await textoDoCartao(page), new RegExp(pilula), 'a pílula não muda com o erro')
      const botao = cartao(page).getByRole('button', { name: 'Testar de novo' })
      assert.equal(await botao.isEnabled(), true, 'o botão volta habilitado')
      assert.equal(chamadas.filter((c) => c.metodo === 'POST').length, 1, 'um POST em /testar')
      assert.deepEqual(erros, [])
      await context.close()
      console.log(`ok  M-8 ${pilula}: testar com erro mostra a frase, mantém a pílula e libera o botão ${sufixo}`)
    }

    // Desconectado: dica sem jargão, foco no campo, erro junto do campo, formatos do back, 409 no campo (D-3, D-4, D-5, D-8, M-4, V-2).
    {
      const { context, page, chamadas, erros } = await abrir(browser, width, {
        get: async () => ok(null),
        put: async () => erroApi(409, 'CONEXAO_INDISPONIVEL', GENERICA),
      })
      await pronto(page)
      const status = cartao(page).locator('output').first()
      assert.match(await status.innerText(), /Desconectado/, 'a pílula fica numa região viva (D-5)')
      assert.ok(!/UUID/i.test(await textoDoCartao(page)), 'sem a sigla UUID (D-3)')
      const abrirForm = cartao(page).getByRole('button', { name: 'Vincular ao iFood' })
      await abrirForm.click()
      const campo = cartao(page).getByLabel('Código da loja no iFood')
      await campo.waitFor()
      assert.equal(await campo.evaluate((el) => el === document.activeElement), true, 'o foco vai para o campo ao abrir (D-5)')
      assert.match(await textoDoCartao(page), /Portal do Parceiro do iFood/, 'a dica diz onde achar o código (D-3)')
      const vincular = cartao(page).getByRole('button', { name: 'Vincular', exact: true })
      assert.equal(await vincular.isDisabled(), true)
      await campo.fill('abc')
      const erroCampo = cartao(page).getByRole('alert')
      assert.equal((await erroCampo.innerText()).trim(), 'O código tem 36 caracteres, com traços.')
      assert.equal(await campo.getAttribute('aria-invalid'), 'true')
      assert.ok((await campo.getAttribute('aria-describedby')).includes(await erroCampo.getAttribute('id')), 'o leitor de tela ouve o motivo (D-4)')
      assert.equal(await vincular.isDisabled(), true)
      await campo.fill('00000000-0000-0000-0000-000000000000')
      assert.equal(await erroCampo.count(), 1, 'o código zerado é recusado como no back')
      // V-2: os formatos que o back aceita liberam o botão e vão para a API já com traços.
      await campo.fill(`{${ID.toUpperCase()}}`)
      assert.equal(await cartao(page).getByRole('alert').count(), 0)
      assert.equal(await vincular.isEnabled(), true)
      await campo.fill(ID)
      // M-4: o código inteiro cabe no campo, sem cortar o fim.
      assert.equal(await campo.evaluate((el) => el.scrollWidth <= el.clientWidth), true, 'o código de 36 caracteres cabe no campo (M-4)')
      await foto(page, '03-formulario', width)
      await vincular.click()
      const erroDaApi = cartao(page).getByRole('alert')
      await erroDaApi.waitFor()
      assert.equal((await erroDaApi.innerText()).trim(), 'Não foi possível vincular esta conexão a esta loja.')
      assert.ok((await campo.getAttribute('aria-describedby')).includes(await erroDaApi.getAttribute('id')), 'o erro da API fica no campo (D-4)')
      assert.ok(await corDe(erroDaApi) === await corDoToken(page, '--erro'), 'erro com cor de erro, não a do texto de apoio (D-8)')
      await foto(page, '04-conflito-409', width)
      assert.deepEqual(chamadas.filter((c) => c.metodo === 'PUT').map((c) => JSON.parse(c.corpo)), [{ identificadorExterno: ID }])
      await cartao(page).getByRole('button', { name: 'Cancelar' }).click()
      assert.equal(await focado(page), 'Vincular ao iFood', 'o foco volta ao botão que abriu (D-5)')
      assert.ok(await semRolagemLateral(page))
      assert.deepEqual(erros, [])
      await context.close()
      console.log('ok  desconectado: dica, foco, erro no campo, formatos do back, 409 no campo, cor de erro, código cabe ' + sufixo)
    }

    // Vincular com sucesso: o resultado é anunciado, o foco vai para o próximo botão, o código aparece curto (D-3, D-5).
    {
      const { context, page, chamadas } = await abrir(browser, width, { get: async () => ok(null), put: async () => ok(conexao()) })
      await pronto(page)
      await cartao(page).getByRole('button', { name: 'Vincular ao iFood' }).click()
      await cartao(page).getByLabel('Código da loja no iFood').fill(ID.replaceAll('-', ''))
      await cartao(page).getByRole('button', { name: 'Vincular', exact: true }).click()
      const desconectar = cartao(page).getByRole('button', { name: 'Desconectar o iFood' })
      await desconectar.waitFor()
      assert.deepEqual(chamadas.filter((c) => c.metodo === 'PUT').map((c) => JSON.parse(c.corpo)), [{ identificadorExterno: ID }], 'sem traços vira com traços')
      assert.match(await cartao(page).locator('output').first().innerText(), /Conectado/, 'a mudança de pílula é anunciada')
      assert.equal(await focado(page), 'Trocar a loja', 'o foco não se perde ao fechar o formulário (D-5)')
      const codigo = cartao(page).locator(`[title="${ID}"]`)
      assert.equal((await codigo.innerText()).trim(), ID.slice(0, 8) + '…', 'código curto com o inteiro no title (D-3)')
      assert.match(await codigo.evaluate((el) => getComputedStyle(el).fontFamily), /mono|courier|consolas/i, 'código em fonte de dado')
      await foto(page, '05-conectado', width)
      await context.close()
      console.log('ok  vincular: foco, região viva e código curto ' + sufixo)
    }

    // Com falha / vencida: o tom do aviso aparece na tela (M-3).
    {
      const { context, page } = await abrir(browser, width, { get: async () => ok(conexao({ saude: 'falhando', falhasSeguidas: 3 })) })
      await pronto(page)
      const falha = cartao(page).getByText('O último teste falhou (3 falhas seguidas).')
      const apoio = cartao(page).getByText('Os pedidos do iFood ainda não entram por aqui.')
      assert.ok(await corDe(falha) === await corDoToken(page, '--erro'), 'aviso de perigo na cor de erro')
      assert.ok(await corDe(apoio) !== await corDe(falha), 'o texto neutro não tem a cor do perigo')
      await foto(page, '06-falhando', width)
      await context.close()
      console.log('ok  o tom de cada aviso aparece ' + sufixo)
    }

    // Só consulta: sem frase contraditória (M-2), religar pelo cartão (D-7), troca recusada com frase (D-7).
    {
      let modo = 'somenteConsulta'
      const { context, page, chamadas } = await abrir(browser, width, {
        get: async () => ok(conexao({ modo })),
        put: async (req) => {
          const id = JSON.parse(req.postData()).identificadorExterno
          return id === ID ? ok(conexao({ modo: 'producao' })) : erroApi(409, 'CONEXAO_PEDIDO_ABERTO', GENERICA)
        },
      })
      await pronto(page)
      const texto = await textoDoCartao(page)
      assert.match(texto, /Há pedido aberto do iFood/)
      assert.ok(!/ainda não entram por aqui/.test(texto), 'não diz que pedidos não entram ao lado de "há pedido aberto" (M-2)')
      await foto(page, '07-somente-consulta', width)
      await cartao(page).getByRole('button', { name: 'Religar o iFood' }).click()
      const campo = cartao(page).getByLabel('Código da loja no iFood')
      assert.equal(await campo.inputValue(), ID, 'religar já traz o código da loja ligada')
      await campo.fill(ID.replace('3f2b', 'aaaa'))
      await cartao(page).getByRole('button', { name: 'Vincular', exact: true }).click()
      await cartao(page).getByText('Há pedido aberto do iFood. Termine os pedidos antes de trocar de loja.').waitFor()
      await campo.fill(ID)
      await cartao(page).getByRole('button', { name: 'Vincular', exact: true }).click()
      // O botão de desconectar já existe em "Só consulta": espera a pílula mudar, não o botão.
      await cartao(page).locator('output').first().filter({ hasText: /Conectado/ }).waitFor()
      assert.match(await cartao(page).locator('output').first().innerText(), /Conectado/)
      assert.equal(chamadas.filter((c) => c.metodo === 'PUT').length, 2)
      await context.close()
      console.log('ok  só consulta: sem frase contraditória, religar e troca recusada ' + sufixo)
    }

    // D-7: em produção a loja se troca pelo cartão; erro de ação anterior não vaza para o campo ao abrir.
    {
      const { context, page } = await abrir(browser, width, {
        get: async () => ok(conexao({ modo: 'somenteConsulta' })),
        del: async () => erroApi(500, 'ERRO', GENERICA),
      })
      await pronto(page)
      await cartao(page).getByRole('button', { name: 'Desconectar o iFood' }).click()
      await page.getByRole('dialog').getByRole('button', { name: 'Desconectar', exact: true }).click()
      await page.getByRole('dialog').waitFor({ state: 'detached' })
      await cartao(page).getByRole('alert').first().waitFor()
      await cartao(page).getByRole('button', { name: 'Religar o iFood' }).click()
      const campo = cartao(page).getByLabel('Código da loja no iFood')
      await campo.waitFor()
      assert.equal(await campo.getAttribute('aria-invalid'), null, 'o campo não herda o erro do DELETE')
      assert.equal(await cartao(page).getByRole('alert').count(), 0)
      await context.close()
      console.log('ok  abrir o formulário limpa o erro da ação anterior ' + sufixo)
    }
    {
      const { context, page } = await abrir(browser, width, { get: async () => ok(conexao()), put: async () => ok(conexao()) })
      await pronto(page)
      await cartao(page).getByRole('button', { name: 'Trocar a loja' }).click()
      assert.equal(await cartao(page).getByLabel('Código da loja no iFood').inputValue(), ID, 'trocar já traz o código atual')
      await foto(page, '11-trocar-a-loja', width)
      await context.close()
      console.log('ok  produção: Trocar a loja abre o formulário preenchido ' + sufixo)
    }

    // Trocar a loja com o formulário aberto e depois Desconectar: o erro do DELETE não vira erro do código.
    {
      const { context, page } = await abrir(browser, width, { get: async () => ok(conexao()), del: async () => erroApi(500, 'ERRO', GENERICA) })
      await pronto(page)
      await cartao(page).getByRole('button', { name: 'Trocar a loja' }).click()
      await cartao(page).getByRole('button', { name: 'Desconectar o iFood' }).click()
      await page.getByRole('dialog').getByRole('button', { name: 'Desconectar', exact: true }).click()
      await page.getByRole('dialog').waitFor({ state: 'detached' })
      await cartao(page).getByRole('alert').first().waitFor()
      assert.equal(await cartao(page).getByLabel('Código da loja no iFood').count(), 0, 'o formulário fecha ao abrir a confirmação')
      assert.equal(await cartao(page).locator('[aria-invalid="true"]').count(), 0, 'nenhum campo marcado como inválido')
      assert.match(await textoDoCartao(page), new RegExp(GENERICA), 'o erro aparece no lugar do erro do cartão')
      await context.close()
      console.log('ok  erro do DELETE com o formulário aberto não vai para o campo ' + sufixo)
    }
    {
      const { context, page } = await abrir(browser, width, { get: async () => ok(conexao()), del: async () => ok(conexao({ modo: 'desconectado', identificadorExterno: null })) })
      await pronto(page)
      await cartao(page).getByRole('button', { name: 'Trocar a loja' }).click()
      await cartao(page).getByRole('button', { name: 'Desconectar o iFood' }).click()
      await page.getByRole('dialog').getByRole('button', { name: 'Desconectar', exact: true }).click()
      await page.getByRole('dialog').waitFor({ state: 'detached' })
      assert.equal(await cartao(page).getByLabel('Código da loja no iFood').count(), 0, 'formulário fechado após desconectar')
      await context.close()
      console.log('ok  desconectar com o formulário aberto o fecha ' + sufixo)
    }

    // Desconectar: modal por modo (D-9); 200 sem mudar o estado e 404 com releitura falha ganham frase.
    {
      const { context, page } = await abrir(browser, width, {
        get: async () => ok(conexao({ modo: 'somenteConsulta' })),
        del: async () => ok(conexao({ modo: 'somenteConsulta' })),
      })
      await pronto(page)
      await cartao(page).getByRole('button', { name: 'Desconectar o iFood' }).click()
      const dialogo = page.getByRole('dialog')
      await dialogo.waitFor()
      assert.match(await dialogo.innerText(), /Sem pedido aberto, a conexão é desligada e o código fica livre/)
      await foto(page, '08-confirmar-desligar', width)
      await dialogo.getByRole('button', { name: 'Desconectar', exact: true }).click()
      await dialogo.waitFor({ state: 'detached' })
      await cartao(page).getByText('Ainda há pedido aberto do iFood. A conexão continua só para consulta.').waitFor()
      assert.equal(await focado(page), 'Desconectar o iFood', 'o foco volta ao cartão depois do modal')
      await context.close()
      console.log('ok  desconectar com 200 sem mudança mostra frase ' + sufixo)
    }
    {
      let n = 0
      const { context, page } = await abrir(browser, width, {
        get: async () => (n++ === 0 ? ok(conexao()) : erroApi(500, 'ERRO', GENERICA)),
        del: async () => erroApi(404, 'CONEXAO_NAO_ENCONTRADA', GENERICA),
      })
      await pronto(page)
      await cartao(page).getByRole('button', { name: 'Desconectar o iFood' }).click()
      await page.getByRole('dialog').getByRole('button', { name: 'Desconectar', exact: true }).click()
      await cartao(page).getByText(/Não conseguimos conferir o estado da conexão agora/).waitFor()
      await foto(page, '09-delete-404-sem-releitura', width)
      await context.close()
      console.log('ok  DELETE 404 com releitura falha mostra frase ' + sufixo)
    }

    // CONEXAO_ALTERADA: a frase não manda recarregar, a tela já releu.
    {
      let n = 0
      const { context, page } = await abrir(browser, width, {
        get: async () => ok(n++ === 0 ? null : conexao({ saude: 'falhando', falhasSeguidas: 1 })),
        put: async () => erroApi(409, 'CONEXAO_ALTERADA', GENERICA),
      })
      await pronto(page)
      await cartao(page).getByRole('button', { name: 'Vincular ao iFood' }).click()
      await cartao(page).getByLabel('Código da loja no iFood').fill(ID)
      await cartao(page).getByRole('button', { name: 'Vincular', exact: true }).click()
      await cartao(page).getByText('O último teste falhou (1 falha seguida).').waitFor()
      const texto = await textoDoCartao(page)
      assert.match(texto, /Conferimos de novo/)
      assert.ok(!/recarregue/i.test(texto), 'a frase não pede ação já feita (D-2)')
      await foto(page, '10-conexao-alterada', width)
      await context.close()
      console.log('ok  CONEXAO_ALTERADA sem "recarregue" ' + sufixo)
    }
  }
} finally {
  await browser.close()
  writeFileSync(join(pasta, 'indice.json'), JSON.stringify(indice, null, 2))
}
console.log('OK: cartão do iFood renderizado de verdade em 375 e 1280, HTTP controlado.')
