// #3076: o "Novo pedido" aberto pelo Cadastro não seleciona a conversa, e só a seleção lia o dossiê. Sem ele a janela
// não sabia do endereço Padrão nem do celular: o Revisar travava em "Falta cadastrar o endereço" e dizia que a
// cliente não seria avisada. (1) abrir a janela lê o dossiê; (2) o endereço que chega depois preenche o campo vazio,
// sem apagar o que a pessoa digitou. HTTP controlado, sem servidor.
//
//   node ferramentas/prova-3076-dossie-da-janela.mjs
import assert from 'node:assert/strict'
import { registerHooks } from 'node:module'
registerHooks({
  resolve(s, c, next) { if (s.startsWith('.') && !/\.[a-z]+$/i.test(s)) { try { return next(s + '.js', c) } catch { /* resolução original */ } } return next(s, c) },
  load(url, c, next) { return url.endsWith('/infra/fonteDados.js') ? { format: 'module', shortCircuit: true, source: "export const FONTE_API = true; export const API_BASE = ''" } : next(url, c) },
})
globalThis.sessionStorage = { getItem: () => JSON.stringify({ token: 't', expiraEm: Date.now() + 60000, empresa: { id: 'e' } }), setItem() {}, removeItem() {} }

const acao = await import('../src/aplicacao/acoes.js')
const { criarAcoes } = await import('../src/aplicacao/criarAcoes.js')
const { comApi } = await import('../src/aplicacao/acoesApi.js')
const { enderecoQueChegou } = await import('../src/aplicacao/janelaDoPedido.js')

const CLIENTE = 'cccccccc-cccc-cccc-cccc-cccccccccccc'
const dossie = {
  cliente: { id: CLIENTE, nome: 'Gabi Prova', telefone: '+5511987651234' },
  enderecos: [{ id: 'e1', padrao: true, logradouro: 'Rua das Flores', numero: '100', complemento: 'apto 12', bairro: 'Pinheiros', cep: '05422010' }],
  totalPedidos: 0,
}

// 1. Abrir a janela do pedido lê o dossiê e grava o endereço e o celular do cadastro na conversa.
{
  const chamadas = []
  globalThis.fetch = async (url, { method = 'GET' } = {}) => {
    chamadas.push({ metodo: method, url })
    if (url.endsWith('/dossie')) return new Response(JSON.stringify({ data: dossie }), { status: 200 })
    return new Response(JSON.stringify({ data: null }), { status: 200 })
  }
  const despachados = []
  const estadoRef = { current: { conversas: [], catalogo: { cardapio: [], janelas: [], canais: [] }, funcionamento: {}, lojaAberta: true, sincronizacao: { estado: 'ok', aviso: null } } }
  const despachar = (a) => despachados.push(a)
  const agoraRef = { current: Date.parse('2026-11-21T12:00:00Z') }
  const locais = criarAcoes({ despachar, agoraRef, estadoRef, pendentes: { current: [] }, consultarAgente: async () => {}, perguntarAssistente: async () => '', pedirNotificacaoDoNavegador: async () => {} })
  comApi(locais, { despachar, agoraRef, estadoRef }).abrirJanelaDoPedido({ id: 'conv-1', clienteId: CLIENTE, contatoNome: 'Gabi Prova' }, { clienteId: CLIENTE, nome: 'Gabi Prova' })
  await new Promise((r) => setTimeout(r, 20))
  assert.ok(chamadas.some((c) => c.url.endsWith('/conversas/conv-1/dossie')), 'abrir a janela não leu o dossiê')
  const cliente = despachados.find((a) => a.tipo === acao.CLIENTE_DA_API)
  assert.ok(cliente, 'o dossiê não chegou à conversa')
  assert.match(cliente.cliente.endereco, /^Rua das Flores, 100/, 'o endereço Padrão vem do dossiê')
  assert.ok(cliente.cliente.telefone, 'o celular do cadastro vem do dossiê')
}

// 1b. #3537: o estado que as ações leem só muda depois do render. O dossiê pedido ao abrir vale para o vínculo que acabou
// de chegar, inclusive com uma leitura do vínculo antigo em voo ou com a conversa fora do estado.
for (const caso of ['vínculo novo', 'leitura antiga em voo', 'conversa fora do estado']) {
  let leituras = 0
  globalThis.fetch = async (url) => {
    if (!url.endsWith('/dossie')) return new Response(JSON.stringify({ data: null }), { status: 200 })
    leituras += 1
    await new Promise((r) => setTimeout(r, 15))
    return new Response(JSON.stringify({ data: dossie }), { status: 200 })
  }
  const antiga = { id: 'conv-1', clienteId: CLIENTE, vinculoRevisao: 1, mensagens: [], cliente: null }
  const despachados = []
  const estadoRef = { current: { conversas: caso === 'conversa fora do estado' ? [] : [antiga], catalogo: { cardapio: [], janelas: [], canais: [] }, funcionamento: {}, lojaAberta: true, sincronizacao: { estado: 'ok', aviso: null } } }
  const despachar = (a) => despachados.push(a)
  const agoraRef = { current: Date.parse('2026-11-21T12:00:00Z') }
  const locais = criarAcoes({ despachar, agoraRef, estadoRef, pendentes: { current: [] }, consultarAgente: async () => {}, perguntarAssistente: async () => '', pedirNotificacaoDoNavegador: async () => {} })
  const acoes = comApi(locais, { despachar, agoraRef, estadoRef })
  if (caso === 'leitura antiga em voo') acoes.carregarClienteDaConversa('conv-1')
  acoes.abrirJanelaDoPedido({ id: 'conv-1', clienteId: CLIENTE, contatoNome: 'Gabi Prova', vinculoRevisao: 2 }, { clienteId: CLIENTE, nome: 'Gabi Prova' })
  setTimeout(() => { estadoRef.current = { ...estadoRef.current, conversas: [{ ...antiga, vinculoRevisao: 2 }] } }, 2)
  await new Promise((r) => setTimeout(r, 80))
  assert.ok(leituras > 0, `${caso}: o dossiê não foi lido`)
  assert.ok(despachados.some((a) => a.tipo === acao.CLIENTE_DA_API && a.id === 'conv-1'), `${caso}: o dossiê lido foi descartado`)
}

// 2. O endereço que chega depois preenche o campo só enquanto ninguém digitou.
{
  assert.equal(enderecoQueChegou('', 'Rua das Flores, 100'), 'Rua das Flores, 100')
  assert.equal(enderecoQueChegou('   ', 'Rua das Flores, 100'), 'Rua das Flores, 100')
  assert.equal(enderecoQueChegou('Av. Paulista, 1000', 'Rua das Flores, 100'), null, 'não apaga o que a pessoa digitou')
  assert.equal(enderecoQueChegou('', null), null)
}

console.log('prova-3076-dossie-da-janela: ok')

// 3. Ligação na janela (revisão da #3076): o endereço que chega do dossiê passa por `enderecoQueChegou` e vai ao campo;
// "Cadastrar endereço" só trava quando o endereço do cadastro vale (não quando a simulação diz que falta).
{
  const { readFileSync } = await import('node:fs')
  const jsx = readFileSync(new URL('../src/app/NovoPedidoJanela.jsx', import.meta.url), 'utf8')
  assert.match(jsx, /const chegou = enderecoQueChegou\(enderecoTexto, enderecoDoCadastro\)\s*\n\s*if \(chegou\) setEnderecoTexto\(chegou\)/, 'o endereço do dossiê não chega ao campo')
  assert.match(jsx, /disabled=\{cadastrando \|\| !enderecoTexto\.trim\(\) \|\| enderecoValido\}/, 'Cadastrar endereço trava sem o endereço valer')
}
console.log('prova-3076-dossie-da-janela: ligação ok')
