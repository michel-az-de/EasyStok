// #2944 Bloco C (E1-17 a E1-21): cancelar pedido em Pedidos, voltar do navegador, registrar atualiza, Cozinha, cliente sem celular.
//   node ferramentas/prova-2944-jornada.mjs
import { assert, caso, fim, fonte } from './prova-2944-base.mjs'

const pc = await import('../src/dominio/pedidosCadastro.js')
const painel = fonte('features/gestao/cadastros/PainelPedidos.jsx')

await caso('17a. elegibilidade: entregue e cancelado dizem por que não cancelam; o resto cancela', () => {
  assert.equal(typeof pc.motivoParaNaoCancelar, 'function', 'motivoParaNaoCancelar ainda não existe')
  assert.equal(pc.motivoParaNaoCancelar('entregue'), 'Já foi entregue')
  assert.equal(pc.motivoParaNaoCancelar('cancelado'), 'Já foi cancelado')
  for (const s of ['aguardando_pagamento', 'aguardando', 'aprovado_baba', 'preparando', 'pronto', 'saiu_para_entrega', 'rascunho']) assert.equal(pc.motivoParaNaoCancelar(s), null, s)
})
await caso('17c. a lista segue a regra da Ficha: permissão, pedido pago só com cancelarPedidoPago, motivo de 3 a 500', () => {
  const quem = (item, o) => pc.motivoParaNaoCancelarPedido(item, o)
  assert.equal(quem({ status: 'preparando', totalPago: 0 }, { permitido: true, capacidades: {} }), null)
  assert.match(quem({ status: 'preparando', totalPago: 0 }, { permitido: false, capacidades: {} }), /perfil/)
  assert.match(quem({ status: 'preparando', totalPago: 10 }, { permitido: true, capacidades: {} }), /pagamento/)
  assert.match(quem({ status: 'preparando', totalPago: 10 }, { permitido: true, capacidades: { cancelarPedidoPago: false } }), /pagamento/)
  assert.equal(quem({ status: 'preparando', totalPago: 10 }, { permitido: true, capacidades: { cancelarPedidoPago: true } }), null)
  assert.equal(quem({ status: 'entregue', totalPago: 0 }, { permitido: true }), 'Já foi entregue')
  for (const [m, ok] of [['', false], ['ab', false], ['  ab ', false], ['abc', true], ['x'.repeat(500), true], ['x'.repeat(501), false], [undefined, false]]) assert.equal(pc.motivoDoCancelamentoValido(m), ok, String(m).slice(0, 8))
})
await caso('17b. a linha oferece "Cancelar pedido" com motivo de bloqueio, confirmação e recarga da lista e da Ficha', () => {
  assert.match(painel, /Cancelar pedido/)
  // #3294: o cancelar foi para o menu do pedido (como na Ficha); o motivo de bloqueio segue no item do menu.
  assert.match(painel, /const motivoSemCancelar = semCancelar\(item\)/)
  assert.match(painel, /desabilitado: Boolean\(motivoSemCancelar\), motivo: motivoSemCancelar \?\? undefined/)
  assert.match(painel, /motivoParaNaoCancelarPedido\(item, \{ permitido: disponivel\('cancelarPedido'\), capacidades \}\)/)
  assert.match(painel, /motivoDoCancelamentoValido\(motivo\)/)
  assert.match(painel, /cancelarPedido\(/)
  assert.match(painel, /Manter pedido/)
  assert.match(painel, /consulta\.recarregar\(\)/)
  assert.match(painel, /easystok:sincronizar-agora/)
})

// E1-18: voltar do navegador fecha só a janela. A regra é pura; o navegador entra por um duplo de `window`.
const duplo = ({ assincrono = false } = {}) => {
  const ouvintes = {}
  const pilha = [{ estado: null, url: '#/atendimento' }]
  let i = 0
  const fila = []
  const w = {
    location: { get hash() { return pilha[i].url } },
    addEventListener: (n, f) => { (ouvintes[n] ??= new Set()).add(f) },
    removeEventListener: (n, f) => { ouvintes[n]?.delete(f) },
    history: {
      get state() { return pilha[i].estado },
      pushState: (estado, _t, url) => { pilha.splice(i + 1); pilha.push({ estado, url: url ?? pilha[i].url }); i += 1 },
      back: () => {
        const voltar = () => { if (i > 0) { i -= 1; const e = { state: pilha[i].estado }; for (const f of [...(ouvintes.popstate ?? [])]) f(e) } }
        if (assincrono) fila.push(voltar); else voltar()
      },
      forward: () => { if (i < pilha.length - 1) { i += 1; for (const f of [...(ouvintes.popstate ?? [])]) f({ state: pilha[i].estado }) } },
    },
  }
  return { w, pilha, indice: () => i, descarregar: () => { while (fila.length) fila.shift()() } }
}
await caso('18a. abrir empilha um estado sem mexer na hash; voltar fecha a janela', async () => {
  const h = await import('../src/aplicacao/historicoDaJanela.js').catch(() => ({}))
  assert.equal(typeof h.ligarVoltarDaJanela, 'function', 'ligarVoltarDaJanela ainda não existe')
  const { w, pilha, indice } = duplo()
  let fechou = 0
  h.ligarVoltarDaJanela(w, () => { fechou += 1 })
  assert.equal(pilha.length, 2); assert.equal(w.location.hash, '#/atendimento')
  w.history.back()
  assert.equal(fechou, 1); assert.equal(indice(), 0); assert.equal(w.location.hash, '#/atendimento')
  w.history.forward()
  assert.equal(fechou, 1, 'avançar não reabre nem fecha de novo')
})
await caso('18b. fechar pela tela desfaz a entrada do histórico sem fechar de novo', async () => {
  const h = await import('../src/aplicacao/historicoDaJanela.js').catch(() => ({}))
  const { w, indice } = duplo()
  let fechou = 0
  const desligar = h.ligarVoltarDaJanela(w, () => { fechou += 1 })
  desligar()
  assert.equal(fechou, 0); assert.equal(indice(), 0)
  const dois = duplo(); let n = 0
  const d2 = h.ligarVoltarDaJanela(dois.w, () => { n += 1 })
  dois.w.history.back(); d2()
  assert.equal(n, 1); assert.equal(dois.indice(), 0, 'já voltou: não volta outra vez')
})
await caso('18d. StrictMode: o back() do cleanup é assíncrono e o popstate dele não fecha a janela remontada', async () => {
  const h = await import('../src/aplicacao/historicoDaJanela.js')
  const { w, descarregar } = duplo({ assincrono: true })
  let fechou = 0
  const desligar = h.ligarVoltarDaJanela(w, () => { fechou += 1 })
  desligar()
  h.ligarVoltarDaJanela(w, () => { fechou += 1 })
  descarregar()
  assert.equal(fechou, 0, 'o popstate do back() do próprio cleanup fechou a janela remontada')
  w.history.back(); descarregar()
  assert.equal(fechou, 1, 'o voltar do navegador de verdade ainda fecha a janela')
})
await caso('18c. a janela liga o histórico e ignora o voltar enquanto registra', () => {
  const jsx = fonte('app/NovoPedidoJanela.jsx')
  assert.match(jsx, /ligarVoltarDaJanela\(/)
  assert.match(jsx, /registrandoRef/)
})

// E1-19: registrar avisa a lista de Pedidos e a Ficha (laço de sincronização) e destaca o pedido novo.
await caso('19a. o canal anuncia o pedido registrado, pede a sincronização e a lista escuta', async () => {
  const c = await import('../src/aplicacao/pedidoRegistrado.js').catch(() => ({}))
  assert.equal(typeof c.criarCanalDePedidoRegistrado, 'function', 'criarCanalDePedidoRegistrado ainda não existe')
  const alvo = new EventTarget(); const vistos = []; let sincronizou = 0
  alvo.addEventListener('easystok:sincronizar-agora', () => { sincronizou += 1 })
  const canal = c.criarCanalDePedidoRegistrado(alvo)
  const sair = canal.inscrever((id) => vistos.push(id))
  canal.anunciar({ pedidoId: 'p1' }); canal.anunciar({}); canal.anunciar(undefined)
  assert.deepEqual(vistos, ['p1']); assert.equal(sincronizou, 3)
  sair(); canal.anunciar({ pedidoId: 'p2' }); assert.deepEqual(vistos, ['p1'])
})
await caso('19b. a janela anuncia ao registrar e a lista recarrega e destaca', () => {
  assert.match(fonte('app/NovoPedidoJanela.jsx'), /anunciarPedidoRegistrado\(/)
  assert.match(fonte('aplicacao/pedidosCadastro.js'), /inscreverPedidoRegistrado\(/)
  assert.match(painel, /consulta.novoId/)
  assert.match(fonte('features/gestao/cadastros/pedidos.module.css'), /\.linhaNova/)
})

// E1-21: cliente sem celular não é avisada; a loja precisa saber antes de registrar.
const jp = await import('../src/aplicacao/janelaDoPedido.js')
await caso('21a. sem celular e com envio ligado, o Revisar diz que a cliente não será avisada', () => {
  assert.equal(typeof jp.avisoSemCelular, 'function', 'avisoSemCelular ainda não existe')
  const sem = { canal: 'Instagram', cliente: {} }
  assert.equal(jp.avisoSemCelular(sem, true), 'A cliente não será avisada: falta o celular')
  assert.equal(jp.avisoSemCelular(sem, false), null, 'sem envio o aviso não se aplica')
  assert.equal(jp.avisoSemCelular({ canal: 'WhatsApp', cliente: { telefoneCanal: '5511988887777' } }, true), null, 'o número do WhatsApp conta')
  assert.equal(jp.avisoSemCelular({ canal: 'Instagram', cliente: { telefone: '5511988887777' } }, true), null)
})
await caso('21b. o cadastro do celular valida e grava como a Ficha', async () => {
  assert.equal(typeof jp.cadastrarCelularDaJanela, 'function', 'cadastrarCelularDaJanela ainda não existe')
  const gravados = []
  const acoes = { editarDadoCliente: async (...a) => { gravados.push(a); return {} } }
  const conversa = { id: 'c1', cliente: {} }
  assert.match((await jp.cadastrarCelularDaJanela({ acoes, conversa, texto: '1133334444' })).erro, /celular/i)
  assert.equal(gravados.length, 0)
  assert.deepEqual(await jp.cadastrarCelularDaJanela({ acoes, conversa, texto: '(11) 98888-7777' }), { ok: true })
  assert.equal(gravados[0][1], 'telefone')
})
await caso('21c. o passo Revisar mostra a linha e o atalho para informar o número', () => {
  const jsx = fonte('app/NovoPedidoJanela.jsx')
  // #3537 F8b: o aviso usa a conversa com o celular da tela, a mesma da caixa e do envio.
  assert.match(jsx, /avisoSemCelular\(conversaDoAviso, enviarAoCliente\)/)
  assert.doesNotMatch(jsx, /avisoSemCelular\(conversa, /)
  assert.match(jsx, /cadastrarCelularDaJanela\(/)
  assert.match(jsx, /Celular com DDD/)
})
fim()
