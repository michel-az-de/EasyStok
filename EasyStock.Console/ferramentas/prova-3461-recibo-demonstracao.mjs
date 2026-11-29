/* eslint-disable no-console */
// #3461: no modo demonstração (sem API) o recibo de "Pagamento confirmado" sai preenchido com o pedido simulado,
// na prévia usa os exemplos, e sem dado cai no texto antigo, como o servidor. Nunca uma {chave} crua na tela.
import assert from 'node:assert/strict'
import { registerHooks } from 'node:module'

registerHooks({
  resolve(especificador, contexto, proximo) {
    if (especificador.startsWith('.') && !/\.[a-z]+$/i.test(especificador)) {
      try { return proximo(especificador + '.js', contexto) } catch { /* cai no original */ }
    }
    return proximo(especificador, contexto)
  },
})
const automacao = await import('../src/dominio/automacao.js')
const { GATILHOS, REGRAS_PADRAO, textoDaRegra, contextoDePrevia, reciboDoPedido, EXEMPLOS_DO_RECIBO } = automacao
const CRU = /\{[^}]*\}/

const recibo = REGRAS_PADRAO.find((r) => r.id === 'recibo')
const cardapio = [{ sku: 'pizza', nome: 'Pizza', preco: 40 }]
const AGORA = Date.UTC(2026, 10, 29, 15, 0)
const conversa = {
  id: 'c1', nome: 'Maria Souza',
  pedido: { numero: '12', itens: [{ sku: 'pizza', qtd: 2 }], cobranca: { valor: 80, meio: 'pix' } },
}

// Pedido simulado com dados: recibo preenchido.
const comDados = textoDaRegra(recibo, { ...contextoDePrevia(conversa, '14:00 às 15:00', AGORA), ...reciboDoPedido(conversa.pedido, cardapio, AGORA) }).replace(/ /g, ' ')
assert.doesNotMatch(comDados, CRU, 'pedido simulado: nenhuma {chave} crua')
for (const parte of ['pedido 12', '2x Pizza', 'R$ 80,00', 'Pix', '29/11 às 12:00']) assert.ok(comDados.includes(parte), `pedido simulado leva "${parte}": ${comDados}`)

// Prévia: com os exemplos.
const previa = textoDaRegra(recibo, { ...contextoDePrevia(null, null), ...EXEMPLOS_DO_RECIBO })
assert.doesNotMatch(previa, CRU, 'prévia: nenhuma {chave} crua')

// Sem dado do recibo (contexto só com nome, pedido e faixa): texto antigo, como o servidor.
const semDados = textoDaRegra(recibo, { nome: 'Maria', pedido: '12', faixa: '14:00' })
assert.equal(semDados, 'Oi, Maria! Pagamento recebido. Seu pedido está confirmado para 14:00.', 'sem dado: texto antigo')
assert.deepEqual(reciboDoPedido({ numero: '1', itens: [], cobranca: null }, cardapio, AGORA), {}, 'pedido sem itens ou cobrança: nada')

// Contrato do servidor (RegraAutomatica.Renderizar): texto com chave do recibo e recibo incompleto cai no texto sem
// recibo, seja o padrão ou o da loja; só o padrão sem a forma usa o texto sem a forma. Nunca chave crua.
const SEM_RECIBO = 'Oi, Maria! Pagamento recebido. Seu pedido está confirmado para 14:00.'
const ctxSemRecibo = { nome: 'Maria', pedido: '12', faixa: '14:00' }
const propria = textoDaRegra({ ...recibo, texto: 'Total {total}.' }, ctxSemRecibo)
assert.equal(propria, SEM_RECIBO, 'texto da loja com chave do recibo e sem valor cai no texto sem recibo')
assert.doesNotMatch(propria, CRU, 'texto da loja sem valor: nenhuma {chave} crua')
const completo = { ...ctxSemRecibo, itens: '2x Pizza', total: 'R$ 80,00', forma_pagamento: 'Pix', data: '29/11 às 09:30' }
assert.equal(textoDaRegra({ ...recibo, texto: 'Obrigada {nome}! Total {total}' }, completo), 'Obrigada Maria! Total R$ 80,00', 'texto da loja com os valores sai como ela escreveu')
const { forma_pagamento: _f, ...semForma } = completo
assert.equal(textoDaRegra(recibo, semForma), 'Oi, Maria! Pagamento recebido do pedido 12: 2x Pizza, total R$ 80,00 em 29/11 às 09:30. Pronto para 14:00.', 'padrão sem a forma sai sem a forma')
assert.equal(textoDaRegra({ ...recibo, texto: 'Total {total} em {forma_pagamento}.' }, semForma), SEM_RECIBO, 'texto da loja sem a forma cai no texto sem recibo')
const { pedido: _p, ...semPedido } = completo
assert.equal(textoDaRegra(recibo, semPedido), SEM_RECIBO, 'sem {pedido} cai no texto sem recibo')
assert.equal(textoDaRegra({ ...recibo, texto: 'Oi {nome}!' }, { nome: 'Maria' }), 'Oi Maria!', 'texto sem chave do recibo não cai')
assert.equal(textoDaRegra({ gatilho: GATILHOS.POS_ENTREGA, texto: 'Total {total}.' }, {}), 'Total {total}.', 'outro gatilho: sai escrito')

// Achado 1: a prévia do editor (analisarAutomatica) mostra o que ela digitou, com os exemplos do recibo.
const TEXTO_DONA = 'Obrigada {nome}! Total {total}'
const { analisarAutomatica } = automacao
const faixaPrevia = '14:00 às 15:00'
const partesDaPrevia = (texto, regra = recibo) => analisarAutomatica({
  regra, texto, fonteApi: false, editavel: true, valores: {}, contexto: contextoDePrevia(conversa, faixaPrevia),
}).partes.map((p) => p.texto).join('').replace(/ /g, ' ')
assert.equal(partesDaPrevia(TEXTO_DONA), 'Obrigada Maria! Total R$ 80,00', 'prévia: o que ela digitou, preenchido')
assert.doesNotMatch(partesDaPrevia(recibo.texto), CRU, 'prévia do padrão: nenhuma {chave} crua')
assert.match(partesDaPrevia(recibo.texto), /2x Pizza/, 'prévia do padrão: itens de exemplo')

// Achado 3: os três caminhos reais da simulação, pelas funções públicas.
const { reducer, estadoInicial } = await import('../src/aplicacao/reducer.js')
const acao = await import('../src/aplicacao/acoes.js')
const catalogo = await import('../src/infra/catalogo.js')
const { respostaParaMensagemDeCliente } = await import('../src/dominio/simulacoes.js')
const brl = (v) => new Intl.NumberFormat('pt-BR', { style: 'currency', currency: 'BRL' }).format(v).replace(/ /g, ' ')
const T0 = Date.parse('2026-11-29T12:00:00-03:00')
const EMISSAO = { identificador: 'tx-pix', copiaECola: 'copia', link: 'https://pix.exemplo/1', meio: 'pix' }
const conversaSim = {
  id: 'c1', cadastroId: 'cad-1', nome: 'Maria Souza', canal: 'WhatsApp', estado: 'Em atendimento',
  conta: 'cliente', responsavel: 'Thatiane', mensagens: [], bloqueio: null, cliente: { notas: [], tags: [] },
  pedido: {
    numero: '2026-0902', estado: 'aguardando', janela: 'j3', entregador: null, meio: null,
    itens: [{ sku: 'LAS-CLA', qtd: 2, obs: '' }], agradecimentoEnviado: false, pagamentos: [], cobranca: null,
  },
}
const catalogoSim = { canais: catalogo.CANAIS, cardapio: catalogo.CARDAPIO, janelas: catalogo.JANELAS_ENTREGA, linhas: catalogo.LINHAS_PRODUTO }
const comRegras = (regras) => {
  const inicio = estadoInicial({ conversas: [conversaSim], catalogo: catalogoSim, regras, modoAgente: 'sugerir' })
  return reducer(inicio, { tipo: acao.GERAR_PEDIDO, id: 'c1', agora: T0, mensagemId: 'g1', cobrancaId: 'g2', emissao: EMISSAO })
}
const textoDoRecibo = (estado) => estado.conversas[0].mensagens.filter((m) => m.automatica && m.regra === 'recibo').at(-1)?.texto.replace(/ /g, ' ')
const exigeRecibo = (texto, rotulo) => {
  assert.ok(texto, `${rotulo}: saiu o recibo`)
  assert.doesNotMatch(texto, CRU, `${rotulo}: sem {chave} crua`)
  assert.doesNotMatch(texto, /Pagamento recebido\. Seu pedido/, `${rotulo}: não caiu no texto antigo`)
}
const REGRAS = REGRAS_PADRAO
const regrasDaDona = REGRAS.map((r) => (r.id === 'recibo' ? { ...r, texto: TEXTO_DONA } : r))
for (const [rotulo, regras, esperado] of [['padrão', REGRAS, null], ['da dona', regrasDaDona, 'Total']]) {
  const gerado = comRegras(regras)
  const valor = gerado.conversas[0].pedido.cobranca.valor
  const nomeProduto = catalogo.CARDAPIO.find((p) => p.sku === 'LAS-CLA').nome
  const confere = (texto, via) => {
    exigeRecibo(texto, `${via} (${rotulo})`)
    assert.ok(texto.includes(brl(valor)), `${via} (${rotulo}) traz o total ${brl(valor)}: ${texto}`)
    if (esperado == null) assert.ok(texto.includes(`2x ${nomeProduto}`), `${via} (${rotulo}) traz os itens: ${texto}`)
    else assert.ok(texto.startsWith('Obrigada Maria! Total'), `${via} (${rotulo}) mantém o texto da dona: ${texto}`)
  }
  // pagamentoPix.js: CONFIRMAR_PAGAMENTO
  confere(textoDoRecibo(reducer(gerado, { tipo: acao.CONFIRMAR_PAGAMENTO, id: 'c1', agora: T0 + 60000, mensagemId: 'p1', valorPago: null })), 'CONFIRMAR_PAGAMENTO')
  // casos/simulacao.js: SIMULAR_PAGAMENTO
  confere(textoDoRecibo(reducer(gerado, { tipo: acao.SIMULAR_PAGAMENTO, id: 'c1', agora: T0 + 60000, mensagemId: 'p2' })), 'SIMULAR_PAGAMENTO')
  // dominio/simulacoes.js: comprovante do cliente com cobrança pendente
  const resposta = respostaParaMensagemDeCliente({
    conversaComMensagem: gerado.conversas[0], primeiraMensagemDoCliente: false, cadastroConhecido: true,
    comprovante: true, catalogo: catalogoSim, regras, agora: T0 + 60000,
  })
  confere(resposta.respostaAutomatica?.texto.replace(/ /g, ' '), 'comprovante do cliente')
}

// Todo texto padrão renderizado com o contexto da prévia da demonstração não deixa {chave} crua.
for (const regra of REGRAS_PADRAO) {
  const ctx = { ...contextoDePrevia(conversa, '14:00 às 15:00', AGORA), abre: 'amanhã às 11:00', ...reciboDoPedido(conversa.pedido, cardapio, AGORA) }
  assert.doesNotMatch(textoDaRegra(regra, ctx), CRU, `regra ${regra.id}: nenhuma {chave} crua`)
}

// B: sugestão e bloqueio usam as chaves do gatilho.
const PAGO = GATILHOS.PAGAMENTO_CONFIRMADO
assert.equal(automacao.sugestaoDeVariavel('Total', PAGO), 'total', 'B: {Total} sugere {total} em pagamento confirmado')
assert.equal(automacao.sugestaoDeVariavel('Total'), null, 'B: sem gatilho, {Total} não tem sugestão')
assert.equal(
  automacao.bloqueioDaAutomatica('Oi {Total}.', true, PAGO),
  'Escreva {total} no lugar de {Total}: o EasyStok só preenche {nome}, {pedido}, {faixa}, {itens}, {total}, {forma_pagamento} e {data}.',
  'B: bloqueio lista as chaves do gatilho',
)
assert.match(automacao.bloqueioDaAutomatica('Oi {Nome}.', true, GATILHOS.POS_ENTREGA), /só preenche \{nome\}, \{pedido\} e \{faixa\}\.$/, 'B: outros gatilhos seguem com as três')

console.log('prova-3461 ok')
