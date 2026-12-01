// #3537 F5: o que o Novo pedido faz depois de gerar: receber o Pago agora e mandar o recibo ao cliente. As regras
// estão em `dominio/novoPedido.js`; aqui só a sequência de chamadas, com as dependências por parâmetro (as provas
// passam versões falsas).
import { obterPedido, pedidoDaApi } from '../infra/api/comandaApi'
import { descartarComandaCliente, enviarReciboCliente } from '../infra/api/comandasClienteApi'
import { passoDoPagoAgora, recusaDoDescarte, textoDaComandaQueFicou, textoDaRecusaDoRecibo, textoDoRecibo } from '../dominio/novoPedido'

export const TENTAR_DE_NOVO = 'Tentar de novo'

// O pedido da conversa só serve se for o mesmo que foi gerado (a conversa pode ter trocado de pedido).
// #3537 F8c: a leitura vem crua da API; sem `pedidoDaApi` o saldo não era achado e o Pago agora nunca lançava.
export const lerPedidoDaConversa = (conversaId, pedidoId) => obterPedido(conversaId)
  .then((lido) => (lido?.pedidoId === pedidoId ? pedidoDaApi(lido) : null))

// Cada tentativa relê o pedido antes de lançar. Só `registrar` mexe no caixa; quem chama guarda o `estado`.
export async function receberAgora({ pedidoId, lerPedido, registrar, metodo }) {
  let pedido = null
  try { pedido = await lerPedido(pedidoId) } catch { pedido = null }
  const passo = passoDoPagoAgora(pedido)
  if (passo.acao === 'pago') return { estado: 'pago' }
  if (passo.acao === 'parar') return { estado: 'parado', mensagem: passo.motivo }
  if (passo.acao === 'conferir') return { estado: 'pendente', mensagem: passo.motivo }
  const resultado = await registrar({ pedidoId, pedido, valor: passo.valor, metodo })
  if (resultado.ok) return { estado: 'pago', valor: passo.valor }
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

// #3537 F6b: descarta a comanda do link. Não lança: quem chama tira da tela (`saiu`) e mostra o aviso.
export async function descartarDoLink(conversaId, linkId, descartar = descartarComandaCliente) {
  try { await descartar(conversaId, linkId) } catch (erro) { return recusaDoDescarte(erro) }
  return { saiu: true, aviso: null }
}

// Depois do pedido registrado, as comandas usadas saem do link. A falha só vira aviso; 404 é comanda que já saiu.
export async function descartarComandasUsadas(conversaId, linkIds, descartar = descartarComandaCliente) {
  const avisos = new Set()
  for (const linkId of linkIds) {
    try { await descartar(conversaId, linkId) } catch (erro) { if (erro?.status !== 404) avisos.add(textoDaComandaQueFicou(erro)) }
  }
  return [...avisos].join(' ') || null
}

// Comanda já usada nesta aba, mesmo depois de fechar ou recarregar: reaberta, "Usar" diz o que voltou.
const USADA = 'easystok.comanda-usada.'
export function marcarComandaUsada(linkId) {
  try { globalThis.sessionStorage?.setItem(USADA + linkId, '1') } catch { /* sem armazenamento, vale o que já está no pedido */ }
}
export function comandaJaUsada(linkId) {
  try { return globalThis.sessionStorage?.getItem(USADA + linkId) === '1' } catch { return false }
}
