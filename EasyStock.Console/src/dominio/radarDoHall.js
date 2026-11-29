import { dataHora, dataIsoNoFuso, diaMes, moeda, somarDiasIso } from './formato'

// #3435: Mesa do dia no Início. O Radar da casa aponta o que ficou de dias anteriores e o Assistente da casa
// responde com um retrato de contagens da tela. Tudo aqui é puro: a leitura mora no ciclo do Pulso.

// Situações em que o pedido ainda não terminou (nem entregue, nem cancelado). Lista explícita: situação nova na API
// só entra no radar quando alguém decidir que ela é "aberta".
export const STATUS_ABERTOS = Object.freeze([
  'aguardando_pagamento', 'aguardando_aprovacao_baba', 'aguardando', 'aprovado_baba', 'preparando', 'pronto', 'saiu_para_entrega',
])
// O backend recusa pergunta acima de 2000 caracteres (AssistenteDonaUseCase); o pedido da dona tem teto próprio.
export const LIMITE_PERGUNTA_DA_CASA = 2000
export const LIMITE_PEDIDO_DA_CASA = 400

// "Ontem" é o dia anterior da loja (São Paulo), nunca o do UTC: às 22h de SP o UTC já está no dia seguinte.
export const ontemNaLoja = (agoraMs) => somarDiasIso(dataIsoNoFuso(agoraMs), -1)

// Pedidos abertos com entrega (agendada ou, sem agenda, a criação) até o fim de ontem. Uma linha só, a de entrega mais
// antiga (a mesma régua da contagem): o número é o `meta.totalCount` da API, nunca a página que veio.
export const consultaDePedidosParados = (agoraMs) => ({
  page: 1, pageSize: 1, status: STATUS_ABERTOS.join(','), entregaAte: ontemNaLoja(agoraMs), sort: 'entrega', order: 'asc',
})

// `parados` é a fonte do Pulso ({ estado, dados: { total, maisAntigoEm } }). Leitura que falhou não vira número,
// nem o da leitura anterior; total zero não vira linha.
export function itensDoRadar({ parados } = {}) {
  if (parados?.estado === 'erro') return { estado: 'falhou', itens: [] }
  // Depois de uma falha, a leitura nova mostra o esqueleto: o total de antes da falha não volta como se fosse atual.
  if (parados?.erro) return { estado: 'carregando', itens: [] }
  const total = parados?.dados?.total
  if (!Number.isInteger(total)) return { estado: 'carregando', itens: [] }
  if (total === 0) return { estado: 'calmo', itens: [] }
  const desde = parados.dados.maisAntigoEm ? diaMes(parados.dados.maisAntigoEm) : null
  return {
    estado: 'pronto',
    itens: [{
      id: 'parados',
      severidade: 'alerta',
      numero: total,
      frase: total === 1 ? 'pedido aberto de dias anteriores' : 'pedidos abertos de dias anteriores',
      // Sem link: a lista de Pedidos ainda não abre filtrada (o atalho Pedidos da grade já leva a ela). Um link
      // para a mesma lista sem filtro seria um controle a mais na primeira vista (teto 20) sem levar aos 4.
      apoio: desde ? `O mais antigo é de ${desde}. Confira em Pedidos se já saiu.` : 'Confira em Pedidos se já saíram.',
    }],
  }
}

const NOME_DO_NUMERO = {
  atendimento: 'Conversas esperando resposta',
  cozinha: 'Pedidos em preparo ou na fila',
  entregas: 'Pedidos prontos para sair',
  financeiro: 'Dinheiro na gaveta',
}
const comMaiuscula = (texto) => texto.charAt(0).toUpperCase() + texto.slice(1)

// O retrato que vai à assistente: data e hora da loja, os números do Pulso e o radar. Só contagens e valores
// agregados, escolhidos campo a campo: nome, telefone, endereço ou id de cliente nunca entram.
export function retratoDoDia(indicadores = [], radar = null, agoraMs = Date.now()) {
  const linhas = [`Data e hora da loja: ${dataHora(agoraMs)}.`]
  for (const { id, valor, atual } of indicadores) {
    const nome = NOME_DO_NUMERO[id]
    if (!nome) continue
    const lido = atual === true && Number.isFinite(valor)
    linhas.push(`${nome}: ${!lido ? 'sem leitura agora' : id === 'financeiro' ? moeda(valor) : valor}.`)
  }
  if (radar?.estado === 'falhou') linhas.push('Pedidos abertos de dias anteriores: sem leitura agora.')
  if (radar?.estado === 'calmo') linhas.push('Pedidos abertos de dias anteriores: nenhum.')
  for (const item of radar?.itens ?? []) linhas.push(`${comMaiuscula(item.frase)}: ${item.numero}. ${item.apoio}`)
  return linhas.join('\n')
}

const CABECA = 'Retrato da loja agora (somente leitura):\n'
const MEIO = '\n\nPedido da dona: '
// Pergunta = retrato + pedido, até 2000 caracteres. O pedido da dona vai inteiro (até 400); se faltar espaço,
// é o retrato que encurta. Pedido vazio não vira pergunta.
export function perguntaDaCasa(pedido, retrato) {
  const texto = String(pedido ?? '').trim().slice(0, LIMITE_PEDIDO_DA_CASA)
  if (!texto) return null
  const espaco = LIMITE_PERGUNTA_DA_CASA - CABECA.length - MEIO.length - texto.length
  const corpo = String(retrato ?? '').trim()
  return `${CABECA}${corpo.length > espaco ? corpo.slice(0, espaco - 1) + '…' : corpo}${MEIO}${texto}`
}

export const SUGESTOES_DA_CASA = Object.freeze([
  { id: 'resumo', rotulo: 'Resuma meu dia', pedido: 'Resuma meu dia em até três frases curtas, começando pelo que pede ação.' },
  { id: 'primeiro', rotulo: 'O que faço primeiro?', pedido: 'Com estes números, o que eu faço primeiro? Responda em até três passos curtos.' },
  { id: 'convite', rotulo: 'Convite para quem sumiu', pedido: 'Escreva uma mensagem curta e calorosa para convidar de volta um cliente que não pede faz tempo. Deixe o nome em branco, eu completo.' },
])

// Erro da assistente em frase de gente. O 503 cobre a loja sem chave e a cota do mês no fim (a API não separa).
export function mensagemDaAssistente(erro, { demorou = false } = {}) {
  if (demorou) return 'A assistente demorou demais para responder. Tente de novo.'
  if (erro?.status === 503) return 'A assistente está desligada nesta loja ou a cota do mês acabou. Quem cuida do sistema consegue ligar de novo.'
  if (erro?.status === 429) return 'Foram muitas perguntas seguidas. Espere um minuto e tente de novo.'
  // 5xx e 404 trazem texto técnico do servidor; o resto (400 do teto, sem conexão, conta reconectada) já vem em frase.
  if (erro?.message && Number.isInteger(erro.status) && erro.status !== 404 && erro.status < 500) return erro.message
  return 'A assistente não respondeu. Tente de novo.'
}
