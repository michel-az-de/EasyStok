/* eslint-disable no-console */
// #4043: Novo endereço com busca de CEP ou rua, no Chromium, com componentes reais e HTTP controlado (como a 2495).
// Tiles do OpenStreetMap servidos por um PNG local. Prints em .build/4043 em 1280 claro, 1280 escuro e 390 claro.
import assert from 'node:assert/strict'
import { createRequire } from 'node:module'
import { mkdirSync, writeFileSync } from 'node:fs'
import { resolve } from 'node:path'
import { crc32, deflateSync } from 'node:zlib'
const { chromium } = createRequire(import.meta.url)(process.env.PLAYWRIGHT_MODULE ?? 'playwright')

const raiz = resolve(import.meta.dirname, '../.build/4043')
const nomeDaVariante = process.env.VARIANTE_4043 ?? '1280-claro'
const pastaDaVariante = resolve(raiz, nomeDaVariante)
const pasta = resolve(pastaDaVariante, 'cadastros-ficha')
mkdirSync(pasta, { recursive: true })
writeFileSync(resolve(pasta, 'index.html'), '<html lang="pt-BR"><meta charset="UTF-8"><meta name="viewport" content="width=device-width,initial-scale=1"><div id="root"></div><script type="module" src="./cena.jsx"></script></html>')
writeFileSync(resolve(pasta, 'cena.jsx'), `
import React,{useState} from 'react'; import {createRoot} from 'react-dom/client';
import {ContextoEstado,ContextoAcoes} from '../../../../src/aplicacao/contextos';
import {ContextoAcessoModulos} from '../../../../src/aplicacao/acessoModulos';
import {ContextoRascunhosDosAjustes,useGravacoesDosAjustes} from '../../../../src/aplicacao/rascunhosDosAjustes';
import {PainelCadastros} from '../../../../src/features/gestao/cadastros/PainelCadastros';
import '../../../../src/estilos/base.css';
document.body.style.cssText='margin:0;padding:16px;box-sizing:border-box;background:var(--fundo);font-family:var(--f-corpo);color:var(--tinta)';
const tela = new URLSearchParams(location.search).get('tela') ?? 'clientes';
function Cena(){const [rascunhos,definir]=useState({});const gravacoes=useGravacoesDosAjustes();return <ContextoAcessoModulos.Provider value={{acoes:{editarCadastrosClientes:true,verCadastrosClientes:true,verPedidos:true},permite:()=>true}}><ContextoEstado.Provider value={{fonteApi:true,conversas:[],selecionada:null}}><ContextoAcoes.Provider value={{}}><ContextoRascunhosDosAjustes.Provider value={{rascunhos,definir:(chave,valor)=>definir(atual=>({...atual,[chave]:valor})),...gravacoes}}><PainelCadastros tela={tela}/></ContextoRascunhosDosAjustes.Provider></ContextoAcoes.Provider></ContextoEstado.Provider></ContextoAcessoModulos.Provider>}
createRoot(document.getElementById('root')).render(<Cena/>);
`)

// Azulejo de 256 px com cara de mapa (o que o OpenStreetMap devolveria): quadras claras, um parque, ruas brancas
// com contorno e uma avenida mais larga. Desenhado pixel a pixel, sem dependência.
const RUAS_H = [[60, 68], [150, 156]], AVENIDA_H = [110, 124], RUAS_V = [[40, 46], [200, 206]]
const CONTORNO = [200, 190, 172]
function corDoAzulejo(x, y) {
  if (x >= 100 && x <= 150 && y >= 10 && y <= 40) return [206, 228, 200]
  const [av0, av1] = AVENIDA_H
  if (y >= av0 - 1 && y <= av1 + 1) return y >= av0 && y <= av1 ? [255, 246, 226] : CONTORNO
  for (const [a, b] of RUAS_H) if (y >= a - 1 && y <= b + 1) return y >= a && y <= b ? [255, 255, 255] : CONTORNO
  for (const [a, b] of RUAS_V) if (x >= a - 1 && x <= b + 1) return x >= a && x <= b ? [255, 255, 255] : CONTORNO
  return [229, 224, 215]
}
function pngMapa(largura = 256, altura = 256) {
  const linha = 1 + largura * 3
  const raw = Buffer.alloc(linha * altura)
  for (let y = 0; y < altura; y += 1) for (let x = 0; x < largura; x += 1) { const [r, g, b] = corDoAzulejo(x, y); const o = y * linha + 1 + x * 3; raw[o] = r; raw[o + 1] = g; raw[o + 2] = b }
  const bloco = (tipo, dados) => {
    const t = Buffer.from(tipo), tamanho = Buffer.alloc(4), crc = Buffer.alloc(4)
    tamanho.writeUInt32BE(dados.length); crc.writeUInt32BE(crc32(Buffer.concat([t, dados])))
    return Buffer.concat([tamanho, t, dados, crc])
  }
  const cabecalho = Buffer.alloc(13)
  cabecalho.writeUInt32BE(largura, 0); cabecalho.writeUInt32BE(altura, 4); cabecalho[8] = 8; cabecalho[9] = 2
  return Buffer.concat([Buffer.from([0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a]), bloco('IHDR', cabecalho), bloco('IDAT', deflateSync(raw)), bloco('IEND', Buffer.alloc(0))])
}
const azulejo = resolve(pastaDaVariante, 'azulejo-simulado.png')
writeFileSync(azulejo, pngMapa())

const AVENIDA = { logradouro: 'Avenida Paulista', numero: null, bairro: 'Bela Vista', cidade: 'São Paulo', estado: 'SP', cep: '01310100', lat: -23.5614, lng: -46.6559, origem: 'busca' }
const AUGUSTA = { logradouro: 'Rua Augusta', numero: null, bairro: 'Consolação', cidade: 'São Paulo', estado: 'SP', cep: '01305000', lat: -23.5538, lng: -46.66, origem: 'busca' }
const ACACIAS = { logradouro: 'Rua das Acácias', numero: null, bairro: 'Centro', cidade: 'Santo André', estado: 'SP', cep: '01310100', lat: -23.66, lng: -46.53, origem: 'busca' }
const SEM_MAPA = { logradouro: 'Rua Sem Mapa', numero: null, bairro: 'Centro', cidade: 'Santos', estado: 'SP', cep: null, lat: null, lng: null, origem: 'busca' }
// Consulta pelo CEP: é a busca direta (origem "cep") e também a conferência de quem veio por rua.
// Cinco sugestões por rua, com bairros e CEPs diferentes e uma com número: a primeira é a da asserção.
const PAULISTA = [
  AVENIDA,
  { ...AVENIDA, numero: '1578', bairro: 'Bela Vista', cep: '01310200', lat: -23.5625, lng: -46.6548 },
  { ...AVENIDA, numero: null, bairro: 'Cerqueira César', cep: '01311000', lat: -23.5651, lng: -46.6571 },
  { ...AVENIDA, numero: null, bairro: 'Jardim Paulista', cep: '01311300', lat: -23.567, lng: -46.661 },
  { ...AVENIDA, numero: null, bairro: 'Consolação', cep: '01310300', lat: -23.5598, lng: -46.6551 },
]
const AUGUSTAS = [
  AUGUSTA,
  { ...AUGUSTA, numero: '1200', bairro: 'Consolação', cep: '01304001', lat: -23.5543, lng: -46.6593 },
  { ...AUGUSTA, numero: null, bairro: 'Bela Vista', cep: '01305010', lat: -23.5521, lng: -46.6512 },
  { ...AUGUSTA, numero: null, bairro: 'Jardins', cep: '01410002', lat: -23.5622, lng: -46.6701 },
  { ...AUGUSTA, numero: null, bairro: 'Santa Cecília', cep: '01221000', lat: -23.5415, lng: -46.6539 },
]
// Cidade de CEP único: a API devolve logradouro nulo (item 5).
const CIDADE_UNICA = { logradouro: null, numero: null, bairro: null, cidade: 'Cidade Única', estado: 'SP', cep: '01000000', lat: null, lng: null, origem: 'cep' }
const porCep = { '01304001': [{ ...AUGUSTA, cep: '01304001', origem: 'cep' }], '01310100': [{ ...AVENIDA, origem: 'cep' }], '01305000': [{ ...AUGUSTA, origem: 'cep' }], '01000000': [CIDADE_UNICA] }
const buscar = (texto) => {
  const t = texto.toLowerCase()
  if (t.includes('paulista')) return PAULISTA
  if (t.includes('augusta')) return AUGUSTAS
  if (t.includes('acacias')) return [ACACIAS]
  if (t.includes('sem mapa')) return [SEM_MAPA]
  if (t.includes('cidade unica')) return [CIDADE_UNICA]
  return []
}

const base = `${process.env.CONSOLE_TEST_URL ?? 'http://localhost:5735'}/.build/4043/${nomeDaVariante}/cadastros-ficha/index.html`
const VARIANTES = [
  { nome: '1280-claro', largura: 1280, altura: 900, tema: 'light' },
  { nome: '1280-escuro', largura: 1280, altura: 900, tema: 'dark' },
  { nome: '390-claro', largura: 390, altura: 844, tema: 'light' },
// Uma variante por processo: as três juntas passam do teto de 180 s do rodador. As outras duas entram pelas
// provas irmãs (-escuro e -celular), que só escolhem a variante e importam esta.
].filter(v => v.nome === (process.env.VARIANTE_4043 ?? '1280-claro'))
const cliente = { id: 'A', revisao: 1, nome: 'Ana Souza', telefone: '+5511999998888', email: '', documento: '', tipoPessoa: 'fisica', ativo: true, orderCount: 7, lastOrderAt: '2026-11-10T15:30:00Z' }

const browser = await chromium.launch({ headless: true })
const resultados = []

async function rodarVariante(variante) {
  const escritas = [], consultas = [], erros = []
  let enderecos = [], proximo = 1, falharSugestoes = false, indisponivelSugestoes = false
  // Retenção controlada: o CEP segurado (conferência) e o termo retido (resposta atrasada) só voltam quando a prova solta.
  let segurarCep = false, soltarCep = null, retencao = null, retidas = []
  const contexto = await browser.newContext({ viewport: { width: variante.largura, height: variante.altura }, locale: 'pt-BR', reducedMotion: 'no-preference', colorScheme: variante.tema })
  await contexto.addInitScript(() => sessionStorage.setItem('easystok.sessao', JSON.stringify({ token: 'fixture-controlada', empresa: { id: 'empresa' }, usuario: { id: 'operador' }, expiraEm: Date.now() + 600000 })))
  await contexto.route('https://tile.openstreetmap.org/**', route => route.fulfill({ path: azulejo, contentType: 'image/png' }))
  await contexto.route('**/api/**', async route => {
    const req = route.request(), url = new URL(req.url()), path = url.pathname
    if (!path.startsWith('/api/')) return route.continue()
    if (path === '/api/enderecos/sugestoes') {
      const texto = url.searchParams.get('texto')
      consultas.push({ texto, empresaId: url.searchParams.get('empresaId'), semCoordenada: url.searchParams.get('semCoordenada') })
      if (/^\d{8}$/.test(texto) && segurarCep) await new Promise(r => { soltarCep = r })
      if (texto && retencao && texto.toLowerCase().includes(retencao)) await new Promise(r => { retidas.push(r) })
      if (falharSugestoes) return route.fulfill({ status: 500, json: { error: { message: 'Fora do ar.' } } })
      if (indisponivelSugestoes) return route.fulfill({ json: { data: [], meta: { indisponivel: true } } })
      return route.fulfill({ json: { data: /^\d{8}$/.test(texto) ? (porCep[texto] ?? []) : buscar(texto) } })
    }
    const [, , recurso, id, sub, subId] = path.split('/')
    if (recurso === 'pedidos') return route.fulfill({ json: { data: [], meta: { totalCount: 0 } } })
    if (recurso !== 'clientes') { erros.push(`chamada nao prevista: ${req.method()} ${path}`); return route.fulfill({ status: 404, json: { error: { message: 'Fora da fixture.' } } }) }
    if (req.method() === 'GET') {
      if (!id) return route.fulfill({ json: { data: [cliente], meta: { total: 1 } } })
      if (sub === 'dossie') return route.fulfill({ json: { data: { cliente, enderecos, tags: [], notas: [], ultimosPedidos: [], totalPedidos: 0, bloqueado: false, conversasRecentes: [], totalGasto: 0 } } })
      return route.fulfill({ json: { data: { cliente, enderecos, telefones: [], documentos: [], alteracoes: [] } } })
    }
    escritas.push({ metodo: req.method(), path, empresaId: url.searchParams.get('empresaId'), corpo: req.postDataJSON?.() ?? null })
    if (req.method() === 'POST' && sub === 'enderecos') { const novo = { id: `E${proximo++}`, clienteId: 'A', ...req.postDataJSON() }; enderecos = [...enderecos, novo]; return route.fulfill({ status: 201, json: { data: { id: novo.id } } }) }
    return route.fulfill({ status: 500, json: { error: { message: `Inesperado: ${req.method()} ${path}` } } })
  })
  const pagina = await contexto.newPage()
  pagina.setDefaultTimeout(10000)
  // Três variantes carregam juntas: com a máquina cheia, a página passa dos 10 s do teto comum.
  pagina.setDefaultNavigationTimeout(30000)
  pagina.on('pageerror', e => erros.push(e.message))
  const prints = []
  const print = async (nome) => { const arquivo = resolve(raiz, `${nome}-${variante.nome}.png`); await pagina.waitForTimeout(450); await pagina.screenshot({ path: arquivo }); prints.push(arquivo) }

  async function abrirNovoEndereco() {
    await pagina.goto(base)
    await pagina.evaluate(tema => { document.documentElement.dataset.theme = tema }, variante.tema)
    await pagina.getByRole('row').filter({ hasText: 'Ana Souza' }).waitFor()
    await pagina.getByRole('button', { name: 'Abrir ficha de Ana Souza', exact: true }).click()
    const editor = pagina.getByRole('dialog', { name: 'Ficha do cliente', exact: true }); await editor.waitFor()
    await editor.getByRole('button', { name: 'Editar dados', exact: true }).click()
    await editor.getByRole('tab', { name: /^Endereços/ }).click()
    await editor.getByRole('button', { name: 'Adicionar endereço', exact: true }).click()
    const modal = pagina.getByRole('dialog', { name: 'Novo endereço', exact: true }); await modal.waitFor()
    return { editor, modal }
  }
  const botaoGravar = (modal) => modal.getByRole('button', { name: 'Adicionar endereço', exact: true })
  const campoBusca = (modal) => modal.getByRole('combobox', { name: 'CEP ou rua', exact: true })

  try {
    // 1. Busca vazia: foco no campo, gravar desabilitado com motivo.
    let { modal } = await abrirNovoEndereco()
    await campoBusca(modal).waitFor()
    assert.equal(await campoBusca(modal).evaluate(el => el === document.activeElement), true, 'foco inicial no campo de busca')
    assert.equal(await botaoGravar(modal).isDisabled(), true, 'gravar espera a escolha')
    await print('busca-vazia')

    // 2. Rua com CEP conferido, teclado (setas, Esc fecha a lista e não o modal, Enter escolhe) e POST exato.
    await campoBusca(modal).pressSequentially('Avenida Paulista 1000')
    await modal.getByRole('option', { name: /Avenida Paulista/ }).first().waitFor()
    assert.equal(consultas.at(-1).texto, 'Avenida Paulista 1000', 'consulta depois da digitação')
    assert.equal(consultas.at(-1).empresaId, 'empresa')
    assert.equal(consultas.at(-1).semCoordenada, null, 'a busca digitada quer a coordenada')
    await print('sugestoes-abertas')
    await campoBusca(modal).press('ArrowDown')
    await campoBusca(modal).press('Escape')
    assert.equal(await modal.getByRole('listbox').count(), 0, 'Esc fecha a lista')
    await modal.waitFor()
    await campoBusca(modal).press('Backspace'); await campoBusca(modal).pressSequentially('0')
    await modal.getByRole('option', { name: /Avenida Paulista/ }).first().waitFor()
    await campoBusca(modal).press('Enter')
    const numero = modal.getByRole('textbox', { name: 'Número', exact: true })
    await numero.waitFor()
    assert.equal(await numero.evaluate(el => el === document.activeElement), true, 'número recebe o foco')
    assert.equal(await numero.inputValue(), '', 'número não vem do texto digitado')
    await numero.fill('1000')
    await modal.getByText('CEP desta rua. Confira pelo número.').waitFor()
    assert.equal(consultas.find(c => c.texto === '01310100')?.semCoordenada, 'true', 'a conferência do CEP dispensa a coordenada')
    assert.equal(await modal.getByRole('textbox', { name: 'CEP', exact: true }).inputValue(), '01310-100')
    assert.equal(await modal.locator('img[src*="tile.openstreetmap.org"]').count() > 0, true, 'azulejos do mapa')
    assert.equal(await modal.getByRole('group', { name: /Mapa de Avenida Paulista/ }).count(), 1, 'mapa no topo')
    assert.equal(await modal.getByRole('link', { name: '© OpenStreetMap' }).getAttribute('href'), 'https://www.openstreetmap.org/copyright')
    await print('confirmacao-com-mapa')
    // Editar o CEP tira o selo de conferido; voltar ao mesmo CEP devolve.
    await modal.getByRole('textbox', { name: 'CEP', exact: true }).fill('02000-000')
    assert.equal(await modal.getByText('CEP desta rua. Confira pelo número.').count(), 0, 'CEP editado perde o selo')
    await modal.getByRole('textbox', { name: 'CEP', exact: true }).fill('01310-100')
    await modal.getByText('CEP desta rua. Confira pelo número.').waitFor()
    await modal.getByRole('textbox', { name: 'Complemento', exact: true }).fill('Sala 3')
    await botaoGravar(modal).click()
    await modal.waitFor({ state: 'detached' })
    assert.deepEqual(escritas.at(-1), { metodo: 'POST', path: '/api/clientes/A/enderecos', empresaId: null, corpo: {
      empresaId: 'empresa', logradouro: 'Avenida Paulista', numero: '1000', complemento: 'Sala 3', bairro: 'Bela Vista', cidade: 'São Paulo', estado: 'SP', cep: '01310100', referencia: null, padrao: true,
    } }, 'corpo do POST, sem lat e lng')

    // 3. Rua cujo CEP não bate: campo em branco com aviso, e grava assim mesmo.
    ;({ modal } = await abrirNovoEndereco())
    await campoBusca(modal).pressSequentially('Rua das Acacias')
    await modal.getByRole('option', { name: /Rua das Acácias/ }).click()
    await modal.getByText('Não confirmei o CEP desta rua. Confira.').waitFor()
    assert.equal(await modal.getByRole('textbox', { name: 'CEP', exact: true }).inputValue(), '', 'CEP em branco')
    assert.equal(await modal.getByText('CEP desta rua. Confira pelo número.').count(), 0)
    await print('cep-nao-conferido')
    await botaoGravar(modal).click()
    await modal.waitFor({ state: 'detached' })
    assert.equal(escritas.at(-1).corpo.cep, null, 'sem CEP não inventa')
    assert.equal(escritas.at(-1).corpo.logradouro, 'Rua das Acácias')

    // 4. CEP direto: origem "cep" já nasce conferida.
    ;({ modal } = await abrirNovoEndereco())
    await campoBusca(modal).pressSequentially('01305000')
    assert.equal(await campoBusca(modal).inputValue(), '01305-000', 'máscara de CEP na busca')
    await modal.getByRole('option', { name: /Rua Augusta/ }).first().click()
    await modal.getByText('CEP desta rua. Confira pelo número.').waitFor()
    await modal.getByRole('textbox', { name: 'Número', exact: true }).fill('12')
    await botaoGravar(modal).click()
    await modal.waitFor({ state: 'detached' })
    assert.equal(escritas.at(-1).corpo.cep, '01305000')
    assert.equal(escritas.at(-1).corpo.numero, '12')

    // 5. Sem resultado: mensagem curta e Preencher à mão; a ação fica também embaixo do campo.
    ;({ modal } = await abrirNovoEndereco())
    // #4091: rua que começa por número se digita tecla a tecla sem a máscara do CEP comer o espaço.
    await campoBusca(modal).pressSequentially('9 de julho')
    assert.equal(await campoBusca(modal).inputValue(), '9 de julho', 'a máscara do CEP não come o espaço')
    await campoBusca(modal).fill('')
    await campoBusca(modal).pressSequentially('zzz rua inexistente')
    await modal.getByText('Nada achado para zzz rua inexistente').waitFor()
    await print('sem-resultado')
    await modal.getByRole('button', { name: 'Preencher à mão', exact: true }).click()
    await modal.getByRole('textbox', { name: 'Rua ou avenida', exact: true }).waitFor()
    assert.equal(await modal.getByRole('textbox', { name: 'Rua ou avenida', exact: true }).inputValue(), 'zzz rua inexistente', 'busca sem CEP vai para Rua ou avenida')
    await print('formulario-completo')
    await modal.getByRole('button', { name: 'Cancelar', exact: true }).click()
    await modal.getByRole('button', { name: 'Sair', exact: true }).click()
    await modal.waitFor({ state: 'detached' })

    // 6. Serviço fora: 500 da nossa API e 200 com meta.indisponivel. Mesma mensagem; erro não fica guardado
    // (limpar e digitar o mesmo termo consulta de novo, item 7); no 200, "Tentar de novo" consulta e mostra os itens.
    for (const modo of ['erro', 'indisponivel']) {
      falharSugestoes = modo === 'erro'
      indisponivelSugestoes = modo === 'indisponivel'
      ;({ modal } = await abrirNovoEndereco())
      await campoBusca(modal).pressSequentially('Avenida Paulista')
      await modal.getByText('Não consegui consultar os endereços agora.').waitFor()
      if (modo === 'erro' && variante.nome === '1280-claro') await print('servico-fora')
      falharSugestoes = false
      indisponivelSugestoes = false
      if (modo === 'erro') { await campoBusca(modal).fill(''); await campoBusca(modal).pressSequentially('Avenida Paulista') }
      else await modal.getByRole('status').getByRole('button', { name: 'Tentar de novo', exact: true }).click()
      await modal.getByRole('option', { name: /Avenida Paulista/ }).first().waitFor()
      await modal.getByRole('button', { name: 'Cancelar', exact: true }).click()
      await modal.getByRole('button', { name: 'Sair', exact: true }).click()
      await modal.waitFor({ state: 'detached' })
    }

    // 7. Teclado (#4043 revisão 2): Tab até "Tentar de novo" e Enter; Esc e depois seta reabrem a lista; "Preencher à
    // mão" depois de uma sugestão zera a rua, o número e o CEP dela e leva o texto da busca para "Rua ou avenida".
    ;({ modal } = await abrirNovoEndereco())
    falharSugestoes = true
    await campoBusca(modal).pressSequentially('Avenida Paulista')
    await modal.getByText('Não consegui consultar os endereços agora.').waitFor()
    for (let k = 0; k < 4 && !(await modal.getByRole('button', { name: 'Tentar de novo', exact: true }).evaluate(el => el === document.activeElement)); k += 1) await pagina.keyboard.press('Tab')
    falharSugestoes = false
    await pagina.keyboard.press('Enter')
    await modal.getByRole('option', { name: /Avenida Paulista/ }).first().waitFor()
    assert.equal(await campoBusca(modal).evaluate(el => el === document.activeElement), true, 'Tentar de novo devolve o foco ao campo')
    await campoBusca(modal).press('Escape')
    assert.equal(await modal.getByRole('listbox').count(), 0, 'Esc fecha a lista')
    await campoBusca(modal).press('ArrowDown')
    await modal.getByRole('listbox').waitFor()
    await modal.getByRole('option', { name: /Avenida Paulista/ }).first().click()
    await modal.getByRole('button', { name: 'Trocar', exact: true }).click()
    await campoBusca(modal).fill('zzz rua inexistente')
    await modal.getByText('Nada achado para zzz rua inexistente').waitFor()
    await modal.getByRole('button', { name: 'Preencher à mão', exact: true }).click()
    assert.equal(await modal.getByRole('textbox', { name: 'Rua ou avenida', exact: true }).inputValue(), 'zzz rua inexistente', 'rua vem do texto da busca, não da sugestão')
    assert.equal(await modal.getByRole('textbox', { name: 'Número', exact: true }).inputValue(), '', 'número da sugestão zerado')
    assert.equal(await modal.getByRole('textbox', { name: 'CEP', exact: true }).inputValue(), '', 'CEP da sugestão zerado')
    await modal.getByRole('button', { name: 'Cancelar', exact: true }).click()
    await modal.getByRole('button', { name: 'Sair', exact: true }).click()
    await modal.waitFor({ state: 'detached' })

    // 6b. Preencher à mão volta ao que estava; Trocar mantém Complemento e Ponto de referência (item 1).
    ;({ modal } = await abrirNovoEndereco())
    await modal.getByRole('button', { name: 'Preencher à mão', exact: true }).click()
    await modal.getByRole('textbox', { name: 'Rua ou avenida', exact: true }).fill('Rua Manual')
    await modal.getByRole('button', { name: 'Voltar à busca', exact: true }).click()
    await modal.getByRole('button', { name: 'Preencher à mão', exact: true }).click()
    assert.equal(await modal.getByRole('textbox', { name: 'Rua ou avenida', exact: true }).inputValue(), 'Rua Manual', 'preencher à mão volta ao formulário')
    await modal.getByRole('button', { name: 'Voltar à busca', exact: true }).click()
    await campoBusca(modal).fill('Avenida Paulista 1000')
    await modal.getByRole('option', { name: /Avenida Paulista/ }).first().click()
    await modal.getByRole('textbox', { name: 'Complemento', exact: true }).fill('Sala 9')
    await modal.getByRole('textbox', { name: 'Ponto de referência', exact: true }).fill('Portão azul')
    await modal.getByRole('button', { name: 'Trocar', exact: true }).click()
    await campoBusca(modal).fill('Avenida Paulista 1000')
    await modal.getByRole('option', { name: /Avenida Paulista/ }).first().click()
    assert.equal(await modal.getByRole('textbox', { name: 'Complemento', exact: true }).inputValue(), 'Sala 9', 'trocar mantém o complemento')
    assert.equal(await modal.getByRole('textbox', { name: 'Ponto de referência', exact: true }).inputValue(), 'Portão azul', 'trocar mantém o ponto')
    await modal.getByRole('button', { name: 'Cancelar', exact: true }).click()
    await modal.getByRole('button', { name: 'Sair', exact: true }).click()
    await modal.waitFor({ state: 'detached' })

    // 6c. Conferência em curso: Enter não grava e o botão espera; estourado o teto, libera com o aviso (itens 2 e 3).
    segurarCep = true
    ;({ modal } = await abrirNovoEndereco())
    await campoBusca(modal).pressSequentially('Rua Augusta')
    await modal.getByRole('option', { name: /Rua Augusta/ }).first().click()
    const escritasAntes = escritas.length
    await modal.getByRole('textbox', { name: 'Número', exact: true }).press('Enter')
    await pagina.waitForTimeout(300)
    assert.equal(escritas.length, escritasAntes, 'Enter durante a conferência não grava')
    assert.equal(await botaoGravar(modal).isDisabled(), true, 'gravar espera a conferência')
    await modal.getByText('Não confirmei o CEP desta rua. Confira.').waitFor({ timeout: 8000 })
    assert.equal(await botaoGravar(modal).isDisabled(), false, 'estourado o teto, libera')
    await modal.getByRole('button', { name: 'Cancelar', exact: true }).click()
    await modal.getByRole('button', { name: 'Sair', exact: true }).click()
    await modal.waitFor({ state: 'detached' })
    segurarCep = false; soltarCep?.(); soltarCep = null

    // 6d. CEP editado durante a conferência: a resposta que chega não troca o que a pessoa digitou (item 2).
    segurarCep = true
    ;({ modal } = await abrirNovoEndereco())
    await campoBusca(modal).pressSequentially('Rua Augusta')
    await modal.getByRole('option', { name: /Rua Augusta/ }).first().click()
    await modal.getByRole('textbox', { name: 'CEP', exact: true }).fill('02000-000')
    segurarCep = false; soltarCep?.(); soltarCep = null
    await pagina.waitForTimeout(500)
    assert.equal(await modal.getByRole('textbox', { name: 'CEP', exact: true }).inputValue(), '02000-000', 'CEP digitado não é trocado')
    assert.equal(await modal.getByText('CEP desta rua. Confira pelo número.').count(), 0)
    await modal.getByRole('button', { name: 'Cancelar', exact: true }).click()
    await modal.getByRole('button', { name: 'Sair', exact: true }).click()
    await modal.waitFor({ state: 'detached' })

    // 6e. CEP sem logradouro: a opção mostra o CEP e a cidade, e abre o formulário com o foco na rua (item 5).
    ;({ modal } = await abrirNovoEndereco())
    await campoBusca(modal).pressSequentially('cidade unica')
    await modal.getByRole('option').filter({ hasText: 'Cidade Única - SP' }).waitFor()
    await modal.getByRole('option', { name: /CEP 01000-000/ }).click()
    await modal.getByRole('textbox', { name: 'Rua ou avenida', exact: true }).waitFor()
    assert.equal(await modal.getByRole('textbox', { name: 'CEP', exact: true }).inputValue(), '01000-000')
    assert.equal(await modal.getByRole('textbox', { name: 'Cidade', exact: true }).inputValue(), 'Cidade Única')
    assert.equal(await modal.getByRole('textbox', { name: 'Rua ou avenida', exact: true }).evaluate(el => el === document.activeElement), true, 'foco na rua')
    await modal.getByRole('button', { name: 'Cancelar', exact: true }).click()
    await modal.getByRole('button', { name: 'Sair', exact: true }).click()
    await modal.waitFor({ state: 'detached' })

    // 6g. Preencher à mão depois de CEP único não herda cidade, UF nem CEP da sugestão (item 2).
    ;({ modal } = await abrirNovoEndereco())
    await campoBusca(modal).pressSequentially('cidade unica')
    await modal.getByRole('option', { name: /CEP 01000-000/ }).click()
    await modal.getByRole('textbox', { name: 'Rua ou avenida', exact: true }).waitFor()
    await modal.getByRole('button', { name: 'Voltar à busca', exact: true }).click()
    await campoBusca(modal).fill('Rua Augusta')
    await modal.getByRole('button', { name: 'Preencher à mão', exact: true }).click()
    assert.equal(await modal.getByRole('textbox', { name: 'Cidade', exact: true }).inputValue(), '', 'cidade da sugestão não entra')
    assert.equal(await modal.getByRole('textbox', { name: 'UF', exact: true }).inputValue(), '', 'UF da sugestão não entra')
    assert.equal(await modal.getByRole('textbox', { name: 'CEP', exact: true }).inputValue(), '', 'CEP da sugestão não entra')
    assert.equal(await modal.getByRole('textbox', { name: 'Rua ou avenida', exact: true }).inputValue(), 'Rua Augusta')
    await modal.getByRole('button', { name: 'Cancelar', exact: true }).click()
    await modal.getByRole('button', { name: 'Sair', exact: true }).click()
    await modal.waitFor({ state: 'detached' })
    // #4091: rascunho esvaziado não prende o texto novo da busca.
    const campo = (nome) => modal.getByRole('textbox', { name: nome, exact: true })
    const botao = (nome) => modal.getByRole('button', { name: nome, exact: true })
    const sair = async () => { await botao('Cancelar').click(); await botao('Sair').click(); await modal.waitFor({ state: 'detached' }) }
    ;({ modal } = await abrirNovoEndereco())
    await botao('Preencher à mão').click()
    await campo('Complemento').fill('Sala 1')
    await botao('Voltar à busca').click()
    await campoBusca(modal).fill('Rua das Flores')
    await botao('Preencher à mão').click()
    assert.equal(await campo('Rua ou avenida').inputValue(), 'Rua das Flores', 'rascunho sem endereço não vale')
    await sair()

    // #4091: de "Editar campos", só o que a pessoa digitou vira rascunho.
    ;({ modal } = await abrirNovoEndereco())
    await campoBusca(modal).fill('Rua Augusta')
    await modal.getByRole('option', { name: /Rua Augusta, 1200/ }).click()
    await modal.getByText('CEP desta rua. Confira pelo número.').waitFor()
    await botao('Editar campos').click()
    await campo('Bairro').fill('Bairro Digitado')
    await botao('Voltar à busca').click()
    await botao('Preencher à mão').click()
    assert.equal(await campo('Bairro').inputValue(), 'Bairro Digitado', 'o digitado fica')
    for (const nome of ['CEP', 'Cidade', 'UF', 'Número']) assert.equal(await campo(nome).inputValue(), '', `${nome} da sugestão não entra`)
    assert.equal(await campo('Rua ou avenida').inputValue(), 'Rua Augusta', 'a rua é o texto que a pessoa buscou')
    // O rascunho de "Editar campos" é daquele endereço: texto novo na busca abre o formulário limpo.
    await botao('Voltar à busca').click()
    await botao('Preencher à mão').click()
    assert.equal(await campo('Bairro').inputValue(), 'Bairro Digitado', 'para o mesmo endereço o rascunho fica')
    // Formulário manual só olhado não vira rascunho manual: o texto novo da busca continua valendo.
    await botao('Voltar à busca').click()
    await campoBusca(modal).fill('Rua das Flores')
    await botao('Preencher à mão').click()
    assert.equal(await campo('Rua ou avenida').inputValue(), 'Rua das Flores', 'formulário só olhado não prende a busca')
    assert.equal(await campo('Bairro').inputValue(), '', 'nem leva o bairro do outro endereço')
    await sair()
    ;({ modal } = await abrirNovoEndereco())
    await campoBusca(modal).fill('Rua Augusta')
    await modal.getByRole('option', { name: /Rua Augusta, 1200/ }).click()
    await botao('Editar campos').click()
    await campo('Bairro').fill('Bairro Digitado')
    await botao('Voltar à busca').click()
    await campoBusca(modal).fill('Rua das Flores')
    await botao('Preencher à mão').click()
    assert.equal(await campo('Rua ou avenida').inputValue(), 'Rua das Flores', 'texto novo vence o rascunho de outro endereço')
    assert.equal(await campo('Bairro').inputValue(), '', 'o bairro do outro endereço não vem junto')
    // E o rascunho manual completo não é trocado pelo parcial de "Editar campos".
    await campo('Bairro').fill('Bairro Manual')
    await campo('Cidade').fill('Cidade Manual')
    await botao('Voltar à busca').click()
    await campoBusca(modal).fill('Rua Augusta')
    await modal.getByRole('option', { name: /Rua Augusta, 1200/ }).click()
    await botao('Editar campos').click()
    await campo('Bairro').fill('Outro')
    await botao('Voltar à busca').click()
    await botao('Preencher à mão').click()
    assert.equal(await campo('Cidade').inputValue(), 'Cidade Manual', 'o rascunho manual fica inteiro')
    assert.equal(await campo('Bairro').inputValue(), 'Bairro Manual', 'o parcial não troca o manual')
    await sair()

    // #4091: o aviso do CEP no formulário completo vale só para a rua da sugestão escolhida.
    const aviso = () => modal.getByText('Não confirmei o CEP desta rua. Confira.')
    ;({ modal } = await abrirNovoEndereco())
    await campoBusca(modal).fill('Rua das Acacias')
    await modal.getByRole('option', { name: /Rua das Acácias/ }).click()
    await aviso().waitFor()
    await botao('Editar campos').click()
    assert.equal(await aviso().count(), 1, 'aviso no formulário completo')
    await campo('Rua ou avenida').fill('Outra Rua')
    assert.equal(await aviso().count(), 0, 'rua trocada não tem aviso')
    await botao('Voltar à busca').click()
    await botao('Preencher à mão').click()
    assert.equal(await aviso().count(), 0, 'à mão não tem aviso')
    await sair()

    // #4091: o número digitado acompanha a troca só na mesma rua e cidade; o da sugestão anterior não.
    const trocarPara = async (texto, opcao) => {
      await botao('Trocar').click()
      await campoBusca(modal).fill(texto)
      await modal.getByRole('option').filter({ hasText: opcao }).click()
      await campo('Número').waitFor()
    }
    ;({ modal } = await abrirNovoEndereco())
    await campoBusca(modal).fill('Avenida Paulista')
    await modal.getByRole('option').filter({ hasText: 'Avenida Paulista, 1578' }).click()
    await trocarPara('Avenida Paulista', 'Cerqueira César')
    assert.equal(await campo('Número').inputValue(), '', 'número da sugestão anterior não fica')
    await campo('Número').fill('55')
    await trocarPara('Avenida Paulista', 'Jardim Paulista')
    assert.equal(await campo('Número').inputValue(), '55', 'mesma rua mantém o número digitado')
    await trocarPara('Rua Augusta', 'Santa Cecília')
    assert.equal(await campo('Número').inputValue(), '', 'outra rua não herda o número')
    await sair()

    // 6f. Resposta atrasada de um termo antigo não aparece depois da resposta do termo novo (item 9).
    retencao = 'paulista'
    ;({ modal } = await abrirNovoEndereco())
    await campoBusca(modal).pressSequentially('Avenida Paulista')
    await pagina.waitForTimeout(600)
    await campoBusca(modal).fill('Rua Augusta')
    await modal.getByRole('option', { name: /Rua Augusta/ }).first().waitFor()
    retencao = null
    for (const solta of retidas) solta()
    retidas = []
    await pagina.waitForTimeout(400)
    assert.equal(await modal.getByRole('option', { name: /Avenida Paulista/ }).count(), 0, 'resposta antiga não aparece')
    assert.equal(await modal.getByRole('option', { name: /Rua Augusta/ }).first().isVisible(), true, 'termo novo segue na lista')
    await modal.getByRole('button', { name: 'Cancelar', exact: true }).click()
    await modal.getByRole('button', { name: 'Sair', exact: true }).click()
    await modal.waitFor({ state: 'detached' })

    // 7. Limpar com X: texto some, foco volta ao campo, lista some.
    ;({ modal } = await abrirNovoEndereco())
    await campoBusca(modal).pressSequentially('Paulista')
    await modal.getByRole('option', { name: /Avenida Paulista/ }).first().waitFor()
    await modal.getByRole('button', { name: 'Limpar busca', exact: true }).click()
    await pagina.waitForTimeout(300); assert.equal(await campoBusca(modal).inputValue(), '', 'X limpa o texto: ' + JSON.stringify(erros) + ' ' + (await modal.getByRole('button', { name: 'Limpar busca', exact: true }).count()))
    assert.equal(await campoBusca(modal).evaluate(el => el === document.activeElement), true, 'foco volta ao campo')
    assert.equal(await modal.getByRole('listbox').count(), 0)

    // 8. Sem coordenada: faixa sóbria no lugar do mapa.
    await campoBusca(modal).pressSequentially('sem mapa')
    await modal.getByRole('option', { name: /Rua Sem Mapa/ }).click()
    await modal.getByText('Sem mapa para este endereço.').waitFor()
    assert.equal(await modal.locator('img[src*="tile.openstreetmap.org"]').count(), 0, 'sem azulejo quebrado')
    await modal.getByRole('button', { name: 'Cancelar', exact: true }).click()
    await modal.getByRole('button', { name: 'Sair', exact: true }).click()
    await modal.waitFor({ state: 'detached' })

    // 9. Editar campos preserva os dados; Voltar à busca mantém o texto.
    ;({ modal } = await abrirNovoEndereco())
    await campoBusca(modal).pressSequentially('Rua Augusta')
    await modal.getByRole('option', { name: /Rua Augusta/ }).first().click()
    await modal.getByText('CEP desta rua. Confira pelo número.').waitFor()
    await modal.getByRole('button', { name: 'Editar campos', exact: true }).click()
    assert.equal(await modal.getByRole('textbox', { name: 'Rua ou avenida', exact: true }).inputValue(), 'Rua Augusta')
    assert.equal(await modal.getByRole('textbox', { name: 'CEP', exact: true }).inputValue(), '01305-000')
    await modal.getByRole('button', { name: 'Voltar à busca', exact: true }).click()
    assert.equal(await campoBusca(modal).inputValue(), 'Rua Augusta', 'busca mantém o texto')

    // 10. Descarte com texto na busca pede confirmação.
    await campoBusca(modal).fill('algo digitado')
    await modal.getByRole('button', { name: 'Cancelar', exact: true }).click()
    await modal.getByRole('button', { name: 'Sair', exact: true }).waitFor()
    await modal.getByRole('button', { name: 'Continuar', exact: true }).click()
    await modal.getByRole('button', { name: 'Cancelar', exact: true }).click()
    await modal.getByRole('button', { name: 'Sair', exact: true }).click()
    await modal.waitFor({ state: 'detached' })

    assert.deepEqual(erros, [], 'nenhum erro de página')
    resultados.push({ variante: variante.nome, prints: prints.length, posts: escritas.length })
  } catch (erro) {
    await pagina.screenshot({ path: resolve(raiz, `falha-${variante.nome}.png`), fullPage: true })
    console.error(erros.join('\n'))
    throw erro
  } finally {
    await contexto.close()
  }
}

try {
  // As variantes rodam juntas, cada uma no seu contexto: em fila passam do teto de 180 s do rodador.
  await Promise.all(VARIANTES.map(rodarVariante))
  writeFileSync(resolve(pastaDaVariante, 'resultado-navegador.json'), JSON.stringify(resultados, null, 2))
  console.log(`#4043 navegador: ${resultados.length} variantes; ${resultados.map(r => `${r.variante}: ${r.prints} prints, ${r.posts} gravações`).join('; ')}`)
} finally {
  await browser.close()
}
