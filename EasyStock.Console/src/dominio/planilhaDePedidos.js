// #3627: a planilha de Pedidos (Cadastros > Pedidos). Leva o filtro inteiro da tela, todas as páginas.
import { carimboDaPlanilha } from './carimboDaPlanilha'
import { telefoneNaTela } from './cadastros'
import { itensDaLinha, numeroDoPedido, rotuloDaSituacao, rotuloDoCanal, situacaoDoPagamento } from './pedidosCadastro'

const instante = (iso) => (iso ? new Date(iso) : null)
const itens = (pedido) => {
  const linha = itensDaLinha(pedido)
  return linha ? [linha.texto, linha.resto && `${linha.resto} ${linha.resto === '+1' ? 'item' : 'itens'}`].filter(Boolean).join(' ') : ''
}

const COLUNAS = [
  { titulo: 'Pedido', tipo: 'texto', valor: numeroDoPedido },
  { titulo: 'Feito em', tipo: 'dataHora', valor: (p) => instante(p.criadoEm) },
  { titulo: 'Canal', tipo: 'texto', valor: (p) => rotuloDoCanal(p.origem) ?? '' },
  { titulo: 'Cliente', tipo: 'texto', valor: (p) => p.clienteNome || 'Cliente sem nome' },
  { titulo: 'Telefone', tipo: 'texto', valor: (p) => telefoneNaTela(p.clienteTelefone) ?? '' },
  { titulo: 'Apto', tipo: 'texto', valor: (p) => p.clienteApt ?? '' },
  { titulo: 'Itens', tipo: 'texto', valor: itens },
  { titulo: 'Situação', tipo: 'texto', valor: (p) => rotuloDaSituacao(p.status) },
  { titulo: 'Atrasado', tipo: 'simNao', valor: (p) => p.atrasado === true },
  { titulo: 'Entrega agendada', tipo: 'dataHora', valor: (p) => instante(p.agendadoParaEm) },
  { titulo: 'Total', tipo: 'moeda', valor: (p) => p.total },
  { titulo: 'Pagamento', tipo: 'texto', valor: (p) => situacaoDoPagamento(p)?.texto ?? '' },
]

// `coleta`: { total, cortado } de colherPaginas.
export const planilhaDePedidos = (pedidos, { total = pedidos.length, cortado = false } = {}, agora = new Date()) => ({
  ...carimboDaPlanilha('pedidos', agora, { mostrados: pedidos.length, total, cortado, singular: 'pedido', plural: 'pedidos' }),
  aba: 'Pedidos',
  titulo: 'Pedidos',
  colunas: COLUNAS,
  linhas: pedidos,
})
