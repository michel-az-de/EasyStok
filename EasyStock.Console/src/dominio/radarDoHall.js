import { dataIsoNoFuso, diaMes, somarDiasIso } from './formato'
import { hashDoRecorteDePedidos, STATUS_ABERTOS } from './pedidosCadastro'

// #3435: Mesa do dia no Início. O Radar da casa aponta o que ficou de dias anteriores.
// Tudo aqui é puro: a leitura mora no ciclo do Pulso.

// #3457: as situações abertas moram no domínio de Pedidos, a mesma régua do filtro "Em aberto" da lista.
export { STATUS_ABERTOS }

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
