// #3537 F8b: o "Novo pedido" só afirma o que é verdade (P1-4 a P1-7, P2-2, P2-3 e P2-6 da crítica). Sem cliente nada fica
// "carregando"; com celular na tela não há "não será avisada"; "Alterar" e o Registrar bloqueado levam ao campo; "Pago
// agora" toma o lugar da forma de pagamento sem mudar o POST; "Calculando…" só com cálculo no ar; "Ver na cozinha" usa
// a cor da marca e a altura de toque. HTTP controlado, em 390 e 1440.
import assert from 'node:assert/strict'
import { createRequire } from 'node:module'
import { mkdirSync, writeFileSync } from 'node:fs'
import { resolve, join } from 'node:path'
import { escolherJanela } from './apoio-3537-janela.mjs'
const { chromium } = createRequire(import.meta.url)(process.env.PLAYWRIGHT_MODULE ?? 'playwright')
const URL_CONSOLE = process.env.CONSOLE_TEST_URL ?? 'http://localhost:5735'
const saida = resolve(import.meta.dirname, '../.build/3537')
mkdirSync(saida, { recursive: true })

const ANA = { id: 'cli-0', revisao: 1, nome: 'Ana Paula', telefone: '+5511999990000', email: '', ativo: true, orderCount: 0 }
const endereco = { id: 'end-1', padrao: true, logradouro: 'Rua das Flores', numero: '100', bairro: 'Pinheiros', cidade: 'São Paulo', estado: 'SP', cep: '05422010' }
const prato = (id, nome) => ({ id, nome, categoria: 'Salgados', precoCentavos: 1800, estoqueAtual: 9, disponivel: true, linha: 'paraServir' })
const cardapio = { itens: ['Coxinha', 'Empada', 'Quibe', 'Esfiha'].map((n) => prato(n.toLowerCase(), n)), porcoes: {} }
const comanda = { linkId: 'k-1', nome: 'Mesa da Ana', podeEditar: true, expiraEm: new Date(Date.now() + 3600000).toISOString(),
  selecao: [{ cardapioItemId: 'coxinha', variacaoId: null, qtd: 2, nome: 'Coxinha', observacao: null, preco: 18 }] }
const amanha = new Date(Date.now() + 86400000).toLocaleDateString('en-CA', { timeZone: 'America/Sao_Paulo' })
const janelaDeEntrega = { janelaId: 'jan-1', data: amanha, horaInicio: '10:00:00', horaFim: '12:00:00', label: 'Manhã', vagasRestantes: 3, capacidade: 3 }
const FORMAS = [{ id: 'm1', codigo: 'debito', nome: 'Cartão de débito', ativo: true }, { id: 'm2', codigo: 'dinheiro', nome: 'Dinheiro', ativo: true }]
const PEDIDO = '11111111-2222-3333-4444-555555555555'
const SEM_AVISO = 'A cliente não será avisada: falta o celular'

const falhas = []
const erros = []
const conferir = async (nome, fn) => { try { await fn() } catch (e) { falhas.push(`${nome}: ${e.message.split('\n').slice(0, 4).join(' ').slice(0, 240)}`) } }

const browser = await chromium.launch({ headless: true })

// `telefoneNaConversa` é o dossiê e o número do canal; `telefoneNoCadastro` é o detalhe do cliente lido no topo.
async function abrir(largura, altura, { telefoneNaConversa = true, telefoneNoCadastro = true } = {}) {
  const toque = largura < 500
  const contexto = await browser.newContext({ viewport: { width: largura, height: altura }, isMobile: toque, hasTouch: toque, locale: 'pt-BR', timezoneId: 'America/Sao_Paulo', reducedMotion: 'reduce', colorScheme: 'light' })
  await contexto.addInitScript(() => sessionStorage.setItem('easystok.sessao', JSON.stringify({ token: 'fixture-controlada', expiraEm: Date.now() + 3600000, empresa: { id: 'empresa', nome: 'Loja da verdade' }, usuario: { id: 'tatiana', nome: 'Atendente de teste' } })))
  const semNumero = { ...ANA, telefone: null }
  const cadastrado = telefoneNoCadastro ? ANA : semNumero
  const noDossie = telefoneNaConversa ? ANA : semNumero
  const conversa = () => ({ id: 'conv-cli-0', contatoNome: ANA.nome, contatoIdExterno: telefoneNaConversa ? ANA.telefone.slice(1) : 'visita-do-site', clienteId: ANA.id, vinculoRevisao: 1, canal: telefoneNaConversa ? 'WhatsApp' : 'Chat', situacao: 'Automatica', ultimaMensagemEm: new Date().toISOString(), naoLidas: 0, ultimaMensagemTexto: null })
  // `simulacao`: 'ok', 'recusa', 'combinar' ou 'segurada' (fica no ar até `soltar()`).
  const mock = { simulacao: 'ok', soltar: null, corpos: [] }
  let abertas = [comanda], aberta = false, gerado = false
  await contexto.route('**/api/**', async (route) => {
    const req = route.request(), url = new URL(req.url()), path = url.pathname, metodo = req.method()
    if (!path.startsWith('/api/')) return route.continue()
    const ok = (data, extra = {}) => route.fulfill({ json: { data, ...extra } })
    const recusa = (status, message) => route.fulfill({ status, json: { error: { code: `HTTP_${status}`, message } } })
    if (path.endsWith('/marcar-lida')) return ok(null)
    if (path.endsWith('/simulacao')) {
      if (mock.simulacao === 'recusa') return recusa(409, 'Simulação recusada nesta prova')
      if (mock.simulacao === 'segurada') await new Promise((r) => { mock.soltar = r })
      const combinar = mock.simulacao === 'combinar'
      return ok({ frete: combinar ? null : 8, total: combinar ? 72 : 80, freteACombinar: combinar }).catch(() => {})
    }
    if (metodo === 'POST' && path === '/api/atendimento/conversas/do-cliente') { aberta = true; return ok(conversa()) }
    if (metodo === 'DELETE' && path.includes('/comandas-cliente/')) { abertas = []; return route.fulfill({ status: 204 }) }
    if (metodo === 'POST' && path === '/api/atendimento/conversas/conv-cli-0/pedido') { mock.corpos.push(req.postDataJSON()); gerado = true; return ok({ pedidoId: PEDIDO, enviadoAoCliente: false, cobranca: null }) }
    if (metodo !== 'GET') return recusa(500, 'Escrita fora desta prova')
    if (path.endsWith('/comandas-cliente')) return ok(abertas)
    if (path === '/api/auth/me/modulos') return ok({ modulos: ['atendimento', 'cadastros'].map((id) => ({ id, liberado: true })), acoes: { verPedidos: true, atenderConversas: true } })
    if (path === '/api/clientes') return ok([ANA], { meta: { total: 1, totalCount: 1 } })
    if (path === '/api/clientes/buscar') {
      if (url.search.includes('qqqq')) return recusa(500, 'A busca falhou nesta prova')
      return ok(url.search.includes('zzzz') ? [] : [ANA])
    }
    if (path === '/api/pedidos') return ok([], { meta: { total: 0, totalCount: 0 } })
    if (path === '/api/clientes/cli-0') return ok({ cliente: cadastrado, enderecos: [endereco], alteracoes: [] })
    if (path === '/api/atendimento/conversas') return ok(aberta ? [conversa()] : [])
    if (path.endsWith('/mensagens')) return ok([])
    if (path.endsWith('/pedido')) return gerado ? recusa(503, 'Releitura fora desta prova') : ok(null)
    if (path.endsWith('/dossie')) return ok({ cliente: noDossie, enderecos: [endereco], totalPedidos: 0, notas: [], tags: [] })
    if (path === '/api/cadastros/metodos-pagamento') return ok(FORMAS)
    if (path === '/api/atendimento/configuracao') return ok({ slaRespostaMinutos: 5 })
    if (path === '/api/atendimento/agenda') return ok({ lojaDisponivel: true, dias: [] })
    if (path === '/api/atendimento/comanda/cardapio') return ok(cardapio)
    if (path === '/api/atendimento/comanda/janelas') return ok({ lojaDisponivel: true, janelas: [janelaDeEntrega] })
    if (path === '/api/notificacoes/badge') return ok({ count: 0 })
    return ok([])
  })
  const page = await contexto.newPage()
  page.setDefaultTimeout(8000)
  page.on('pageerror', (e) => erros.push(e.message))
  const tocar = (alvo, opcoes) => (toque ? alvo.tap(opcoes) : alvo.click(opcoes))
  await page.goto(`${URL_CONSOLE}/#/m/cadastros/pedidos`, { timeout: 120000 })
  const novo = page.getByRole('button', { name: 'Novo pedido', exact: true })
  await novo.waitFor({ timeout: 90000 })
  await tocar(novo)
  const escolha = page.getByRole('region', { name: 'Novo pedido', exact: true })
  const combo = escolha.getByRole('combobox', { name: 'Buscar cliente' })
  await combo.waitFor()
  return { contexto, page, mock, tocar, toque, escolha, combo }
}

async function escolherAna({ page, tocar, escolha, combo }) {
  await combo.fill('ana')
  await tocar(escolha.getByRole('option', { name: /Ana Paula/ }))
  const janela = page.getByRole('region', { name: 'Novo pedido de Ana Paula', exact: true })
  await janela.waitFor()
  const menu = janela.getByRole('region', { name: 'Cardápio do dia', exact: true })
  await menu.getByRole('searchbox', { name: 'Buscar no cardápio' }).waitFor({ timeout: 30000 })
  return {
    janela, menu,
    entrega: janela.getByRole('region', { name: 'Entrega e pagamento', exact: true }),
    resumo: janela.getByRole('complementary', { name: 'Resumo do pedido' }),
    somar: (nome) => tocar(menu.getByRole('button', { name: new RegExp(`^Somar ${nome}`) }).first()),
  }
}

// Valor de uma linha da conferência.
const linhaDoResumo = (janela, rotulo) => janela.evaluate((d, rotulo) => {
  const dt = [...d.querySelectorAll('[aria-label="Resumo do pedido"] dt')].find((e) => e.textContent.trim() === rotulo)
  return dt?.parentElement.querySelector('dd')?.textContent.trim() ?? null
}, rotulo)
const esperarLinha = async (page, janela, rotulo, esperado) => {
  let visto
  for (let i = 0; i < 40; i++) {
    visto = await linhaDoResumo(janela, rotulo)
    if (esperado.test(visto ?? '')) return
    await page.waitForTimeout(100)
  }
  assert.fail(`linha ${rotulo}: "${visto}" não casa ${esperado}`)
}
// Leva a área que rola a um ponto (0 é o topo, 1 é o fim), para o salto até o campo ter de onde partir.
const rolar = (janela, fracao) => janela.evaluate((dialogo, fracao) => {
  let area = dialogo.querySelector('[aria-label="Resumo do pedido"]')
  while (area.parentElement !== dialogo) area = area.parentElement
  area.scrollTop = (area.scrollHeight - area.clientHeight) * fracao
}, fracao)
// O foco está no alvo e o começo dele está na tela, sem nada por cima.
const levouAte = async (page, alvo) => {
  await page.waitForTimeout(150)
  const visto = await alvo.evaluate((e) => {
    const r = e.getBoundingClientRect()
    const ponto = document.elementFromPoint(r.left + Math.min(r.width / 2, 100), r.top + Math.min(r.height / 2, 20))
    const quem = document.activeElement
    return { focado: quem === e, naTela: r.top >= 0 && r.top < innerHeight && Boolean(ponto) && e.contains(ponto), foco: `${quem?.tagName} ${quem?.getAttribute('aria-label') ?? quem?.getAttribute('name') ?? ''}`.trim(), topo: Math.round(r.top) }
  })
  assert.ok(visto.focado && visto.naTela, JSON.stringify(visto))
}

const corpos = {}
try {
  for (const [largura, altura] of [[390, 844], [1440, 900]]) {
    const onde = (nome) => `${largura} ${nome}`
    const tela = await abrir(largura, altura)
    const { contexto, page, mock, tocar, toque, escolha, combo } = tela
    const foto = (nome) => page.screenshot({ path: join(saida, `f8b-${largura}-${nome}.png`) })
    const carregando = () => escolha.getByText('Carregando o cadastro…').count()

    // P1-4: sem cliente não há cadastro sendo lido.
    await conferir(onde('P1-4 sem cliente'), async () => assert.equal(await carregando(), 0))
    await combo.fill('zzzz')
    await escolha.getByText('Nenhum cliente ativo com esta busca.').waitFor()
    await conferir(onde('P1-4 busca sem resultado'), async () => assert.equal(await carregando(), 0))
    await combo.fill('qqqq')
    await escolha.getByRole('alert').first().waitFor()
    await foto('sem-cliente')
    await conferir(onde('P1-4 erro de busca'), async () => assert.equal(await carregando(), 0))

    const { janela, menu, entrega, resumo, somar } = await escolherAna(tela)
    await conferir(onde('P1-4 com cliente o cadastro aparece'), () => janela.getByRole('textbox', { name: 'Telefone do cadastro' }).waitFor())
    const registrar = janela.getByRole('button', { name: /^Registrar/ })
    // Registrar parado: o toque não gera nada, só leva ao que falta.
    const tocarParado = async () => { await rolar(janela, 1); await tocar(registrar, { force: true }) }
    const alterar = async (linha) => { await rolar(janela, 1); await tocar(resumo.getByRole('button', { name: `Alterar ${linha}`, exact: true })) }

    // P2-2: sem item não há cálculo.
    await conferir(onde('P2-2 sem itens'), () => esperarLinha(page, janela, 'Frete', /^Depois dos itens e da janela$/))

    // P2-3: comanda pendente e carrinho vazio têm destino.
    const comandaAberta = janela.getByRole('region', { name: 'Comanda aberta do cliente' })
    await comandaAberta.waitFor()
    await conferir(onde('P2-3 comanda pendente'), async () => { await tocarParado(); await levouAte(page, comandaAberta) })
    await tocar(comandaAberta.getByRole('button', { name: 'Descartar comanda', exact: true }))
    await tocar(comandaAberta.getByRole('button', { name: 'Confirmar descarte da comanda' }))
    await comandaAberta.waitFor({ state: 'detached' })
    await janela.getByText('Some ao menos um item').first().waitFor()
    await conferir(onde('P2-3 sem itens'), async () => { await tocarParado(); await levouAte(page, menu) })

    await somar('Coxinha')
    await somar('Empada')
    await conferir(onde('P2-2 itens sem janela'), () => esperarLinha(page, janela, 'Frete', /^Depois dos itens e da janela$/))

    // P2-2: com o pedido no ar, "Calculando…"; respondido, o valor; recusado, nada de promessa.
    mock.simulacao = 'segurada'
    await escolherJanela(entrega)
    await conferir(onde('P2-2 cálculo no ar'), () => esperarLinha(page, janela, 'Frete', /^Calculando…$/))
    for (let i = 0; i < 50 && !mock.soltar; i++) await page.waitForTimeout(100)
    mock.simulacao = 'ok'
    mock.soltar?.()
    await conferir(onde('P2-2 cálculo respondido'), () => esperarLinha(page, janela, 'Frete', /8,00/))
    await conferir(onde('P1-6 frete sem campo não tem Alterar'), async () => assert.equal(await resumo.getByRole('button', { name: 'Alterar frete' }).count(), 0))
    mock.simulacao = 'recusa'
    await somar('Quibe')
    await conferir(onde('P2-2 cálculo recusado'), () => esperarLinha(page, janela, 'Frete', /^Não calculado$/))

    // P1-6: cada "Alterar" leva ao campo.
    mock.simulacao = 'combinar'
    await somar('Esfiha')
    await esperarLinha(page, janela, 'Frete', /Falta combinar/)
    await conferir(onde('P1-6 endereço'), async () => { await alterar('endereço'); await levouAte(page, janela.locator('input[name="endereco-do-pedido"]:checked')) })
    await conferir(onde('P1-6 janela'), async () => { await alterar('janela de entrega'); await levouAte(page, entrega.locator('input[type="date"]')) })
    await conferir(onde('P1-6 pagamento'), async () => { await alterar('pagamento'); await levouAte(page, entrega.getByRole('radiogroup', { name: 'Meio de pagamento' }).locator('[tabindex="0"]')) })
    const frete = entrega.getByLabel(/^Frete combinado/).first()
    await conferir(onde('P1-6 frete'), async () => { await alterar('frete'); await levouAte(page, frete) })
    await foto('alterar-frete')
    await frete.fill('10,00')
    await frete.blur()
    await esperarLinha(page, janela, 'Frete', /10,00/)

    // P1-7: no 390 nenhum meio foi escolhido; no 1440 o link foi. O POST tem de sair igual nos dois.
    const meios = entrega.getByRole('radiogroup', { name: 'Meio de pagamento' })
    if (!toque) await tocar(meios.getByRole('radio', { name: /link/i }).first())
    const pagoAgora = entrega.getByRole('checkbox', { name: /Pago agora/ })
    await pagoAgora.check()
    await conferir(onde('P1-7 no lugar da forma'), async () => {
      assert.equal(await meios.count(), 0, 'a forma de pagamento segue na tela')
      assert.equal(await entrega.getByText(/Link de pagamento|Maquininha/i).count(), 0)
      assert.equal(await entrega.getByRole('heading', { name: 'Forma de pagamento' }).count(), 0)
      assert.equal(await entrega.getByLabel('Como recebeu').count(), 1)
    })
    await conferir(onde('P1-7 não exige o campo escondido'), async () => {
      await janela.getByText('Escolha como recebeu o pagamento').first().waitFor()
      assert.equal(await janela.getByText('Escolha a forma de pagamento').count(), 0)
    })
    await conferir(onde('P1-7 conferência sem forma'), () => esperarLinha(page, janela, 'Pagamento', /^Falta dizer como recebeu$/))
    await conferir(onde('P1-6 pagamento no Pago agora'), async () => { await alterar('pagamento'); await levouAte(page, entrega.getByLabel('Como recebeu')) })
    await conferir(onde('P2-3 como recebeu'), async () => { await tocarParado(); await levouAte(page, entrega.getByLabel('Como recebeu')) })
    await entrega.getByLabel('Como recebeu').selectOption('debito')
    await conferir(onde('P1-7 conferência com a forma'), () => esperarLinha(page, janela, 'Pagamento', /^Pago agora · Cartão de débito$/))
    await foto('pago-agora')
    await pagoAgora.uncheck()
    await conferir(onde('P1-7 desmarcar devolve a forma'), async () => {
      assert.equal(await meios.count(), 1)
      assert.equal(await entrega.getByLabel('Como recebeu').count(), 0)
      await esperarLinha(page, janela, 'Pagamento', toque ? /^Falta escolher o pagamento$/ : /link/i)
    })
    await pagoAgora.check()
    assert.equal(mock.corpos.length, 0, 'bloqueado não gera')

    // P2-6: o pedido sai e o link do sucesso segue o padrão da casa.
    await conferir(onde('P1-7 gera sem forma escondida e P2-6'), async () => {
      await tocar(janela.getByRole('button', { name: 'Registrar e receber' }))
      const sucesso = page.getByRole('region', { name: 'Pedido registrado', exact: true })
      await sucesso.waitFor()
      corpos[largura] = mock.corpos[0]
      const link = sucesso.getByRole('link', { name: 'Ver na cozinha' })
      await link.scrollIntoViewIfNeeded()
      await foto('sucesso')
      const visto = await link.evaluate((a) => {
        const amostra = a.closest('dialog, [data-area-do-pedido]').appendChild(document.createElement('span'))
        amostra.style.color = 'var(--marca)'
        const marca = getComputedStyle(amostra).color
        amostra.remove()
        return { cor: getComputedStyle(a).color, marca, altura: Math.round(a.getBoundingClientRect().height) }
      })
      assert.equal(visto.cor, visto.marca, JSON.stringify(visto))
      assert.ok(visto.altura >= (largura === 390 ? 44 : 36), `link com ${visto.altura} px`)
    })
    await contexto.close()

    // P1-5: nada de "não será avisada" com o celular na tela ou no cadastro.
    {
      const outra = await abrir(largura, altura, { telefoneNaConversa: false, telefoneNoCadastro: false })
      const { janela, entrega } = await escolherAna(outra)
      const avisar = entrega.getByRole('checkbox', { name: /^Avisar / })
      await conferir(onde('P1-5 sem celular avisa'), async () => {
        await entrega.getByText(SEM_AVISO).waitFor()
        assert.equal(await avisar.isDisabled(), true)
      })
      await janela.getByRole('textbox', { name: 'Telefone do cadastro' }).fill('(11) 98888-7777')
      await conferir(onde('P1-5 celular digitado'), async () => {
        await outra.page.waitForTimeout(150)
        assert.equal(await avisar.isChecked() && await avisar.isEnabled(), true, 'a caixa não ficou marcada')
        assert.equal(await entrega.getByText(SEM_AVISO).count(), 0, 'aviso junto da caixa marcada')
        assert.equal(await entrega.getByRole('textbox', { name: 'Celular com DDD', exact: true }).count(), 0, 'segundo campo de celular')
      })
      await avisar.scrollIntoViewIfNeeded()
      await outra.page.screenshot({ path: join(saida, `f8b-${largura}-celular.png`) })
      await outra.contexto.close()
    }
    {
      const outra = await abrir(largura, altura, { telefoneNaConversa: false })
      const { janela, entrega } = await escolherAna(outra)
      await conferir(onde('P1-5 celular só no cadastro'), async () => {
        const campo = janela.getByRole('textbox', { name: 'Telefone do cadastro' })
        await campo.waitFor()
        assert.match(await campo.inputValue(), /99999/)
        await outra.page.waitForTimeout(300)
        assert.equal(await entrega.getByRole('checkbox', { name: /^Avisar Ana Paula/ }).isEnabled(), true)
        assert.equal(await entrega.getByText(SEM_AVISO).count(), 0)
        assert.equal(await entrega.getByRole('textbox', { name: 'Celular com DDD', exact: true }).count(), 0)
      })
      await outra.contexto.close()
    }
  }

  // Regra do dono: o Pago agora vai igual para a API, com meio escolhido antes ou sem nenhum.
  await conferir('P1-7 o mesmo POST nos dois', () => {
    assert.ok(corpos[390] && corpos[1440], `corpos: ${JSON.stringify(corpos)}`)
    assert.deepEqual(corpos[390], corpos[1440])
    assert.match(corpos[390].forma, /entrega/i)
    assert.equal(corpos[390].observacoes, undefined)
    console.log(`POST do Pago agora: ${JSON.stringify(corpos[390])}`)
  })

  writeFileSync(join(saida, 'f8b-falhas.json'), JSON.stringify(falhas, null, 1))
  assert.deepEqual(erros, [], 'erros de página')
  assert.deepEqual(falhas, [])
  console.log('ok prova-3537-f8b-navegador: carregando, aviso, Alterar, bloqueio, Pago agora, frete e link, em 390 e 1440')
} finally { await browser.close() }
