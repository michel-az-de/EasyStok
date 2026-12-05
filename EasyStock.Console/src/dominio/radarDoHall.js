import { dataHora, dataIsoNoFuso, diaMes, moeda, somarDiasIso } from './formato'
import { hashDoRecorteDePedidos, STATUS_ABERTOS } from './pedidosCadastro'

// #3435: Mesa do dia no Início. O Radar da casa aponta o que ficou de dias anteriores e o Assistente da casa
// responde com um retrato de contagens da tela. Tudo aqui é puro: a leitura mora no ciclo do Pulso.

// #3457: as situações abertas moram no domínio de Pedidos, a mesma régua do filtro "Em aberto" da lista.
export { STATUS_ABERTOS }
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
      // #3457: a linha leva à lista de Pedidos já filtrada no mesmo recorte (Em aberto, entrega até ontem), que
      // conta o mesmo número. Um controle só na primeira vista (teto 20 do Início).
      apoio: desde ? `O mais antigo é de ${desde}.` : 'Confira se já saíram.',
      acao: 'Ver na lista de Pedidos',
      href: hashDoRecorteDePedidos('abertos-de-dias-anteriores'),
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

// O número de uma linha do retrato. #3457 (nit da #3443): leitura parcial (a fonte não trouxe tudo) não vira número
// fechado: "pelo menos N", e parcial com zero não diz zero.
function numeroNoRetrato({ id, valor, parcial }) {
  if (id === 'financeiro') return moeda(valor)
  if (!parcial) return String(valor)
  return valor > 0 ? `pelo menos ${valor} (leitura parcial)` : 'sem leitura completa agora'
}

// O retrato que vai à assistente: data e hora da loja, os números do Pulso e o radar. Só contagens e valores
// agregados, escolhidos campo a campo: nome, telefone, endereço ou id de cliente nunca entram.
// #3457: o caixa leva o estado dele (aberto, fechado hoje, ainda não aberto, de outro dia aberto), o mesmo `detalhe`
// do cartão do Início, para a assistente não ler a gaveta de um caixa fechado como se estivesse aberto.
export function retratoDoDia(indicadores = [], radar = null, agoraMs = Date.now()) {
  const linhas = [`Data e hora da loja: ${dataHora(agoraMs)}.`]
  for (const indicador of indicadores) {
    const { id, valor, atual, detalhe } = indicador
    const nome = NOME_DO_NUMERO[id]
    if (!nome) continue
    const lido = atual === true && Number.isFinite(valor)
    const estadoDoCaixa = lido && id === 'financeiro' && detalhe ? ` ${detalhe}` : ''
    linhas.push(`${nome}: ${!lido ? 'sem leitura agora' : numeroNoRetrato(indicador)}.${estadoDoCaixa}`)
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
