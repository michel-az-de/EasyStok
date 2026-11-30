import { chamarApi } from './cliente'

const rota = id => `/api/atendimento/conversas/${id}/comandas-cliente`
export const listarComandasCliente = id => chamarApi(rota(id))
export const encaminharEntregaComanda = (id, linkId, revisao) => chamarApi(`${rota(id)}/${linkId}/encaminhar-entrega`, { metodo: 'POST', corpo: { revisao } })
export const confirmarPedidoComanda = (id, linkId, revisao) => chamarApi(`${rota(id)}/${linkId}/confirmar-pedido`, { metodo: 'POST', corpo: { revisao } })
export const combinarFreteComanda = (id, linkId, revisao, valor) => chamarApi(`${rota(id)}/${linkId}/combinar-frete`, { metodo: 'POST', corpo: { revisao, valor } })
export const confirmarComandaCliente = (id, linkId, aceitar) => chamarApi(`${rota(id)}/${linkId}/confirmar`, { metodo: 'POST', corpo: { aceitar } })
export const salvarComandaCliente = (id, linkId, revisao, rascunho) => chamarApi(`${rota(id)}/${linkId}/rascunho`, { metodo: 'PUT', corpo: { revisao, rascunho } })
// #3537 F5: descarta a comanda aberta do link (204). Vencida sem edição não chega aqui: o aviso não a oferece.
export const descartarComandaCliente = (id, linkId) => chamarApi(`${rota(id)}/${linkId}`, { metodo: 'DELETE' })
// #3538 (C1): recibo ao cliente pelo WhatsApp. 200 traz `situacao`, `pdfEnviado` e `conversaId`; 409 traz o `codigo`.
export const enviarReciboCliente = (pedidoId) => chamarApi(`/api/pedidos/${encodeURIComponent(pedidoId)}/recibo-cliente`, { metodo: 'POST' })
