import { useMemo, useState } from 'react'
import { chaveDaLinha, comItem, comObservacao, semItem } from '../dominio/pedido'

// #3537 F10: o "Novo pedido" abre com o formulário inteiro mesmo sem cliente. Enquanto não há conversa, a montagem
// (itens, janela e forma de pagamento) mora aqui, com as mesmas funções puras de item da comanda, e nada vai à API.
// Ao escolher o cliente ela vira o rascunho dele (`somarRascunhos`) e a cópia sem cliente é apagada.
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

// #3537 F12: as escolhas que a cliente já tinha (feitas nela, antes do primeiro item) valem mais que as da montagem sem
// cliente, enquanto esta for a mesma de quando foram feitas (`base`); mudou depois, vale ela e as da cliente só completam.
export const escolhasDe = (clienteId) => `escolhas:${clienteId}`
export const baseDasEscolhas = (m) => [m?.janela ?? null, m?.meio ?? null, m?.trocoPara > 0 ? m.trocoPara : 0]
export function comEscolhasDaCliente(semCliente, proprias) {
  if (!temEscolhas(proprias)) return semCliente
  if (temEscolhas(semCliente) && String(baseDasEscolhas(semCliente)) !== String(proprias.base ?? baseDasEscolhas(null))) {
    return {
      ...semCliente, janela: semCliente.janela ?? proprias.janela, meio: semCliente.meio ?? proprias.meio,
      trocoPara: semCliente.meio ? semCliente.trocoPara : semCliente.trocoPara ?? proprias.trocoPara,
    }
  }
  return {
    ...semCliente, janela: proprias.janela ?? semCliente.janela, meio: proprias.meio ?? semCliente.meio,
    trocoPara: proprias.meio ? proprias.trocoPara : (proprias.trocoPara > 0 ? proprias.trocoPara : semCliente.trocoPara),
  }
}
// O que da montagem sem cliente entrou de fato no rascunho somado (itens sempre; escolha só se o valor somado é o dela).
export const doQueEntrou = (semCliente, somado) => ({
  itens: semCliente.itens,
  janela: semCliente.janela && somado.janela === semCliente.janela ? semCliente.janela : null,
  meio: semCliente.meio && somado.meio === semCliente.meio ? semCliente.meio : null,
  trocoPara: semCliente.trocoPara > 0 && somado.trocoPara === semCliente.trocoPara ? semCliente.trocoPara : 0,
})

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
