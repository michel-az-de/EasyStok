// #3537 F5: o que o Novo pedido faz depois de gerar: receber o Pago agora e mandar o recibo ao cliente. As regras
// estão em `dominio/novoPedido.js`; aqui só a sequência de chamadas, com as dependências por parâmetro (as provas
// passam versões falsas).
import { obterPedido } from '../infra/api/comandaApi'
import { enviarReciboCliente } from '../infra/api/comandasClienteApi'
import { passoDoPagoAgora, textoDaRecusaDoRecibo, textoDoRecibo } from '../dominio/novoPedido'

export const TENTAR_DE_NOVO = 'Tentar de novo'

// O pedido da conversa só serve se for o mesmo que foi gerado (a conversa pode ter trocado de pedido).
export const lerPedidoDaConversa = (conversaId, pedidoId) => obterPedido(conversaId)
  .then((pedido) => (pedido?.pedidoId === pedidoId ? pedido : null))

// Cada tentativa relê o pedido antes de lançar. Só `registrar` mexe no caixa; quem chama guarda o `estado`.
export async function receberAgora({ pedidoId, lerPedido, registrar, metodo }) {
  let pedido = null
  try { pedido = await lerPedido(pedidoId) } catch { pedido = null }
  const passo = passoDoPagoAgora(pedido)
  if (passo.acao === 'pago') return { estado: 'pago' }
  if (passo.acao === 'parar') return { estado: 'parado', mensagem: passo.motivo }
  if (passo.acao === 'conferir') return { estado: 'pendente', mensagem: passo.motivo }
  const resultado = await registrar({ pedidoId, pedido, valor: passo.valor, metodo })
  if (resultado.ok) return { estado: 'pago' }
  return { estado: 'pendente', mensagem: resultado.erro }
}

// Recibo depois de gerar ou de pagar. Falha não é repetida aqui: quem chama oferece "Tentar de novo".
export async function avisarReciboDoPedido(pedidoId, enviar = enviarReciboCliente) {
  try {
    return { ok: true, texto: textoDoRecibo(await enviar(pedidoId)), podeTentar: false }
  } catch (erro) {
    return { ok: false, texto: textoDaRecusaDoRecibo(erro), podeTentar: true }
  }
}
