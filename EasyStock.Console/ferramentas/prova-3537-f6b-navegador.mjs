// #3537 F6b: a tela ligada ao que a #3538 entregou. O selo segue o `ehCliente` da busca; a comanda do link é descartada
// pelo DELETE (204, 403, 404 e 409) e a usada sai depois do pedido registrado, sem desfazer nem repetir o pedido se o
// descarte falhar; "Usar" de novo diz o que voltou. O "+" da linha indisponível é conferido na fonte: a tela só relê o
// cardápio ao carregar, e o rascunho restaurado já tira o que saiu. Em 1440 (descarte ok) e 390 (descarte falha).
import assert from 'node:assert/strict'
import { createRequire } from 'node:module'
import { mkdirSync, readFileSync } from 'node:fs'
import { resolve, join } from 'node:path'
const { chromium } = createRequire(import.meta.url)(process.env.PLAYWRIGHT_MODULE ?? 'playwright')
const URL_CONSOLE = process.env.CONSOLE_TEST_URL ?? 'http://localhost:5735'
const saida = resolve(import.meta.dirname, '../.build/3537')
mkdirSync(saida, { recursive: true })

const pessoa = { id: 'cli-0', revisao: 1, nome: 'Ana Paula', telefone: '+5511999990000', email: '', ativo: true }
// A busca e a lista dizem Lead; o detalhe não traz `ehCliente` e conta 3 pedidos.
const naBusca = { ...pessoa, orderCount: 3, ehCliente: false }
const endereco = { id: 'end-1', padrao: true, logradouro: 'Rua das Flores', numero: '100', bairro: 'Pinheiros', cidade: 'São Paulo', estado: 'SP', cep: '05422010' }
const conversa = () => ({ id: 'conv-cli-0', contatoNome: pessoa.nome, contatoIdExterno: pessoa.telefone.slice(1), clienteId: pessoa.id, vinculoRevisao: 1, canal: 'WhatsApp', situacao: 'Automatica', ultimaMensagemEm: new Date().toISOString(), naoLidas: 0, ultimaMensagemTexto: null })
const prato = (id, nome) => ({ id, nome, categoria: 'Salgados', precoCentavos: 1800, estoqueAtual: 5, disponivel: true, linha: 'paraServir' })
const cardapio = { itens: [prato('coxinha', 'Coxinha'), prato('empada', 'Empada')], porcoes: {} }
const comanda = (linkId, nome, cardapioItemId, qtd) => ({ linkId, nome, podeEditar: true, expiraEm: new Date(Date.now() + 3600000).toISOString(),
  selecao: [{ cardapioItemId, variacaoId: null, qtd, nome: cardapioItemId === 'coxinha' ? 'Coxinha' : 'Empada', observacao: null, preco: 18 }] })
const amanha = new Date(Date.now() + 86400000).toLocaleDateString('en-CA', { timeZone: 'America/Sao_Paulo' })
const PEDIDO = '11111111-2222-3333-4444-555555555555'

const falhas = []
const conferir = async (nome, fn) => { try { await fn() } catch (e) { falhas.push(`${nome}: ${e.message.split('\n')[0]}`) } }

await conferir('"+" da linha indisponível', () => {
  const fonte = readFileSync(resolve(import.meta.dirname, '../src/app/NovoPedidoJanela.jsx'), 'utf8')
  assert.match(fonte, /aria-label=\{`Somar um \$\{nomeDe\(l\.sku\)\}`\} disabled=\{fora\(l\)\}/)
})

const browser = await chromium.launch({ headless: true })
const erros = []
try {
  for (const [largura, altura, descarteDaUsada] of [[1440, 900, 204], [390, 844, 500]]) {
    const onde = (nome) => `${largura} ${nome}`
    const contexto = await browser.newContext({ viewport: { width: largura, height: altura }, locale: 'pt-BR', timezoneId: 'America/Sao_Paulo', reducedMotion: 'reduce' })
    await contexto.addInitScript(() => sessionStorage.setItem('easystok.sessao', JSON.stringify({ token: 'fixture-controlada', expiraEm: Date.now() + 3600000, empresa: { id: 'empresa', nome: 'Loja da comanda' }, usuario: { id: 'tatiana', nome: 'Atendente de teste' } })))
    let abertas = [comanda('k-usar', 'Comanda da Ana', 'coxinha', 2), comanda('k-204', 'Mesa 204', 'empada', 1),
      comanda('k-403', 'Mesa 403', 'empada', 1), comanda('k-404', 'Mesa 404', 'empada', 1), comanda('k-409', 'Mesa 409', 'empada', 1)]
    // O 409 recusa só a primeira vez: o roteiro consegue seguir mesmo quando a tela prende o Registrar.
    const respostas = { 'k-usar': [descarteDaUsada], 'k-204': [204], 'k-403': [403], 'k-404': [404], 'k-409': [409, 204] }
    const escritas = []
    let aberta = false
    let gerado = false
    await contexto.route('**/api/**', async (route) => {
      const req = route.request(), path = new URL(req.url()).pathname, metodo = req.method()
      if (!path.startsWith('/api/')) return route.continue()
      const ok = (data, extra = {}) => route.fulfill({ json: { data, ...extra } })
      const recusa = (status, message) => route.fulfill({ status, json: { error: { code: `HTTP_${status}`, message } } })
      if (path.endsWith('/marcar-lida')) return ok(null)
      if (path.endsWith('/simulacao')) return recusa(409, 'Simulação fora desta prova')
      if (metodo !== 'GET') escritas.push(`${metodo} ${path}`)
      if (metodo === 'POST' && path === '/api/atendimento/conversas/do-cliente') { aberta = true; return ok(conversa()) }
      if (metodo === 'DELETE' && path.includes('/comandas-cliente/')) {
        const linkId = path.split('/').at(-1)
        const status = respostas[linkId].length > 1 ? respostas[linkId].shift() : respostas[linkId][0]
        if (status !== 500) abertas = abertas.filter((c) => c.linkId !== linkId)
        if (status === 204) return route.fulfill({ status: 204 })
        return recusa(status, status === 409 ? 'Esta comanda já foi enviada e não pode ser descartada.' : 'Falha controlada')
      }
      if (metodo === 'POST' && path === '/api/atendimento/conversas/conv-cli-0/pedido') { gerado = true; return ok({ pedidoId: PEDIDO, enviadoAoCliente: false, cobranca: null }) }
      if (metodo === 'POST' && path === `/api/pedidos/${PEDIDO}/recibo-cliente`) return ok({ situacao: 'enviado', pdfEnviado: true })
      if (metodo !== 'GET') return recusa(500, 'Escrita fora desta prova')
      if (path.endsWith('/comandas-cliente')) return ok(abertas)
      if (path === '/api/auth/me/modulos') return ok({ modulos: ['atendimento', 'cadastros'].map((id) => ({ id, liberado: true })), acoes: { verPedidos: true, atenderConversas: true } })
      if (path === '/api/clientes') return ok([naBusca], { meta: { total: 1, totalCount: 1 } })
      if (path === '/api/clientes/buscar') return ok([naBusca])
      if (path === '/api/pedidos') return ok([], { meta: { total: 0, totalCount: 0 } })
      if (path === '/api/clientes/cli-0') return ok({ cliente: { ...pessoa, orderCount: 3, ehCliente: null }, enderecos: [endereco], alteracoes: [] })
      if (path === '/api/atendimento/conversas') return ok(aberta ? [conversa()] : [])
      if (path.endsWith('/mensagens')) return ok([])
      // Gerado o pedido, a releitura falha: a tela fica com o número que o POST devolveu.
      if (path.endsWith('/pedido')) return gerado ? recusa(503, 'Releitura fora desta prova') : ok(null)
      if (path.endsWith('/dossie')) return ok({ cliente: pessoa, enderecos: [endereco], totalPedidos: 3, notas: [], tags: [] })
      if (path === '/api/atendimento/configuracao') return ok({ slaRespostaMinutos: 5 })
      if (path === '/api/atendimento/agenda') return ok({ lojaDisponivel: true, dias: [] })
      if (path === '/api/atendimento/comanda/cardapio') return ok(cardapio)
      if (path === '/api/atendimento/comanda/janelas') return ok({ lojaDisponivel: true, janelas: [{ janelaId: 'jan-1', data: amanha, horaInicio: '10:00:00', horaFim: '12:00:00', label: 'Manhã', vagasRestantes: 3, capacidade: 3 }] })
      if (path === '/api/notificacoes/badge') return ok({ count: 0 })
      return ok([])
    })
    const page = await contexto.newPage()
    page.setDefaultTimeout(30000)
    page.on('pageerror', (e) => erros.push(e.message))
    const janela = page.getByRole('region', { name: 'Novo pedido de Ana Paula', exact: true })
    const abrir = async () => {
      await page.getByRole('button', { name: 'Novo pedido', exact: true }).click()
      const escolha = page.getByRole('region', { name: 'Novo pedido', exact: true })
      await escolha.getByRole('combobox', { name: 'Buscar cliente' }).fill('ana')
      await escolha.getByRole('option', { name: /LD · Ana Paula/ }).click()
      await janela.waitFor()
    }
    const secao = (nome) => janela.getByRole('region', { name: 'Comanda aberta do cliente' }).filter({ hasText: nome })
    const descartar = async (nome) => {
      await secao(nome).getByRole('button', { name: 'Descartar comanda', exact: true }).click()
      await secao(nome).getByRole('button', { name: 'Confirmar descarte da comanda' }).click()
    }
    const some = (nome) => secao(nome).waitFor({ state: 'detached', timeout: 8000 })
    const diz = (texto) => janela.getByText(texto).first().waitFor({ timeout: 8000 })
    const coxinhas = janela.getByRole('region', { name: 'Pedido', exact: true }).getByRole('textbox', { name: 'Unidades de Coxinha', exact: true })

    await page.goto(`${URL_CONSOLE}/#/m/cadastros/pedidos`, { timeout: 120000 })
    await abrir()

    await conferir(onde('selo do topo'), async () => {
      const selo = janela.getByRole('region', { name: 'Cliente do pedido' }).locator('p', { hasText: 'Ana Paula' }).locator('span').first()
      await selo.waitFor({ timeout: 15000 })
      await page.waitForTimeout(600)
      assert.equal(await selo.innerText(), 'LD', 'o selo segue o ehCliente da busca, não a contagem do detalhe')
    })

    await secao('Mesa 409').waitFor()
    await descartar('Mesa 204')
    await conferir(onde('descarte 204'), () => some('Mesa 204'))
    await descartar('Mesa 404')
    await conferir(onde('descarte 404 já não existe'), () => some('Mesa 404'))
    await descartar('Mesa 403')
    await conferir(onde('descarte 403 avisa sem prender'), async () => { await some('Mesa 403'); await diz(/Sem permissão para descartar a comanda/) })
    await descartar('Mesa 409')
    await conferir(onde('descarte 409 avisa sem prender'), async () => { await some('Mesa 409'); await diz(/já tinha sido enviada/) })
    for (const nome of ['Mesa 404', 'Mesa 403', 'Mesa 409']) {
      if (await secao(nome).count()) await secao(nome).getByRole('button', { name: /^(Confirmar descarte da comanda|Descartar comanda)$/ }).click()
      if (await secao(nome).count()) await secao(nome).getByRole('button', { name: 'Usar esta comanda' }).click()
    }

    // Usar, tirar uma unidade, fechar, reabrir e usar de novo: o que volta é dito.
    await secao('Comanda da Ana').getByRole('button', { name: 'Usar esta comanda' }).click()
    await coxinhas.waitFor()
    await janela.getByRole('region', { name: 'Pedido', exact: true }).getByRole('button', { name: 'Tirar um Coxinha' }).click()
    assert.equal(await coxinhas.inputValue(), '1')
    await janela.getByRole('button', { name: /^← Voltar para / }).click()
    await janela.waitFor({ state: 'detached' })
    assert.equal(escritas.filter((e) => e.includes('k-usar')).length, 0, 'sem pedido registrado, a comanda usada fica no link')
    await abrir()
    await coxinhas.waitFor()
    await secao('Comanda da Ana').getByRole('button', { name: 'Usar esta comanda' }).click()
    await conferir(onde('"Usar" diz o que voltou'), () => diz(/Entrou agora da comanda: 1× Coxinha/))
    assert.equal(await coxinhas.inputValue(), '2')

    await janela.getByRole('combobox', { name: 'Dia e horário' }).selectOption({ index: 1 })
    await janela.getByRole('radiogroup', { name: 'Meio de pagamento' }).getByText(/Maquininha/i).first().click()
    await janela.getByRole('button', { name: 'Registrar pedido' }).click()
    const sucesso = page.getByRole('region', { name: 'Pedido registrado', exact: true })
    await sucesso.waitFor()
    await sucesso.getByText(/Recibo enviado ao cliente/).waitFor()

    await conferir(onde('comanda usada sai depois do pedido'), async () => {
      await page.waitForTimeout(1500)
      const doPedido = escritas.indexOf('POST /api/atendimento/conversas/conv-cli-0/pedido')
      const doDescarte = escritas.indexOf('DELETE /api/atendimento/conversas/conv-cli-0/comandas-cliente/k-usar')
      assert.ok(doDescarte > doPedido, `DELETE depois do POST (${JSON.stringify(escritas)})`)
      assert.equal(escritas.filter((e) => e.includes('k-usar')).length, 1)
    })
    const aviso = sucesso.locator('[data-aviso-comanda]')
    if (descarteDaUsada === 204) await conferir(onde('descarte ok não avisa'), async () => assert.equal(await aviso.count(), 0))
    else {
      await conferir(onde('falha no descarte avisa'), async () => {
        await aviso.waitFor({ timeout: 8000 })
        assert.match(await aviso.innerText(), /Pedido registrado\. A comanda usada não foi descartada/)
        assert.equal(await sucesso.getByRole('button', { name: 'Concluir' }).isEnabled(), true)
      })
    }
    assert.equal(escritas.filter((e) => e.endsWith('/conv-cli-0/pedido')).length, 1, 'um pedido só')
    await page.screenshot({ path: join(saida, `f6b-${largura}.png`) })
    await contexto.close()
  }
  assert.deepEqual(erros, [])
  assert.deepEqual(falhas, [])
  console.log('ok prova-3537-f6b-navegador: selo pela busca, descarte da comanda (204, 403, 404, 409), usada sai depois do pedido e "Usar" diz o que voltou, 1440 e 390')
} finally { await browser.close() }
