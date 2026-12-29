// #3537 (F2): Novo pedido em tela cheia, cliente LD/CL com cadastro e endereços, e cadastro mesclado antes de gerar.
// Sem servidor: a API do cadastro e o gerar pedido são dublês.
//   node --import ./ferramentas/ambienteDoVite.mjs ferramentas/prova-3537-tela-cheia.mjs
import assert from 'node:assert/strict'
import { readFileSync } from 'node:fs'
import { registerHooks } from 'node:module'

registerHooks({
  resolve(s, c, next) { if (s.startsWith('.') && !/\.[a-z]+$/i.test(s)) { try { return next(s + '.js', c) } catch { /* resolução original */ } } return next(s, c) },
  load(url, c, next) { return url.endsWith('/infra/fonteDados.js') ? { format: 'module', shortCircuit: true, source: "export const FONTE_API = true; export const API_BASE = ''" } : next(url, c) },
})

const { escolhaDeEndereco, textoDoEnderecoSalvo } = await import('../src/dominio/novoPedido.js')
const { corpoDoPedido, corpoDaSimulacao } = await import('../src/infra/api/comandaApi.js')
const { registrarDaJanela, rascunhoDaMontagem, restaurarRascunho } = await import('../src/aplicacao/janelaDoPedido.js')
const { salvarCadastroDoNovoPedido, dadosNaTela } = await import('../src/aplicacao/clienteDoNovoPedido.js')
const ler = (p) => readFileSync(new URL(`../src/${p}`, import.meta.url), 'utf8')

const enderecos = [
  { id: 'e2', logradouro: 'Rua B', numero: '2', padrao: false },
  { id: 'e1', logradouro: 'Rua A', numero: '10', bairro: 'Centro', cep: '01000000', padrao: true },
]

// 1. O padrão vem escolhido; "Outro endereço" (null) é respeitado; o que saiu do cadastro volta ao padrão.
{
  assert.equal(escolhaDeEndereco(enderecos, undefined), 'e1')
  assert.equal(escolhaDeEndereco(enderecos, 'e2'), 'e2')
  assert.equal(escolhaDeEndereco(enderecos, null), null)
  assert.equal(escolhaDeEndereco(enderecos, 'removido'), 'e1')
  assert.equal(escolhaDeEndereco([], undefined), null)
  assert.equal(escolhaDeEndereco([{ id: 'e2', padrao: false }], undefined), null, 'sem padrão, nada é escolhido pela tela')
  assert.equal(textoDoEnderecoSalvo(enderecos[1]), 'Rua A, 10 · Centro · CEP 01000-000')
}

// 2. Endereço salvo vai como `enderecoId` na simulação e no pedido; digitado não manda o campo.
{
  const pedido = { itens: [{ sku: 'a', qtd: 1 }], meio: 'pix' }
  assert.equal(corpoDoPedido({ ...pedido, enderecoId: 'e1' }).enderecoId, 'e1')
  assert.equal(corpoDaSimulacao({ ...pedido, enderecoId: 'e1' }).enderecoId, 'e1')
  for (const enderecoId of [undefined, null]) {
    assert.equal('enderecoId' in corpoDoPedido({ ...pedido, enderecoId }), false)
    assert.equal('enderecoId' in corpoDaSimulacao({ ...pedido, enderecoId }), false)
  }
}

const gravador = () => {
  const chamadas = []
  return { chamadas, acoes: { gerarPedido: async (...args) => { chamadas.push(args); return { pedidoId: 'p1' } }, fecharAvisoApi: () => {} } }
}
const janela = { conversaId: 'c1', clienteId: 'cli1' }

// 3. O Registrar leva o endereço escolhido; sem escolha, a chamada segue como antes.
{
  const a = gravador()
  await registrarDaJanela({ acoes: a.acoes, janela, meio: 'pix', enderecoId: 'e1' })
  await registrarDaJanela({ acoes: a.acoes, janela, meio: 'pix', enderecoId: null })
  assert.deepEqual(a.chamadas, [['c1', 'pix', true, { enderecoId: 'e1' }], ['c1', 'pix', true]])
  assert.match(ler('aplicacao/api/comanda.js'), /criarPedido\(id, meio, enviarAoCliente, enderecoId && pedido \? \{ \.\.\.pedido, enderecoId \} : pedido\)/, 'o POST leva o enderecoId recebido')
}

// 4. Cadastro: só o que mudou na tela passa por cima do relido; e-mail, documento e observações ficam.
const visto = { id: 'cli1', revisao: 3, nome: 'Ana', telefone: '11988887777', email: 'ana@exemplo.test', documento: '12345678909', observacoes: 'portão azul' }
{
  const idas = []
  const api = {
    ler: async (...args) => { idas.push(['ler', args[1]]); return { ...visto, revisao: 4, observacoes: 'mudou em outro lugar' } },
    salvar: async (tela, dados) => { idas.push(['salvar', tela, dados]) },
  }
  assert.deepEqual(await salvarCadastroDoNovoPedido({ visto, tela: dadosNaTela(visto), contexto: {}, ...api }), { ok: true })
  assert.deepEqual(await salvarCadastroDoNovoPedido({ visto: null, tela: null, contexto: {}, ...api }), { ok: true })
  assert.equal(idas.length, 0, 'sem mudança na tela, nada é lido nem gravado')
  const r = await salvarCadastroDoNovoPedido({ visto, tela: { ...dadosNaTela(visto), nome: 'Ana Maria' }, contexto: {}, ...api })
  assert.deepEqual(r, { ok: true, salvo: true })
  assert.deepEqual(idas.map((i) => i[0]), ['ler', 'salvar'], 'relê o detalhe antes do PATCH')
  const [, tela, dados] = idas[1]
  assert.equal(tela, 'clientes')
  assert.equal(dados.nome, 'Ana Maria')
  assert.equal(dados.email, visto.email)
  assert.equal(dados.documento, visto.documento)
  assert.equal(dados.observacoes, 'mudou em outro lugar')
  assert.equal(dados.revisao, 4)
}

// 5. 409 (ou qualquer falha) no cadastro não gera pedido; salvo o cadastro, o pedido sai.
{
  const tela = { ...dadosNaTela(visto), email: 'nova@exemplo.test' }
  const conflito = Object.assign(new Error('conflito'), { status: 409, codigo: 'CLIENTE_ALTERADO' })
  for (const { motivo, ...api } of [
    { ler: async () => visto, salvar: async () => { throw conflito }, motivo: 'O cadastro mudou em outro lugar. Confira os dados e registre de novo.' },
    { ler: async () => { throw Object.assign(new Error('Sem rede.'), { status: 0 }) }, salvar: async () => assert.fail('sem leitura não grava'), motivo: 'O cadastro não foi salvo. Sem rede.' },
  ]) {
    const a = gravador()
    const r = await registrarDaJanela({ acoes: a.acoes, janela, meio: 'pix', antesDeGerar: () => salvarCadastroDoNovoPedido({ visto, tela, contexto: {}, ...api }) })
    assert.equal(r.erro, motivo)
    assert.equal(a.chamadas.length, 0, 'pedido não gerado')
  }
  const a = gravador()
  const r = await registrarDaJanela({ acoes: a.acoes, janela, meio: 'pix', antesDeGerar: () => salvarCadastroDoNovoPedido({ visto, tela, contexto: {}, ler: async () => visto, salvar: async () => {} }) })
  assert.equal(r.ok, true)
  assert.equal(a.chamadas.length, 1)
}

// 6. O rascunho guarda a escolha do endereço.
{
  const prato = [{ sku: 'a', nome: 'A', preco: 1, ativo: true }]
  const comEscolha = rascunhoDaMontagem(janela, { itens: [{ sku: 'a', qtd: 1 }], enderecoId: 'e2' })
  assert.equal(restaurarRascunho(comEscolha, prato).enderecoId, 'e2')
  const semEscolha = rascunhoDaMontagem(janela, { itens: [{ sku: 'a', qtd: 1 }] })
  assert.equal('enderecoId' in semEscolha, false)
  assert.equal('enderecoId' in restaurarRascunho(semEscolha, prato), false)
}

// 7. Tela cheia sem trocar a hash, combo de cliente no começo do formulário e cadastro salvo antes de gerar.
{
  const jsx = ler('app/NovoPedidoJanela.jsx')
  const cliente = ler('features/novo-pedido/ClienteDoPedido.jsx')
  assert.match(jsx, /<Casca titulo=\{titulo\}[^>]*telaCheia>/)
  assert.match(jsx, /: Modal\), \[area\]\)/, 'sem a área do Console (Balcão) a casca segue o Modal')
  assert.ok(jsx.indexOf('<ClienteDoPedido') < jsx.indexOf('>Itens do pedido</h3>'), 'o cliente abre o formulário')
  assert.match(jsx, /antesDeGerar: cadastro\.salvar/)
  assert.match(cliente, /<BuscaComSugestoes /)
  assert.match(cliente, /pedirCelular/)
  // Só dois botões trocam a hash: "Abrir o pedido em andamento" (#3537 F3, Atendimento) e "Ver em Pedidos" (#4133).
  const semOsBotoes = jsx.replace("window.location.hash = hashDoModulo('atendimento', 'balcao')", '')
    .replace("window.location.hash = hashDoRecorteDePedidos('mais-recentes')", '')
  assert.doesNotMatch(semOsBotoes + cliente, /location\.hash|#\/m\//, 'a janela não troca a hash, salvo os dois botões')
  assert.match(ler('componentes/Modal.jsx'), /telaCheia && css\.telaCheia/)
  assert.match(ler('componentes/Modal.module.css'), /\.caixa\.telaCheia \{[^}]*100dvh/)
}

console.log('prova-3537-tela-cheia: ok')
