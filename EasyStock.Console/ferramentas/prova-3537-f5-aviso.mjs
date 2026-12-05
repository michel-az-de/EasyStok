// #3537 F5: aviso ao cliente (recibo por resposta da API, sem repetir o que saiu), comanda aberta (quais entram no
// aviso e como viram linhas do pedido) e regra de "sem travessão" no texto que a tela mostra.
import assert from 'node:assert/strict'
import { readFileSync } from 'node:fs'
import { resolve } from 'node:path'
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
const ler = (caminho) => readFileSync(resolve(raiz, caminho), 'utf8')
const tela = ler('app/NovoPedidoJanela.jsx')
const sucesso = ler('features/novo-pedido/PedidoRegistrado.jsx')
const cssSucesso = ler('features/novo-pedido/pedidoRegistrado.module.css')
const cssTela = ler('app/novoPedidoJanela.module.css')

const dominio = await import('../src/dominio/novoPedido.js')
const avisos = await import('../src/aplicacao/novoPedidoAvisos.js')

// 1. Recibo: cada situação da API vira texto que diz o que saiu e o que não foi repetido.
assert.match(dominio.textoDoRecibo({ situacao: 'enviado', pdfEnviado: true }), /com o PDF/, 'enviado com PDF')
assert.match(dominio.textoDoRecibo({ situacao: 'enviado', pdfEnviado: false }), /O PDF não saiu/, 'enviado em texto diz que o PDF não saiu')
assert.match(dominio.textoDoRecibo({ situacao: 'na_fila' }), /fila de avisos/, 'na fila diz a fila')
assert.match(dominio.textoDoRecibo({ situacao: 'ja_enviado' }), /Nada foi repetido/, 'já enviado não repete')
assert.match(dominio.textoDoRecibo({ situacao: 'em_andamento' }), /ainda está em envio/, 'em andamento pede espera')
assert.match(dominio.textoDoRecibo({ situacao: 'incerto' }), /Não foi repetido para não duplicar/, 'incerto não repete')
assert.match(dominio.textoDoRecibo({ situacao: 'nova' }), /não foi reconhecida/, 'situação desconhecida não afirma envio')

// 2. Recusa: a causa aparece com o texto da API traduzido; sem resposta, não afirma nada.
assert.match(dominio.textoDaRecusaDoRecibo({ status: 409, codigo: 'sem_celular' }), /não tem celular/, 'sem celular')
assert.match(dominio.textoDaRecusaDoRecibo({ status: 503, codigo: 'canal_indisponivel' }), /fora do ar/, 'canal fora do ar')
assert.match(dominio.textoDaRecusaDoRecibo({ status: 409, codigo: 'pagamento_pendente' }), /pagamento ainda está pendente/, 'pagamento pendente')
assert.match(dominio.textoDaRecusaDoRecibo({ status: 0 }), /Não foi possível confirmar se o recibo saiu/, 'sem resposta não afirma')

// 3. Comanda aberta: vencida e sem edição fica de fora; as demais entram no aviso, e a sem itens nunca entra.
const agora = Date.parse('2026-11-30T12:00:00Z')
const futura = '2026-11-30T14:00:00Z'
const vencida = '2026-11-30T10:00:00Z'
const itens = [{ cardapioItemId: 'x', variacaoId: null, nome: 'Bolo', qtd: 1, preco: 10, observacao: null }]
const aberta = { linkId: 'a', expiraEm: futura, podeEditar: false, selecao: itens }
const vencidaSemEdicao = { linkId: 'b', expiraEm: vencida, podeEditar: false, selecao: itens }
const vencidaComEdicao = { linkId: 'c', expiraEm: vencida, podeEditar: true, selecao: itens }
const semItens = { linkId: 'd', expiraEm: futura, podeEditar: true, selecao: [] }
const naTela = dominio.comandasAbertas([aberta, vencidaSemEdicao, vencidaComEdicao, semItens], agora).map((c) => c.linkId)
assert.deepEqual(naTela, ['a', 'c'], 'vencida sem edição não entra; sem itens não entra')

// 4. Linhas da comanda no formato do pedido da janela: prato simples usa o cardapioItemId, porção usa sku~variação.
assert.deepEqual(dominio.linhasDaComanda({ selecao: [
  { cardapioItemId: 'x', variacaoId: null, qtd: 2, observacao: 'sem sal' },
  { cardapioItemId: 'y', variacaoId: 'v1', qtd: 1, observacao: null },
] }), [{ sku: 'x', qtd: 2, obs: 'sem sal' }, { sku: 'y~v1', qtd: 1, obs: '' }], 'linhas do pedido')

// 5. Texto da tela sem travessão (D13) e sem borda colorida só à esquerda (D14) no que a F5 acrescenta.
const textos = [
  dominio.textoDoRecibo({ situacao: 'enviado', pdfEnviado: false }), dominio.textoDoRecibo({ situacao: 'na_fila' }),
  dominio.textoDoRecibo({ situacao: 'incerto' }), dominio.textoDaRecusaDoRecibo({ status: 409, codigo: 'sem_celular' }),
  dominio.textoDaRecusaDoRecibo({ status: 0 }), avisos.TENTAR_DE_NOVO,
]
for (const t of textos) assert.doesNotMatch(t, /[—–]/, `sem travessão: ${t}`)
for (const css of [cssSucesso, cssTela]) assert.doesNotMatch(css, /border-left\s*:\s*\d+px\s+solid/, 'sem borda colorida só à esquerda')

// 6. Tela: o aviso ao cliente aparece na tela de sucesso, a comanda aberta é oferecida antes de gerar e o descarte pede confirmação.
assert.match(sucesso, /data-aviso-cliente/, 'o ponto de aviso existe na tela de sucesso')
assert.match(sucesso, /aoEnviarRecibo/, 'a tela de sucesso manda o recibo pelo handler')
assert.match(tela, /usar esta comanda|Usar esta comanda/i, 'oferece usar a comanda')
assert.match(tela, /Descartar/, 'oferece descartar a comanda')
assert.match(tela, /descartarComandaCliente/, 'o descarte chama o DELETE da comanda')
assert.match(tela, /Confirmar descarte/, 'o descarte pede confirmação')

console.log('ok aviso F5: 6 blocos (recibo, recusa, comanda aberta, linhas, texto e tela)')
