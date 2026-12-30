/* eslint-disable no-console */
// Prova da #2135 (Onda 0 do plano de UX do Balcão, #2130): o Balcão abre certo.
//
//   1  a tela abre SEM conversa selecionada (antes: a 34ª linha da massa, fora da lista visível), e
//      a sincronização da API nunca escolhe a primeira do servidor, que pode estar fora da fila;
//   2  abrir uma conversa pelo cartão leva o foco ao campo de mensagem no desktop (clique e teclado)
//      e não no celular, para não abrir o teclado sem pedido;
//   3  "Precisa de você" tem UMA decisão (`dominio/atencao.js`): o grupo "Aguardando
//      atendimento" conta os cartões dele, o modo API segue a pausa que o servidor manda e conversa encerrada ou bloqueada não
//      conta (a lista de cima nunca a mostra);
//   4  o controle da loja no celular (dentro de "Mais opções") tem alvo de 44 x 44 px e rótulo visível.
//
// Domínio e reducer rodam no node. As partes de tela precisam de Chromium: a prova compila a
// demonstração em uma pasta temporária e a serve pelo próprio roteiro, sem servidor de pé.
//
//   node ferramentas/prova-2135-balcao-abre-certo.mjs

import { registerHooks, createRequire } from 'node:module'
import assert from 'node:assert/strict'
import { mkdtempSync, readFileSync, readdirSync, statSync, rmSync } from 'node:fs'
import { tmpdir } from 'node:os'
import { join, resolve } from 'node:path'
import { abrirFilaInteira } from './apoio-fila.mjs'

registerHooks({
  resolve(especificador, contexto, proximo) {
    if (especificador.startsWith('.') && !/\.[a-z]+$/i.test(especificador)) {
      try { return proximo(especificador + '.js', contexto) } catch { /* cai no original */ }
    }
    return proximo(especificador, contexto)
  },
  // `fonteDados.js` lê `import.meta.env` do Vite; no node o modo API é fixo.
  load(url, contexto, proximo) {
    if (url.endsWith('/infra/fonteDados.js')) {
      return { format: 'module', shortCircuit: true, source: "export const FONTE_API = true\nexport const API_BASE = ''\n" }
    }
    return proximo(url, contexto)
  },
})

const { reducer, estadoInicial } = await import('../src/aplicacao/reducer.js')
const acao = await import('../src/aplicacao/acoes.js')
const { conversaDaApi } = await import('../src/infra/api/traducaoConversas.js')
const { motivoDePrecisar, precisaDeVoce, respostaAtrasada } = await import('../src/dominio/atencao.js')
const { contarPrecisaDeVoce } = await import('../src/dominio/grupoDaFila.js')
const { conversasDoBalcao, filaEmGrupos } = await import('../src/dominio/conversa.js')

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

const AGORA = Date.parse('2026-10-28T15:00:00Z')
const USUARIO = { id: 'u-1', nome: 'Thati' }
const minutosAtras = (min) => new Date(AGORA - min * 60000).toISOString()
const resumo = (id, extra = {}) => ({
  id, canal: 'WhatsApp', contatoNome: `Cliente ${id}`, contatoIdExterno: `55119${id}`, clienteId: null,
  situacao: 'Aberta', assumidaPorUsuarioId: null, naoLidas: 1, dentroDaJanela: true,
  ultimaMensagemEm: minutosAtras(30), ultimaMensagemTexto: 'oi', aguardaResposta: true,
  ultimaMensagemEntradaEm: minutosAtras(30), pedidoEmAndamentoId: null, ...extra,
})
const entrada = (id, texto, minutos = 30) => ({
  id, direcao: 'Entrada', texto, criadaEm: minutosAtras(minutos), status: 'Recebida',
})
const daApi = (id, texto, extra = {}) => conversaDaApi(resumo(id, extra), [entrada('m-' + id, texto)], USUARIO, AGORA)
const sincronizar = (estado, conversas) => reducer(estado, { tipo: acao.SINCRONIZAR_CONVERSAS, conversas })
const vazio = () => estadoInicial({ conversas: [], catalogo: { cardapio: [], janelas: [], canais: [] } })

// --- 1. Abre sem escolher por ela ------------------------------------------------------------
await confere('1. o estado inicial não seleciona conversa nenhuma, mesmo com a lista cheia', () => {
  const conversas = [daApi('c-1', 'oi?'), daApi('c-2', 'olá?')]
  const inicio = estadoInicial({ conversas, catalogo: { cardapio: [], janelas: [], canais: [] } })
  assert.equal(inicio.selecionadaId, null)
})

await confere('1. a primeira leitura da API não escolhe a primeira do servidor', () => {
  const lido = sincronizar(vazio(), [daApi('c-1', 'oi?'), daApi('c-2', 'olá?')])
  assert.equal(lido.conversas.length, 2)
  assert.equal(lido.selecionadaId, null)
})

await confere('1. a escolhida segue escolhida; se ela sai da lista, nenhuma fica escolhida', () => {
  const lido = sincronizar(vazio(), [daApi('c-1', 'oi?'), daApi('c-2', 'olá?')])
  const escolhida = { ...lido, selecionadaId: 'c-2' }
  assert.equal(sincronizar(escolhida, [daApi('c-1', 'oi?'), daApi('c-2', 'olá?')]).selecionadaId, 'c-2')
  assert.equal(sincronizar(escolhida, [daApi('c-1', 'oi?')]).selecionadaId, null)
})

// --- 3. Uma decisão só -----------------------------------------------------------------------
await confere('3. no modo API toda fala do cliente sem resposta além do prazo conta, assumida no servidor ou não', () => {
  // Pergunta ou não ("obrigada"), conversa aberta com o cliente esperando além do prazo sobe: ninguém responde sozinho.
  const aberta = daApi('c-3', 'Obrigada!', { situacao: 'Aberta' })
  assert.equal(aberta.pausaApi, false)
  assert.equal(motivoDePrecisar(aberta, AGORA, false)?.chave, 'esperando')
  assert.equal(motivoDePrecisar(aberta, AGORA, true)?.chave, 'esperando')
  assert.equal(respostaAtrasada(aberta, AGORA, true), true)
  // Ela assumiu no servidor: o silêncio também é dela, mesmo que o chamador não saiba.
  const assumida = daApi('c-4', 'Obrigada!', { situacao: 'Assumida', assumidaPorUsuarioId: USUARIO.id })
  assert.ok(assumida.pausaApi)
  assert.equal(motivoDePrecisar(assumida, AGORA, false)?.chave, 'esperando')
  assert.equal(respostaAtrasada(assumida, AGORA, false), true)
})

await confere('3. conversa encerrada ou bloqueada com passagem não conta: a lista de cima não a mostra', () => {
  const passada = { motivo: 'o cliente pediu uma pessoa', assumida: false }
  const base = { ...daApi('c-5', 'oi?'), passagem: passada }
  assert.equal(motivoDePrecisar(base, AGORA)?.chave, 'passagem')
  for (const fora of [{ estado: 'Encerrado' }, { bloqueio: { em: minutosAtras(1), motivo: 'x' } }]) {
    const conversa = { ...base, ...fora }
    assert.equal(precisaDeVoce(conversa, AGORA), false)
    assert.equal(contarPrecisaDeVoce([conversa], AGORA), 0)
  }
})

await confere('3. o contador é igual ao grupo "Aguardando atendimento" (#4068)', () => {
  const conversas = [
    { ...daApi('c-6', 'oi?'), passagem: { motivo: 'restrição', assumida: false } },
    { ...daApi('c-7', 'olá?'), estado: 'Encerrado', passagem: { motivo: 'restrição', assumida: false } },
    daApi('c-8', 'Obrigada!'),
    daApi('c-9', 'Tem lasanha sem lactose?'),
  ]
  const filtros = { busca: '', canais: [], ordenacao: 'urgencia', responsavel: 'todas' }
  const lista = filaEmGrupos(conversasDoBalcao(conversas, filtros), AGORA, filtros).aguardando
  assert.equal(contarPrecisaDeVoce(conversas, AGORA, {}, true, [], null), lista.length)
})

await confere('3. todo motivo de precisar aparece no cartão, de qualquer tom; o grupo já diz a vez (#4068)', () => {
  const cartao = readFileSync(new URL('../src/features/caixa-de-entrada/CartaoConversa.jsx', import.meta.url), 'utf8')
  assert.match(cartao, /if \(motivo && !\['passagem', 'esperando'\]\.includes\(motivo\.chave\)\) avisos\.push\(motivoResumido\(motivo\.chave\)\?\.texto \?\? motivo\.rotulo\)/)
  assert.doesNotMatch(cartao, /motivo\??\.tom/)
})

await confere('3. nenhum chamador de "Precisa de você" inventa a pausa com um `true` fixo', () => {
  const achados = []
  const ler = (pasta) => {
    for (const nome of readdirSync(pasta)) {
      const caminho = join(pasta, nome)
      if (statSync(caminho).isDirectory()) { ler(caminho); continue }
      if (!/\.(js|jsx)$/.test(nome)) continue
      const fonte = readFileSync(caminho, 'utf8')
      for (const m of fonte.matchAll(/\b(precisaDeVoce|motivoDePrecisar|motivoVisivel)\(\s*[^,()]+,\s*[^,()]+,\s*true\b/g)) {
        achados.push(`${caminho.split(/src[\\/]/)[1]}: ${m[0]}`)
      }
    }
  }
  ler(resolve(import.meta.dirname, '../src'))
  assert.deepEqual(achados, [])
})

// --- 2 e 4, e o contador na tela real --------------------------------------------------------
{
  const { chromium } = createRequire(import.meta.url)(process.env.PLAYWRIGHT_MODULE ?? 'playwright')
  const { build } = await import('vite')
  const pasta = mkdtempSync(join(tmpdir(), 'prova-2135-'))
  const raiz = resolve(import.meta.dirname, '..')
  await build({ root: raiz, logLevel: 'silent', define: { 'import.meta.env.VITE_FONTE_DADOS': JSON.stringify('demo') }, build: { outDir: pasta, emptyOutDir: true } })
  const html = readFileSync(join(pasta, 'index.html'), 'utf8')
  const ORIGEM = 'http://localhost:5199'
  const navegador = await chromium.launch({ headless: true })

  async function abrir({ largura, altura = 900, celular = false }) {
    const contexto = await navegador.newContext({
      viewport: { width: largura, height: altura }, serviceWorkers: 'block', reducedMotion: 'reduce',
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
    const erros = []
    pagina.on('pageerror', (erro) => erros.push(erro.message))
    await pagina.goto(`${ORIGEM}/#/m/atendimento`)
    await abrirFilaInteira(pagina)
    return { contexto, pagina, erros }
  }

  const cartoes = (pagina) => pagina.locator('button[aria-current]').filter({ has: pagina.locator('time') })
  // #4068, #4093: o que a atendente enxerga como "precisa de você" é o grupo em que o cartão está.
  const medirCartoes = (pagina) => pagina.evaluate(() => {
    const itens = [...document.querySelectorAll('button[aria-current]')].filter((b) => b.querySelector('time'))
    const grupoDe = (cartao) => {
      let linha = cartao.closest('[role="listitem"]')
      while (linha && !linha.querySelector('h3, button[aria-expanded]')) linha = linha.previousElementSibling
      return linha?.querySelector('h3, button[aria-expanded]').textContent.replace(/\s+/g, ' ').trim() ?? ''
    }
    return itens.map((b) => ({
      nome: b.querySelector('strong')?.textContent.trim() ?? '',
      selecionado: b.getAttribute('aria-current') === 'true',
      grupo: grupoDe(b),
      topo: Math.round(b.getBoundingClientRect().top + scrollY),
    }))
  })
  const campoComFoco = (pagina) => pagina.evaluate(() => {
    const ativo = document.activeElement
    return Boolean(ativo) && ativo.tagName === 'TEXTAREA' && ativo.labels?.[0]?.textContent === 'Mensagem para o cliente'
  })
  const numeroDoGrupo = async (pagina) => {
    const texto = await pagina.locator('h3').filter({ hasText: 'Aguardando atendimento' }).innerText()
    return Number(texto.match(/(\d+)\s*$/)?.[1])
  }

  try {
    await confere('1. desktop: abre sem conversa escolhida e convida a escolher', async () => {
      const { contexto, pagina } = await abrir({ largura: 1280, altura: 900 })
      const medidos = await medirCartoes(pagina)
      assert.ok(medidos.length > 20, 'a massa da demonstração precisa ter lista longa')
      const escolhidos = medidos.filter((c) => c.selecionado)
      assert.deepEqual(escolhidos.map((c) => c.nome), [], 'a tela abriu numa conversa que ela não escolheu')
      assert.equal(await pagina.getByText('Escolha uma conversa', { exact: true }).count(), 1)
      await contexto.close()
    })

    // O número e os cartões saem da mesma lista: aqui cai o cartão que não foi desenhado. O cruzamento com o contador é o do domínio, acima.
    await confere('3. desktop: o número de "Aguardando atendimento" é igual aos cartões do grupo', async () => {
      const { contexto, pagina } = await abrir({ largura: 1280, altura: 900 })
      const numero = await numeroDoGrupo(pagina)
      const medidos = await medirCartoes(pagina)
      const noGrupo = medidos.filter((c) => c.grupo.startsWith('Aguardando atendimento'))
      assert.ok(numero > 0)
      assert.ok(medidos.some((c) => !c.grupo.startsWith('Aguardando atendimento')), 'ao menos um cartão fica fora do grupo para a medida valer')
      assert.equal(noGrupo.length, numero, `grupo ${numero}, cartões ${noGrupo.length}: ${noGrupo.map((c) => c.nome).join(', ')}`)
      await contexto.close()
    })

    await confere('2. desktop: abrir pelo clique leva o foco ao campo de mensagem', async () => {
      const { contexto, pagina } = await abrir({ largura: 1280, altura: 900 })
      await cartoes(pagina).filter({ hasText: 'José Moretti' }).click()
      assert.equal(await campoComFoco(pagina), true, 'o foco ficou no cartão')
      await contexto.close()
    })

    await confere('2. desktop: abrir pelo teclado (Enter no cartão) leva o foco ao campo', async () => {
      const { contexto, pagina } = await abrir({ largura: 1280, altura: 900 })
      const cartao = cartoes(pagina).filter({ hasText: 'Heloísa Prado' })
      await cartao.focus()
      await pagina.keyboard.press('Enter')
      assert.equal(await campoComFoco(pagina), true, 'o foco ficou no cartão')
      await contexto.close()
    })

    await confere('2. desktop: clicar de novo na conversa já aberta devolve o foco ao campo', async () => {
      const { contexto, pagina } = await abrir({ largura: 1280, altura: 900 })
      const cartao = cartoes(pagina).filter({ hasText: 'José Moretti' })
      await cartao.click()
      await pagina.getByRole('heading', { level: 2 }).first().focus()
      await cartao.click()
      assert.equal(await campoComFoco(pagina), true)
      await contexto.close()
    })

    await confere('2. celular: abrir a conversa não põe o foco no campo (o teclado não abre sozinho)', async () => {
      const { contexto, pagina } = await abrir({ largura: 390, altura: 844, celular: true })
      await cartoes(pagina).filter({ hasText: 'José Moretti' }).tap()
      await pagina.getByRole('textbox', { name: 'Mensagem para o cliente' }).waitFor()
      assert.equal(await campoComFoco(pagina), false)
      await contexto.close()
    })

    // #3282: no celular o controle da loja saiu do topo e mora no "Mais opções".
    const abrirLojaDoMais = async (pagina) => {
      await pagina.getByRole('button', { name: 'Mais opções', exact: true }).tap()
      const loja = pagina.getByRole('menuitem', { name: /^Loja (aberta|fechada)$/ })
      await loja.waitFor()
      return loja
    }
    for (const largura of [390, 375]) {
      await confere(`4. celular ${largura}: controle da loja com alvo de 44 x 44 px e sem estourar a linha`, async () => {
        const { contexto, pagina } = await abrir({ largura, altura: 844, celular: true })
        const mais = await pagina.getByRole('button', { name: 'Mais opções', exact: true }).boundingBox()
        assert.ok(mais.x + mais.width <= largura, 'o botão Mais saiu da tela')
        const caixa = await (await abrirLojaDoMais(pagina)).boundingBox()
        assert.ok(caixa.width >= 44 && caixa.height >= 44, `alvo de ${Math.round(caixa.width)} x ${Math.round(caixa.height)} px`)
        const sobra = await pagina.evaluate(() => document.documentElement.scrollWidth - innerWidth)
        assert.ok(sobra <= 0, `a página passou ${sobra} px da largura`)
        await contexto.close()
      })
    }

    await confere('4. celular 390: o controle da loja diz o estado por escrito, e o nome acessível não muda', async () => {
      const { contexto, pagina } = await abrir({ largura: 390, altura: 844, celular: true })
      const loja = await abrirLojaDoMais(pagina)
      assert.equal((await loja.innerText()).trim(), 'Loja aberta')
      await contexto.close()
    })

    await confere('4. desktop: o controle da loja do trilho segue com o nome e o texto de antes', async () => {
      const { contexto, pagina } = await abrir({ largura: 1280, altura: 900 })
      const loja = pagina.locator('header label:has(input[role="switch"])') // #4069: interruptor
      assert.equal(await loja.count(), 1)
      assert.match((await loja.innerText()).trim(), /^Loja (aberta|fechada)$/)
      await contexto.close()
    })
  } finally {
    await navegador.close()
    rmSync(pasta, { recursive: true, force: true })
  }
}

console.log(`\n${passou} verificações passaram${falhas.length ? `, ${falhas.length} falharam` : ''}.`)
if (falhas.length) {
  falhas.forEach((f) => console.log('  - ' + f))
  process.exit(1)
}
