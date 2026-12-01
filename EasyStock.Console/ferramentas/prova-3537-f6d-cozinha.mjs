// #3537 F6d: a tela de sucesso só diz o que a API fez com o pedido. Premissa lida na API: o pedido "na entrega" (o Pago
// agora é gerado assim) passa por TrocarFormaPagamentoPedidoUseCase.ColocarNaFilaAsync na própria geração. Sem sinal
// (hoje e amanhã, PlanoPagamentoEncomenda), sai de AguardandoPagamento sem esperar baixa: vai para Aguardando ou, com
// RequerAprovacao, para AguardandoAprovacaoBaba, que a fila padrão da cozinha (ListarPedidosKdsUseCase) não lista.
import assert from 'node:assert/strict'
import { readFileSync } from 'node:fs'
import { resolve } from 'node:path'
import { registerHooks } from 'node:module'

// O domínio importa sem extensão, como o Vite resolve.
registerHooks({
  resolve(especificador, contexto, proximo) {
    try { return proximo(especificador, contexto) } catch (erro) {
      if (!especificador.startsWith('.')) throw erro
      return proximo(`${especificador}.js`, contexto)
    }
  },
})

const { destinoNaCozinha } = await import('../src/dominio/novoPedido.js')
const fonte = (arquivo) => readFileSync(resolve(import.meta.dirname, '../src', arquivo), 'utf8')

const hoje = '2026-11-30'
const amanha = '2026-12-01'
const depois = '2026-12-02'
const para = (data, extra = {}) => destinoNaCozinha({ meio: 'maquininha', janela: `janela-manha|${data}`, hoje, amanha, ...extra })
const semBaixa = { pagoAgora: true, baixaPendente: true }

assert.equal(para(hoje, semBaixa), 'producao', 'Pago agora para hoje já está na cozinha, mesmo sem a baixa')
assert.equal(para(amanha, semBaixa), 'producao', 'para amanhã também')
assert.equal(para(depois, semBaixa), 'a_confirmar', 'com sinal (2 dias ou mais) espera o pagamento')
assert.equal(para(hoje, { ...semBaixa, baixaParada: true }), 'a_confirmar', 'baixa parada (cancelado ou situação desconhecida) não afirma produção')
assert.equal(para(hoje, { requerAprovacao: true }), 'aprovacao', 'na entrega que espera aprovação não está na cozinha')
assert.equal(para(hoje, { ...semBaixa, baixaParada: true, requerAprovacao: true }), 'aprovacao', 'Pago agora que espera aprovação também não')
assert.equal(para(depois, { requerAprovacao: true }), 'agenda', 'com sinal, segue aguardando pagamento')

const sucesso = fonte('features/novo-pedido/PedidoRegistrado.jsx')
assert.match(sucesso, /baixaParada: pagamento\?\.estado === 'parado'/, 'a tela informa a baixa parada')
assert.match(sucesso, /requerAprovacao: registrado\.requerAprovacao/, 'a tela informa a aprovação pendente')
assert.match(sucesso, /aprovacao: 'Aguardando aprovação, ainda fora da cozinha'/, 'texto da aprovação pendente')
assert.match(fonte('app/NovoPedidoJanela.jsx'), /requerAprovacao: pedidoNovo\.requerAprovacao/, 'o dado vem do pedido relido da API')
console.log('ok prova-3537-f6d: o destino na cozinha segue o que a API faz na geração')
