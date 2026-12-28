// #3537 (F1): as regras do Novo pedido em tela cheia que não precisam de navegador. Rótulo LD/CL, cadastro mesclado
// antes do PATCH (que troca o cadastro inteiro), data a partir da janela escolhida, quando avisar o cliente e por qual
// caminho, e o "Pago agora" que não lança duas vezes, mesmo com a resposta perdida.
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
const regras = await import('../src/dominio/novoPedido.js')
const { corpoCliente } = await import('../src/dominio/cadastros.js')
const { observacaoDoPagamentoNaEntrega, MOTIVO_BAIXA_SEM_APROVACAO } = await import('../src/dominio/cobranca.js')
const { formaDoMeio, janelaDoId, idDaJanela } = await import('../src/infra/api/comandaApi.js')
const { avisoSemCelular } = await import('../src/aplicacao/janelaDoPedido.js')
const { criarRegistroDePagamento } = await import('../src/aplicacao/pagamentoDoPedido.js')
let testes = 0

// 1. Selo: `ehCliente` da API manda; sem ele, quem tem pedido é CL e o resto é LD.
{
  assert.equal(regras.seloDoCadastro({ ehCliente: true, orderCount: 0 }), 'CL')
  assert.equal(regras.seloDoCadastro({ ehCliente: false, orderCount: 3 }), 'LD', 'só rascunho ou cancelado segue Lead')
  assert.equal(regras.seloDoCadastro({ orderCount: 2 }), 'CL')
  assert.equal(regras.seloDoCadastro({ ehCliente: null, orderCount: 1 }), 'CL')
  assert.equal(regras.seloDoCadastro({ orderCount: 0 }), 'LD')
  assert.equal(regras.seloDoCadastro({}), 'LD'); testes++
}
// 2. Opção do combo: o prefixo no rótulo, telefone na máscara e endereço (a lista não traz bairro).
{
  const maria = { id: 'c1', nome: 'Maria Silva', orderCount: 4, telefone: '+5511982254398', endereco: 'Rua das Flores, 10' }
  assert.deepEqual(regras.opcaoDoCliente(maria),
    { id: 'c1', rotulo: 'CL · Maria Silva', descricao: '(11) 98225-4398 · Rua das Flores, 10', item: maria })
  const semNada = regras.opcaoDoCliente({ id: 'c2', nome: 'Ana', orderCount: 0 })
  assert.equal(semNada.rotulo, 'LD · Ana'); assert.equal(semNada.descricao, ''); testes++
}
const visto = { id: 'c1', revisao: 7, nome: 'Maria', tipoPessoa: 'juridica', telefone: '+5511982254398', email: 'antigo@exemplo.com', documento: '12345678000199', observacoes: null, nomeFantasia: 'Flor', inscricaoEstadual: null, endereco: 'Rua A, 1', apt: null }
const detalhe = { ...visto, revisao: 9, email: 'maria@exemplo.com', observacoes: 'Portão azul' }
// 3. Mescla: muda só o que a tela mudou; e-mail, documento, observações e tipo vêm do detalhe lido agora.
{
  const dados = regras.mesclarCadastro({ visto, detalhe, tela: { nome: 'Maria Silva', telefone: '(11) 98225-4398' } })
  const corpo = corpoCliente(dados, 'empresa-1')
  assert.equal(corpo.nome, 'Maria Silva')
  assert.equal(corpo.email, 'maria@exemplo.com', 'o e-mail gravado depois não volta ao antigo')
  assert.equal(corpo.documento, '12345678000199'); assert.equal(corpo.observacoes, 'Portão azul')
  assert.equal(corpo.pessoaJuridica, true); assert.equal(corpo.nomeFantasia, 'Flor'); assert.equal(corpo.endereco, 'Rua A, 1')
  assert.equal(corpo.telefone, '+5511982254398', 'número só reformatado não regrava'); assert.equal(corpo.revisao, 9); testes++
}
// 4. Celular novo entra; os outros campos ficam como o detalhe.
{
  const semFone = { ...visto, telefone: null }
  const dados = regras.mesclarCadastro({ visto: semFone, detalhe: { ...detalhe, telefone: null }, tela: { telefone: '(11) 97777-6666' } })
  const corpo = corpoCliente(dados, 'empresa-1')
  assert.equal(corpo.telefone, '11977776666'); assert.equal(corpo.email, 'maria@exemplo.com'); testes++
}
// 5. Nada mudou (telefone e documento só com outra máscara, espaço sobrando, campo ausente): sem PATCH.
{
  assert.equal(regras.mesclarCadastro({ visto, detalhe, tela: {} }), null)
  assert.equal(regras.mesclarCadastro({ visto, detalhe, tela: { nome: ' Maria ', telefone: '(11) 98225-4398', documento: '12.345.678/0001-99', observacoes: '' } }), null); testes++
}
// 6. Detalhe sem versão: não monta corpo nenhum.
{
  assert.throws(() => regras.mesclarCadastro({ visto, detalhe: { ...detalhe, revisao: undefined }, tela: { nome: 'Outra' } }), /versão/); testes++
}
// 7. Cadastro que não salvou barra o pedido, e o 409 de versão diz o que fazer.
{
  const conflito = regras.motivoDoCadastroNaoSalvo({ status: 409, codigo: 'CLIENTE_ALTERADO', message: 'x' })
  assert.equal(conflito, 'O cadastro mudou em outro lugar. Confira os dados e registre de novo.')
  const outro = regras.motivoDoCadastroNaoSalvo({ status: 400, message: 'E-mail inválido.' })
  assert.equal(outro, 'O cadastro não foi salvo. E-mail inválido.')
  assert.equal(regras.motivoDoCadastroNaoSalvo(undefined), 'O cadastro não foi salvo.')
  // #4124: gravação sem resposta pode ter sido feita; a leitura que falhou antes dela não gravou nada.
  assert.equal(regras.motivoDoCadastroNaoSalvo({ status: 500, message: 'Não deu certo. Confira antes de repetir.' }), 'Não deu para saber se o cadastro foi salvo. Pode tentar de novo: não vai duplicar.')
  assert.equal(regras.motivoDoCadastroNaoSalvo({ status: 0, message: 'O EasyStok demorou a responder.' }, false), 'O cadastro não foi salvo. O EasyStok demorou a responder.'); testes++
}
// 8. A data do campo é a filtrada; sem filtro, a da janela escolhida. O id da janela segue `janelaId|data`.
{
  const janela = idDaJanela('j1', '2026-12-02')
  assert.deepEqual(janelaDoId(janela), { janelaId: 'j1', data: '2026-12-02' })
  assert.equal(regras.dataNoCampo('', janela), '2026-12-02')
  assert.equal(regras.dataNoCampo('2026-12-05', janela), '2026-12-05')
  assert.equal(regras.dataNoCampo('', null), ''); testes++
}
// 9. A escolha só cai com OUTRA data completa: campo vazio ou ano pela metade não desfaz.
{
  const janela = idDaJanela('j1', '2026-12-02')
  for (const data of ['', '0002-12-03', '0020-12-03', '0202-12-03', '2026-12-02']) assert.equal(regras.dataLimpaAJanela(data, janela), false, data || 'vazio')
  assert.equal(regras.dataLimpaAJanela('2026-12-03', janela), true)
  assert.equal(regras.dataLimpaAJanela('2026-12-03', null), false); testes++
}
const celular = '(11) 98225-4398'
const nada = { enviarAoCliente: false, recibo: null, motivo: null }
// 10. Caixa desmarcada ou sem celular: não avisa; sem celular diz o motivo (o mesmo texto da janela atual).
{
  assert.deepEqual(regras.avisoAoCliente({ avisar: false, telefone: celular, meio: 'pix' }), nada)
  for (const telefone of [null, '', '(11) 3333-4444', '98888-7777']) {
    assert.deepEqual(regras.avisoAoCliente({ avisar: true, telefone, meio: 'pix' }), { ...nada, motivo: regras.SEM_CELULAR }, String(telefone))
  }
  assert.equal(avisoSemCelular({ canal: 'Instagram', cliente: {} }, true), regras.SEM_CELULAR); testes++
}
// 11. Número do canal WhatsApp vale; o de outro canal não.
{
  assert.equal(regras.avisoAoCliente({ avisar: true, canal: 'WhatsApp', telefoneCanal: '5511982254398', meio: 'pix' }).enviarAoCliente, true)
  assert.equal(regras.avisoAoCliente({ avisar: true, canal: 'Instagram', telefoneCanal: '5511982254398', meio: 'pix' }).motivo, regras.SEM_CELULAR); testes++
}
// 12. Pagamento online: o resumo com o link sai junto do pedido.
{
  for (const meio of [null, 'pix', 'cartao-link']) {
    assert.equal(formaDoMeio(meio), 'online', String(meio))
    assert.deepEqual(regras.avisoAoCliente({ avisar: true, telefone: '+5511982254398', meio }), { ...nada, enviarAoCliente: true }, String(meio))
  }
  testes++
}
// 13. Os demais: o pedido não manda o resumo; o recibo sai depois de gerar.
{
  for (const meio of ['dinheiro-entrega', 'maquininha', 'vale-refeicao', 'pix-direto']) {
    assert.deepEqual(regras.avisoAoCliente({ avisar: true, telefone: celular, meio }), { ...nada, recibo: 'depois_de_gerar' }, meio)
  }
  testes++
}
// 14. Pago agora: nada sai antes da baixa, qualquer que seja o meio marcado.
{
  for (const meio of [null, 'pix', 'maquininha']) {
    assert.deepEqual(regras.avisoAoCliente({ avisar: true, telefone: celular, meio, pagoAgora: true }), { ...nada, recibo: 'depois_de_pagar' }, String(meio))
  }
  testes++
}
// 15. Pago agora nasce "na entrega", sem a observação de dinheiro e troco que a Entrega leria.
{
  const meio = regras.meioDoPedido('pix', true)
  assert.equal(formaDoMeio(meio), 'na_entrega'); assert.equal(observacaoDoPagamentoNaEntrega({ meio }), null)
  assert.equal(regras.meioDoPedido('pix', false), 'pix'); assert.equal(regras.meioDoPedido(undefined, false), null); testes++
}
const pedido = { pedidoId: 'p1', statusApi: 'aguardando_pagamento', totalApi: 80, totalPagoApi: 0 }
// 16. Antes de lançar, o pedido relido decide: o saldo é o valor; saldo zero não lança.
{
  assert.deepEqual(regras.passoDoPagoAgora(pedido), { acao: 'registrar', valor: 80 })
  assert.deepEqual(regras.passoDoPagoAgora({ ...pedido, totalPagoApi: 30 }), { acao: 'registrar', valor: 50 })
  assert.deepEqual(regras.passoDoPagoAgora({ ...pedido, totalPagoApi: 80 }), { acao: 'pago' })
  assert.deepEqual(regras.passoDoPagoAgora({ ...pedido, alocadoApi: 80 }), { acao: 'pago' }, 'cupom: alocado cobre o total')
  assert.deepEqual(regras.passoDoPagoAgora({ ...pedido, totalApi: 0.3, totalPagoApi: 0.1 + 0.2 }), { acao: 'pago' }); testes++
}
// 17. Sem leitura do pedido não lança; cancelado, status desconhecido e aprovação pendente param com o motivo.
{
  for (const semLeitura of [null, undefined, {}, { pedidoId: 'p1', atualizando: true }]) {
    const passo = regras.passoDoPagoAgora(semLeitura)
    assert.equal(passo.acao, 'conferir'); assert.ok(passo.motivo)
  }
  for (const parado of [{ statusApi: 'cancelado' }, { statusDesconhecido: true }, { requerAprovacao: true }]) {
    const passo = regras.passoDoPagoAgora({ ...pedido, ...parado })
    assert.equal(passo.acao, 'parar', JSON.stringify(parado)); assert.ok(passo.motivo)
  }
  assert.equal(regras.passoDoPagoAgora({ ...pedido, requerAprovacao: true }).motivo, MOTIVO_BAIXA_SEM_APROVACAO); testes++
}
// 18. Resposta perdida: com a baixa gravada, a releitura não deixa repetir; sem gravar, repete com a MESMA chave.
for (const gravou of [true, false]) {
  const servidor = { ...pedido }
  const chaves = []
  const registrar = criarRegistroDePagamento({
    registrar: async (_id, valor, _metodo, chave) => {
      chaves.push(chave)
      if (chaves.length > 1) return
      if (gravou) servidor.totalPagoApi = valor
      throw new Error('sem resposta')
    },
  })
  const tentar = async () => {
    const lido = { ...servidor }
    const passo = regras.passoDoPagoAgora(lido)
    return passo.acao === 'registrar' ? registrar({ pedidoId: lido.pedidoId, pedido: lido, valor: passo.valor, metodo: 'pix' }) : passo
  }
  assert.equal((await tentar()).semConfirmacao, true)
  const segunda = await tentar()
  if (gravou) { assert.deepEqual(segunda, { acao: 'pago' }); assert.equal(chaves.length, 1, 'não lança de novo') }
  else { assert.deepEqual(segunda, { ok: true }); assert.equal(chaves.length, 2); assert.equal(chaves[1], chaves[0], 'mesma chave de idempotência') }
  testes++
}
console.log(`prova-3537-regras-novo-pedido: ${testes} cenários ok`)
