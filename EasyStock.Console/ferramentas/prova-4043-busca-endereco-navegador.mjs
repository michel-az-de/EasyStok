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
const pasta = resolve(raiz, 'cadastros-ficha')
mkdirSync(pasta, { recursive: true })
writeFileSync(resolve(pasta, 'index.html'), '<html lang="pt-BR"><meta charset="UTF-8"><meta name="viewport" content="width=device-width,initial-scale=1"><div id="root"></div><script type="module" src="./cena.jsx"></script></html>')
writeFileSync(resolve(pasta, 'cena.jsx'), `
import React,{useState} from 'react'; import {createRoot} from 'react-dom/client';
import {ContextoEstado,ContextoAcoes} from '../../../src/aplicacao/contextos';
import {ContextoAcessoModulos} from '../../../src/aplicacao/acessoModulos';
import {ContextoRascunhosDosAjustes,useGravacoesDosAjustes} from '../../../src/aplicacao/rascunhosDosAjustes';
import {PainelCadastros} from '../../../src/features/gestao/cadastros/PainelCadastros';
import '../../../src/estilos/base.css';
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
const azulejo = resolve(raiz, 'azulejo-simulado.png')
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
const porCep = { '01310100': [{ ...AVENIDA, origem: 'cep' }], '01305000': [{ ...AUGUSTA, origem: 'cep' }] }
const buscar = (texto) => {
  const t = texto.toLowerCase()
  if (t.includes('paulista')) return PAULISTA
  if (t.includes('augusta')) return AUGUSTAS
  if (t.includes('acacias')) return [ACACIAS]
  if (t.includes('sem mapa')) return [SEM_MAPA]
  return []
}

const base = `${process.env.CONSOLE_TEST_URL ?? 'http://localhost:5735'}/.build/4043/cadastros-ficha/index.html`
const VARIANTES = [
  { nome: '1280-claro', largura: 1280, altura: 900, tema: 'light' },
  { nome: '1280-escuro', largura: 1280, altura: 900, tema: 'dark' },
  { nome: '390-claro', largura: 390, altura: 844, tema: 'light' },
]
const cliente = { id: 'A', revisao: 1, nome: 'Ana Souza', telefone: '+5511999998888', email: '', documento: '', tipoPessoa: 'fisica', ativo: true, orderCount: 7, lastOrderAt: '2026-11-10T15:30:00Z' }

const browser = await chromium.launch({ headless: true })
const resultados = []

async function rodarVariante(variante) {
  const escritas = [], consultas = [], erros = []
  let enderecos = [], proximo = 1, falharSugestoes = false
  const contexto = await browser.newContext({ viewport: { width: variante.largura, height: variante.altura }, locale: 'pt-BR', reducedMotion: 'no-preference', colorScheme: variante.tema })
  await contexto.addInitScript(() => sessionStorage.setItem('easystok.sessao', JSON.stringify({ token: 'fixture-controlada', empresa: { id: 'empresa' }, usuario: { id: 'operador' }, expiraEm: Date.now() + 600000 })))
  await contexto.route('https://tile.openstreetmap.org/**', route => route.fulfill({ path: azulejo, contentType: 'image/png' }))
  await contexto.route('**/api/**', async route => {
    const req = route.request(), url = new URL(req.url()), path = url.pathname
    if (!path.startsWith('/api/')) return route.continue()
    if (path === '/api/enderecos/sugestoes') {
      const texto = url.searchParams.get('texto')
      consultas.push({ texto, empresaId: url.searchParams.get('empresaId') })
      if (falharSugestoes) return route.fulfill({ status: 500, json: { error: { message: 'Fora do ar.' } } })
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
    assert.equal(await numero.inputValue(), '1000', 'número do texto digitado')
    await modal.getByText('CEP conferido').waitFor()
    assert.equal(await modal.getByRole('textbox', { name: 'CEP', exact: true }).inputValue(), '01310-100')
    assert.equal(await modal.locator('img[src*="tile.openstreetmap.org"]').count() > 0, true, 'azulejos do mapa')
    assert.equal(await modal.getByRole('group', { name: /Mapa de Avenida Paulista/ }).count(), 1, 'mapa no topo')
    assert.equal(await modal.getByRole('link', { name: '© OpenStreetMap' }).getAttribute('href'), 'https://www.openstreetmap.org/copyright')
    await print('confirmacao-com-mapa')
    // Editar o CEP tira o selo de conferido; voltar ao mesmo CEP devolve.
    await modal.getByRole('textbox', { name: 'CEP', exact: true }).fill('02000-000')
    assert.equal(await modal.getByText('CEP conferido').count(), 0, 'CEP editado perde o selo')
    await modal.getByRole('textbox', { name: 'CEP', exact: true }).fill('01310-100')
    await modal.getByText('CEP conferido').waitFor()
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
    assert.equal(await modal.getByText('CEP conferido').count(), 0)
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
    await modal.getByText('CEP conferido').waitFor()
    await modal.getByRole('textbox', { name: 'Número', exact: true }).fill('12')
    await botaoGravar(modal).click()
    await modal.waitFor({ state: 'detached' })
    assert.equal(escritas.at(-1).corpo.cep, '01305000')
    assert.equal(escritas.at(-1).corpo.numero, '12')

    // 5. Sem resultado: mensagem curta e Preencher à mão; a ação fica também embaixo do campo.
    ;({ modal } = await abrirNovoEndereco())
    await campoBusca(modal).pressSequentially('zzz rua inexistente')
    await modal.getByText('Nada achado para zzz rua inexistente').waitFor()
    await print('sem-resultado')
    await modal.getByRole('status').getByRole('button', { name: 'Preencher à mão', exact: true }).click()
    await modal.getByRole('textbox', { name: 'Rua ou avenida', exact: true }).waitFor()
    assert.equal(await modal.getByRole('textbox', { name: 'Rua ou avenida', exact: true }).inputValue(), '', 'formulário vazio')
    await print('formulario-completo')
    await modal.getByRole('button', { name: 'Cancelar', exact: true }).click()
    await modal.getByRole('button', { name: 'Descartar', exact: true }).click()
    await modal.waitFor({ state: 'detached' })

    // 6. Serviço fora (500): mensagem honesta e queda para o formulário.
    falharSugestoes = true
    ;({ modal } = await abrirNovoEndereco())
    await campoBusca(modal).pressSequentially('Avenida Paulista')
    await modal.getByText('Não consegui consultar os endereços agora.').waitFor()
    await modal.getByRole('status').getByRole('button', { name: 'Preencher à mão', exact: true }).click()
    await modal.getByRole('textbox', { name: 'Rua ou avenida', exact: true }).waitFor()
    falharSugestoes = false
    await modal.getByRole('button', { name: 'Cancelar', exact: true }).click()
    await modal.getByRole('button', { name: 'Descartar', exact: true }).click()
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
    await modal.getByRole('button', { name: 'Descartar', exact: true }).click()
    await modal.waitFor({ state: 'detached' })

    // 9. Editar campos preserva os dados; Voltar à busca mantém o texto.
    ;({ modal } = await abrirNovoEndereco())
    await campoBusca(modal).pressSequentially('Rua Augusta')
    await modal.getByRole('option', { name: /Rua Augusta/ }).first().click()
    await modal.getByText('CEP conferido').waitFor()
    await modal.getByRole('button', { name: 'Editar campos', exact: true }).click()
    assert.equal(await modal.getByRole('textbox', { name: 'Rua ou avenida', exact: true }).inputValue(), 'Rua Augusta')
    assert.equal(await modal.getByRole('textbox', { name: 'CEP', exact: true }).inputValue(), '01305-000')
    await modal.getByRole('button', { name: 'Voltar à busca', exact: true }).click()
    assert.equal(await campoBusca(modal).inputValue(), 'Rua Augusta', 'busca mantém o texto')

    // 10. Descarte com texto na busca pede confirmação.
    await campoBusca(modal).fill('algo digitado')
    await modal.getByRole('button', { name: 'Cancelar', exact: true }).click()
    await modal.getByRole('button', { name: 'Descartar', exact: true }).waitFor()
    await modal.getByRole('button', { name: 'Continuar editando', exact: true }).click()
    await modal.getByRole('button', { name: 'Cancelar', exact: true }).click()
    await modal.getByRole('button', { name: 'Descartar', exact: true }).click()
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
  for (const variante of VARIANTES) await rodarVariante(variante)
  writeFileSync(resolve(raiz, 'resultado-navegador.json'), JSON.stringify(resultados, null, 2))
  console.log(`#4043 navegador: ${resultados.length} variantes; ${resultados.map(r => `${r.variante}: ${r.prints} prints, ${r.posts} gravações`).join('; ')}`)
} finally {
  await browser.close()
}
