import { useMemo, useState } from 'react'
import { moeda } from '../dominio/formato'
import { chaveDaLinha, comItem, comObservacao, semItem } from '../dominio/pedido'

// #3537 F10: o "Novo pedido" abre com o formulário inteiro mesmo sem cliente. Enquanto não há conversa, a montagem
// (itens, janela e forma de pagamento) mora aqui, com as mesmas funções puras de item da comanda, e nada vai à API.
// Ao escolher o cliente ela passa inteira para ele (`somarRascunhos`), com ou sem itens, e a cópia sem cliente é apagada.
export const SEM_CLIENTE = 'sem-cliente'
export const ID_SEM_CLIENTE = '__sem-cliente__'
export const JANELA_SEM_CLIENTE = { conversaId: ID_SEM_CLIENTE, clienteId: null, nome: '' }
export const MOTIVO_SEM_CLIENTE = 'Escolha o cliente'

const ajustar = (pedido, chave, nova) => {
  const linha = pedido.itens.find((l) => chaveDaLinha(l) === chave)
  if (!linha) return pedido
  const qtd = nova(linha.qtd)
  if (qtd <= 0) return semItem(pedido, chave)
  return qtd === linha.qtd ? pedido : { ...pedido, itens: pedido.itens.map((l) => (l === linha ? { ...l, qtd } : l)) }
}

// Devolve a montagem local e as ações da tela: com cliente, as da conversa; sem cliente, as que agem na montagem local.
// As ações da montagem local sobre `mudar` (um setState); exportadas para a prova cobrir sem React.
export const acoesDaMontagem = (mudar) => ({
    adicionarItem: (_id, item, qtd = 1, obs = '') => mudar((p) => comItem(p, item.sku, { obs, qtd })),
    ajustarQuantidade: (_id, chave, delta) => mudar((p) => ajustar(p, chave, (q) => q + delta)),
    definirQuantidade: (_id, chave, para) => mudar((p) => ajustar(p, chave, () => para)),
    removerItem: (_id, chave) => mudar((p) => semItem(p, chave)),
    ajustarObservacao: (_id, chave, texto) => mudar((p) => comObservacao(p, chave, texto)),
    escolherJanela: (_id, janela) => mudar((p) => ({ ...p, janela })),
    escolherMeioPagamento: (_id, meio) => mudar((p) => ({ ...p, meio })),
    // #3537 F10d1: o troco mora na montagem, como o meio, e segue ao rascunho do cliente (a ação global ignora o id sem cliente).
    definirTroco: (_id, trocoPara) => mudar((p) => ({ ...p, trocoPara })),
})

export function useAcoesSemCliente(acoes, semCliente) {
  const [pedido, mudar] = useState({ itens: [] })
  const locais = useMemo(() => acoesDaMontagem(mudar), [])
  const ativas = useMemo(() => (semCliente ? { ...acoes, ...locais } : acoes), [acoes, locais, semCliente])
  return [pedido, ativas]
}

// A montagem sem cliente soma ao rascunho do cliente: mesma linha (prato e observação) soma a quantidade; janela e
// pagamento da montagem nova valem. Devolve `null` quando não há o que somar.
export const temEscolhas = (m) => Boolean(m?.janela || m?.meio || m?.trocoPara > 0)

// #3537 F11: o que a montagem tem, para o aviso do que ficou de fora do pedido em andamento.
export function textoDaMontagem(m, nomesDosItens) {
  const partes = [nomesDosItens, m?.janela && 'janela de entrega', m?.meio && 'forma de pagamento', m?.trocoPara > 0 && 'troco'].filter(Boolean)
  return partes.length > 1 && temEscolhas(m) ? `${partes.slice(0, -1).join(', ')} e ${partes.at(-1)}` : partes.join(', ')
}

// #3537 F16: as três escolhas de uma montagem, sempre completas (vazio = null), e só as preenchidas.
export const escolhasDaMontagem = (m) => ({ janela: m?.janela ?? null, meio: m?.meio ?? null, trocoPara: m?.trocoPara > 0 ? m.trocoPara : null })
export const soPreenchidas = (m) => Object.fromEntries(Object.entries(escolhasDaMontagem(m)).filter(([, valor]) => valor))

// #3537 F16: a comanda vazia guarda as escolhas de quem a montou. Com outro vínculo, elas não valem para quem está na tela.
const vazia = (pedido) => Boolean(pedido) && !pedido.pedidoId && !pedido.itens?.length && temEscolhas(pedido)
export function comandaVaziaDeOutraPessoa(conversa, clienteId) {
  const dona = conversa.pedido?.identidadeProposta
  return vazia(conversa.pedido) && Boolean(dona?.clienteId)
    && (dona.clienteId !== clienteId || dona.clienteId !== conversa.clienteId || dona.vinculoRevisao !== conversa.vinculoRevisao)
}
export const escolhasDaComandaVazia = (conversa, clienteId) =>
  (vazia(conversa.pedido) && !comandaVaziaDeOutraPessoa(conversa, clienteId) ? escolhasDaMontagem(conversa.pedido) : null)

const emLista = (partes) => (partes.length > 1 ? `${partes.slice(0, -1).join(', ')} e ${partes.at(-1)}` : partes.join(''))
// Cada escolha tem um destino só: entrou, foi trocada, saiu ou ficou.
function destinoDasEscolhas(antes, montado, final) {
  const [a, m, f] = [antes, montado, final].map(escolhasDaMontagem)
  const destino = { entrou: [], trocou: [], saiu: [], ficou: [] }
  for (const [campo, nome] of [['janela', 'janela de entrega'], ['meio', 'forma de pagamento'], ['trocoPara', 'troco']]) {
    const comValor = (valor) => (campo === 'trocoPara' ? `troco de ${moeda(valor)}` : nome)
    if (a[campo] && !f[campo]) destino.saiu.push(comValor(a[campo]))
    else if (a[campo] && a[campo] === f[campo]) destino.ficou.push(comValor(a[campo]))
    else if (a[campo]) destino.trocou.push(campo === 'trocoPara' ? `${comValor(a[campo])} para ${moeda(f[campo])}` : nome)
    else if (f[campo] && f[campo] === m[campo]) destino.entrou.push(nome)
  }
  return destino
}
const frases = (pares) => pares.filter(([, lista]) => lista.length > 0).map(([verbo, lista]) => ` ${verbo}: ${emLista(lista)}.`).join('')

export function avisoDaSoma({ nome, antes, montado, final, itens }) {
  if (!antes?.itens?.length && !temEscolhas(antes)) return null
  const { entrou, trocou, saiu, ficou } = destinoDasEscolhas(antes, montado, final)
  const somou = emLista([itens, ...entrou].filter(Boolean))
  if (!somou && trocou.length + saiu.length === 0) return null
  const abertura = antes.itens?.length ? `Somei ao rascunho de ${nome} o que você já tinha montado` : `Juntei ao que já estava escolhido para ${nome} o que você tinha montado`
  return `${abertura}${somou ? `: ${somou}` : ''}.${frases([['Troquei', trocou], ['Retirei', saiu], ['Ficou', ficou]])}`
}
export function avisoDaComandaVazia({ nome, antes, final }) {
  const { trocou, saiu } = destinoDasEscolhas(antes, null, final)
  return trocou.length + saiu.length === 0 ? null : `Usei as escolhas que estão na comanda de ${nome}.${frases([['Troquei', trocou], ['Retirei', saiu]])}`
}

export function somarRascunhos(doCliente, semCliente, { clienteId, nome }) {
  if (!semCliente?.itens?.length && !temEscolhas(semCliente)) return doCliente ?? null
  const itens = (doCliente?.itens ?? []).map((l) => ({ ...l }))
  for (const nova of semCliente.itens) {
    const igual = itens.find((l) => l.sku === nova.sku && (l.obs ?? '') === (nova.obs ?? ''))
    if (igual) igual.qtd += nova.qtd
    else itens.push({ ...nova })
  }
  // #3537 F11: quem escolheu o meio na montagem nova traz o troco dela, mesmo vazio; sem meio novo, o troco antigo fica.
  const trocoPara = semCliente.meio ? semCliente.trocoPara : (semCliente.trocoPara ?? doCliente?.trocoPara)
  const somado = {
    entrega: 'entrega', endereco: null, enderecoCadastrado: null, passo: 'revisar', ...doCliente,
    clienteId, nome, itens, janela: semCliente.janela ?? doCliente?.janela ?? null, meio: semCliente.meio ?? doCliente?.meio ?? null,
  }
  if (trocoPara > 0) somado.trocoPara = trocoPara
  else delete somado.trocoPara
  return somado
}
