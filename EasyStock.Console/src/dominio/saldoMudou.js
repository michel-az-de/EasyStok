import { moeda } from './formato'
import { saldoApi } from './pagamento'
import { rotuloDoMetodo } from './pedidosCadastro'

// #4169: o EasyStok não grava o pagamento à mão quando o que falta receber mudou depois que o formulário abriu. A frase compara o
// pedido daquela hora com o de agora: diz quem pagou, o cliente pelo link ou alguém da equipe, ou só de quanto para quanto mudou (item,
// cupom, devolução, pagamento desfeito). Sem diferença entre os dois, não há o que dizer.
const AUTOR_DO_LINK = 'Mercado Pago' // como o EasyStok assina o pagamento que o provedor confirmou

const quemPagou = ({ valor, meio, autorNome }) => (autorNome === AUTOR_DO_LINK
  ? `O cliente acabou de pagar ${moeda(valor)} pelo link.`
  : `${autorNome ?? 'Alguém da equipe'} acabou de registrar ${moeda(valor)} (${rotuloDoMetodo(meio)}).`)

export function pagamentosNovos(antes, agora) {
  const jaVistos = new Set(antes.pagamentosApi?.map((p) => p.pagamentoId))
  return (agora.pagamentosApi ?? []).filter((p) => !jaVistos.has(p.pagamentoId))
}

export function fraseDoSaldoQueMudou(antes, agora, { linkCancelado = false } = {}) {
  const novos = pagamentosNovos(antes, agora)
  const faltava = saldoApi(antes), falta = saldoApi(agora)
  if (!novos.length && falta === faltava) return null
  return [
    ...novos.map(quemPagou),
    !novos.length && (falta ? `O que falta receber mudou de ${moeda(faltava)} para ${moeda(falta)}.` : 'O pedido já está pago.'),
    linkCancelado && !novos.some((p) => p.autorNome === AUTOR_DO_LINK) && 'O link foi cancelado.',
    'Nada foi registrado agora.',
    novos.length && (falta ? `Falta receber ${moeda(falta)}.` : 'O pedido está pago.'),
  ].filter(Boolean).join(' ')
}
