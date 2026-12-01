// #3537 F4s: a tela de sucesso do Novo pedido. Mostra número, cliente, itens e total; recibo e canhoto pelas ações de
// impressão do Console; destino na cozinha pela regra atual; link para o pedido na cozinha (#3539); Concluir fecha e
// devolve o foco. Não envia nada ao cliente (é a F5): o aviso só marca o lugar. Não toca no cardápio.
import { readFileSync } from 'node:fs'
import { resolve } from 'node:path'
import assert from 'node:assert/strict'
import { registerHooks } from 'node:module'

registerHooks({
  resolve(spec, contexto, proximo) {
    if (spec.startsWith('.') && !/\.[a-z]+$/i.test(spec)) {
      try { return proximo(spec + '.js', contexto) } catch { /* resolução normal */ }
    }
    return proximo(spec, contexto)
  },
})

const raiz = resolve(import.meta.dirname, '../src')
// Arquivo que ainda não existe lê vazio: a prova falha na asserção do que falta, não numa leitura.
const ler = (caminho) => { try { return readFileSync(resolve(raiz, caminho), 'utf8') } catch { return '' } }
const tela = ler('app/NovoPedidoJanela.jsx')
const sucesso = ler('features/novo-pedido/PedidoRegistrado.jsx')
const estilo = ler('features/novo-pedido/pedidoRegistrado.module.css')

const { destinoNaCozinha } = await import('../src/dominio/novoPedido.js')
const { MEIOS_NA_ENTREGA, MEIO_PIX_DIRETO } = await import('../src/dominio/cobranca.js')

const hoje = '2026-11-30'
const amanha = '2026-12-01'
const depois = '2026-12-02'
const janelaEm = (data) => `janela-manha|${data}`
const naEntrega = [...MEIOS_NA_ENTREGA][0]

assert.equal(typeof destinoNaCozinha, 'function', 'a regra destinoNaCozinha existe no domínio')
assert.equal(destinoNaCozinha({ pagoAgora: true, meio: MEIO_PIX_DIRETO, janela: janelaEm(depois), hoje, amanha }), 'producao', 'pago agora entra na produção')
assert.equal(destinoNaCozinha({ meio: naEntrega, janela: janelaEm(hoje), hoje, amanha }), 'producao', 'na entrega para hoje entra na produção')
assert.equal(destinoNaCozinha({ meio: naEntrega, janela: janelaEm(amanha), hoje, amanha }), 'producao', 'na entrega para amanhã entra na produção')
assert.equal(destinoNaCozinha({ meio: naEntrega, janela: janelaEm(depois), hoje, amanha }), 'agenda', 'na entrega para depois de amanhã fica na agenda')
assert.equal(destinoNaCozinha({ meio: MEIO_PIX_DIRETO, janela: janelaEm(hoje), hoje, amanha }), 'agenda', 'pix direto sem pagamento fica na agenda')
assert.equal(destinoNaCozinha({ meio: null, janela: null, hoje, amanha }), 'agenda', 'sem janela, fica na agenda')

assert.match(tela, /import \{ PedidoRegistrado \} from '\.\.\/features\/novo-pedido\/PedidoRegistrado'/, 'a tela de sucesso vem de features/novo-pedido')
assert.match(tela, /const \[registrado, setRegistrado\] = useState\(null\)/, 'o registro guarda o resumo para a tela de sucesso')
assert.match(tela, /setRegistrado\(/, 'aoRegistrar mostra a tela de sucesso')
const linhaDoRegistro = tela.split('\n').find((l) => l.includes('aoRegistrar:'))
assert.ok(linhaDoRegistro && !linhaDoRegistro.includes('fechar()'), 'o Registrar não fecha a janela sozinho')
assert.match(tela, /if \(enviandoRef\.current \|\| semCliente\) return/, 'clique duplo em Registrar não gera dois pedidos')
assert.match(tela, /if \(registrado\) return <PedidoRegistrado/, 'com pedido registrado, a tela de sucesso substitui o formulário')
assert.match(tela, /registrandoRef\.current = registrando && !registrado/, 'Voltar do navegador fecha a janela na tela de sucesso')
assert.match(tela, /aoAbrirConversa=\{abrirPedidoEmAndamento\}/, 'o caminho para a conversa segue alcançável')

assert.match(sucesso, /export function PedidoRegistrado/, 'componente PedidoRegistrado exportado')
assert.match(sucesso, /documentoInicial="pedido"/, 'recibo pelo impresso de pedido já existente no Console')
assert.match(sucesso, /documentoInicial="cozinha"/, 'canhoto pela via da cozinha já existente no Console')
assert.match(sucesso, /impressaoDoPedido\(/, 'mesma fonte de impressão do Console, sem gerador novo')
assert.match(sucesso, /ImprimirPedido/, 'impressão pelo componente do Console')
assert.match(sucesso, /destinoNaCozinha\(/, 'destino na cozinha pela regra de domínio')
assert.match(sucesso, /dataIsoNoFuso/, 'hoje e amanhã pelo fuso da loja')
assert.match(sucesso, /href=\{`#\/cozinha\/pedido\/\$\{pedidoId\}`\}/, 'link para o pedido na cozinha (#3539)')
assert.match(sucesso, /data-aviso-cliente/, 'ponto onde o status do aviso aparece (F5)')
assert.match(sucesso, />Concluir</, 'ação Concluir')
assert.match(sucesso, /focoDeVolta=\{focoDeVolta\}/, 'Concluir devolve o foco')
assert.match(sucesso, /aoFechar=\{aoFechar\}/, 'fechar pelo Esc e pelo X usa a mesma ação')
assert.ok(!/enviarAoCliente:\s*true|sendMessage|WhatsApp\.enviar/.test(sucesso), 'a tela não envia nada ao cliente')
assert.ok(!/EscolhaDoCardapio/.test(sucesso), 'não toca no cardápio (fatia seguinte)')
assert.ok(!/—/.test(sucesso), 'sem travessão no texto da tela')
assert.ok(!/border-left\s*:/.test(estilo), 'sem borda só à esquerda (D14)')

console.log('ok prova-3537-f4-sucesso: resultado, impressão do Console, destino na cozinha, link, Concluir e sem envio ao cliente')
