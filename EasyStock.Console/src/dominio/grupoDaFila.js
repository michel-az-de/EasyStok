// #4068: em que grupo da fila a conversa fica. Tabela de 12 linhas da spec (atendimento-omnichannel.md, fatia A),
// na ordem: vale a primeira que servir. Puro, e só com o que a lista traz para toda conversa.

import {
  aguardandoAprovacao, cobrancaVencida, ocorrenciaPendente, pedidoAtrasadoVisivel, restricaoSemResposta, ultimaSemResposta,
  valorDiferente,
} from './atencao.js'
import { situacaoDaCobranca } from './cobranca.js'
import { ultimaFala } from './mensagem.js'
import { passagemPendente } from './passagem.js'

export const GRUPOS = Object.freeze({
  AGUARDANDO: 'aguardando', ATENDIMENTO: 'atendimento', VENCIDOS: 'vencidos', BLOQUEADAS: 'bloqueadas',
})

// Grupo de cada linha da tabela; o índice é o número da linha.
const GRUPO_DA_LINHA = [null, GRUPOS.BLOQUEADAS, GRUPOS.VENCIDOS, GRUPOS.AGUARDANDO, GRUPOS.AGUARDANDO, GRUPOS.AGUARDANDO,
  GRUPOS.VENCIDOS, GRUPOS.ATENDIMENTO, GRUPOS.AGUARDANDO, GRUPOS.VENCIDOS, GRUPOS.AGUARDANDO, GRUPOS.ATENDIMENTO, GRUPOS.VENCIDOS]

const PRAZO_MS = 24 * 60 * 60 * 1000
// Pago, em preparo, agendado ou em entrega: status da API; sem ele (demonstração), o `estado` do pedido.
const STATUS_EM_ANDAMENTO = new Set(['aguardando', 'aprovado_baba', 'preparando', 'pronto', 'saiu_para_entrega'])
const ESTADOS_EM_ANDAMENTO = new Set(['pago', 'preparo', 'embalado', 'entrega'])

const statusDoPedido = (c) => c.pedido?.statusApi ?? c.pedidoStatus ?? null
const emAndamento = (c) => {
  const status = statusDoPedido(c)
  return status ? STATUS_EM_ANDAMENTO.has(status) : ESTADOS_EM_ANDAMENTO.has(c.pedido?.estado)
}
// Sem o pedido carregado (Início, lista) vale o prazo do link que a lista traz.
const prazoNaLista = (c) => !c.pedido && c.pedidoStatus === 'aguardando_pagamento' && c.pedidoLinkExpiraEm
  ? new Date(c.pedidoLinkExpiraEm).getTime() : null
export const linkVencidoDaConversa = (c, agora) => {
  if (c.pedido) return cobrancaVencida(c, agora) != null
  const prazo = prazoNaLista(c)
  return prazo != null && prazo <= agora
}
const cancelado = (c) => (statusDoPedido(c) ?? c.pedido?.estado) === 'cancelado'

// O relógio das 24 h (o mesmo da rotina das 4h). Aviso automático não é palavra de ninguém.
function ultimaPalavra(c) {
  return c.ultimaPalavraEm
    ?? ultimaFala({ ...c, mensagens: (c.mensagens ?? []).filter((m) => !m.automatica) })?.em
    ?? c.ultimaEm ?? c.ultimaMensagemEm
}

const pedeSemLimite = (c, agora, janelas) => restricaoSemResposta(c)
  || statusDoPedido(c) === 'aguardando_aprovacao_baba'
  || Boolean(ocorrenciaPendente(c) ?? aguardandoAprovacao(c) ?? valorDiferente(c, agora) ?? pedidoAtrasadoVisivel(c, janelas, agora))

function linhaDaFila(c, agora, { janelas = [] } = {}) {
  if (c.bloqueio) return 1
  if (c.estado === 'Encerrado') return 2
  if (pedeSemLimite(c, agora, janelas)) return 3
  const clienteFalou = ultimaSemResposta(c) != null
  const andando = emAndamento(c)
  const recente = agora - new Date(ultimaPalavra(c)).getTime() <= PRAZO_MS
  if (clienteFalou) return andando ? 4 : recente ? 5 : 6
  if (andando) return 7
  const linkVencido = !cancelado(c) && linkVencidoDaConversa(c, agora)
  const doSite = c.pedidoDoSite ?? c.canal === 'Chat do site'
  if (linkVencido && !doSite && recente) return 8
  if (linkVencido && doSite) return 9
  if (cancelado(c)) return 9
  if (passagemPendente(c) && recente) return 10
  const linkValido = c.pedido?.cobranca?.link && situacaoDaCobranca(c.pedido.cobranca, agora).chave === 'aguardando'
  return recente || linkValido || prazoNaLista(c) > agora ? 11 : 12
}

export const grupoDaFila = (conversa, agora, contexto) => GRUPO_DA_LINHA[linhaDaFila(conversa, agora, contexto)]

// Na tela, o cartão aberto (`preso`) e a lista congelada pelo ponteiro seguram o grupo de quem foi respondido;
// quem espera atendimento nunca fica escondido em outro.
export const grupoNaTela = (real, { preso = null, congelado = null } = {}) =>
  (real === GRUPOS.AGUARDANDO ? real : preso || congelado || real)

// O "N sem resposta" do título dos vencidos.
export const semRespostaVencida = (conversa, agora, contexto) => linhaDaFila(conversa, agora, contexto) === 6

const desde = (c) => new Date(ultimaSemResposta(c)?.em ?? ultimaPalavra(c)).getTime()
const ultimaMensagem = (c) => new Date(c.ultimaEm ?? c.ultimaMensagemEm).getTime()

// Aguardando: restrição alimentar sem resposta (#3436) e, depois, quem espera há mais tempo. Os outros grupos: última mensagem, a mais nova primeiro.
export function agruparFila(conversas, agora, contexto) {
  const grupos = { aguardando: [], atendimento: [], vencidos: [], bloqueadas: [] }
  for (const c of conversas ?? []) grupos[grupoDaFila(c, agora, contexto)].push(c)
  const restritas = new Set(grupos.aguardando.filter((c) => restricaoSemResposta(c)))
  grupos.aguardando.sort((a, b) => restritas.has(b) - restritas.has(a) || desde(a) - desde(b))
  for (const lista of [grupos.atendimento, grupos.vencidos, grupos.bloqueadas]) lista.sort((a, b) => ultimaMensagem(b) - ultimaMensagem(a))
  return grupos
}

// O predicado único de lista, contadores, som, Início, título da aba e Ctrl+Enter. A assinatura é a que os
// consumidores já usam; pausa e expediente não mudam o grupo.
export const naFilaPrecisaDeVoce = (conversa, agora, _pausado, _aberta, janelas = []) =>
  Boolean(conversa) && grupoDaFila(conversa, agora, { janelas }) === GRUPOS.AGUARDANDO

export const contarPrecisaDeVoce = (conversas, agora, assumidas, aberta, janelas = []) =>
  (conversas ?? []).filter((c) => naFilaPrecisaDeVoce(c, agora, false, aberta, janelas)).length
