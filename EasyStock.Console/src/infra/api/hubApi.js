import { caixaDiaDaApi } from './caixaApi'
import { chamarApi } from './cliente'
import { obterPedido, pedidoDaApi } from './comandaApi'
import { listarMensagens } from './conversasApi'
import { contextoCadastro } from './cadastrosApi'
import { obterResumoDePedidos } from './pedidosCadastroApi'
import { conversaDaApi } from './traducaoConversas'
import { combinarSinais } from './sinais'
import { naFilaPrecisaDeVoce } from '../../dominio/grupoDaFila'

const DETALHES_POR_VEZ = 4
// #4068: prazo da etapa inteira dos detalhes; vencido, conta com o que já leu e marca `parcial`.
const PRAZO_DOS_DETALHES_MS = 10000

// #4068: a conversa no formato da regra da fila, para o Início contar como o Balcão. A lista não traz pedido nem
// mensagens: completa só quem ela não põe na espera mas tem fala sem resposta (alergia antiga) ou pedido em
// andamento (valor pago diferente).
async function comConversa(vistas, sinal, prazoMs) {
  const itens = [...vistas.values()].map((item) => ({ ...item, conversa: conversaDaApi(item, [], null) }))
  const emDuvida = itens.filter((item) => item.situacao !== 'Encerrada' && (item.pedidoEmAndamentoId || item.aguardaResposta)
    && !naFilaPrecisaDeVoce(item.conversa, Date.now()))
  const prazo = AbortSignal.timeout(prazoMs)
  const daEtapa = combinarSinais([sinal, prazo].filter(Boolean))
  let faltou = false
  for (let i = 0; i < emDuvida.length && !prazo.aborted; i += DETALHES_POR_VEZ) {
    await Promise.all(emDuvida.slice(i, i + DETALHES_POR_VEZ).map(async (item) => {
      try {
        const [mensagens, pedido] = await Promise.all([
          item.aguardaResposta ? listarMensagens(item.id, { sinal: daEtapa }) : null,
          item.pedidoEmAndamentoId ? obterPedido(item.id, daEtapa) : null,
        ])
        item.conversa = { ...conversaDaApi(item, mensagens, null), pedido: pedidoDaApi(pedido) }
      } catch { faltou = true /* fica com o que a lista diz */ }
    }))
    sinal?.throwIfAborted()
  }
  return { itens, parcial: faltou || prazo.aborted }
}

// Só resumos e contagens, sem mensagens nem alterações (da fila vêm nome e foto, para os rostos do cartão). Teto da inbox é explícito.
export async function lerInboxDoHub(sinal, prazoDosDetalhesMs = PRAZO_DOS_DETALHES_MS) {
  const vistas = new Map()
  for (let pagina = 1; pagina <= 10; pagina += 1) {
    const itens = await chamarApi(`/api/atendimento/conversas?limite=100&pagina=${pagina}`, { sinal })
    if (!Array.isArray(itens) || itens.some((item) => !item?.id || !['Assumida', 'Encerrada'].includes(item.situacao) || typeof item.aguardaResposta !== 'boolean')) throw new Error('Não foi possível conferir as conversas.')
    for (const item of itens) vistas.set(item.id, item)
    if (itens.length < 100) return comConversa(vistas, sinal, prazoDosDetalhesMs)
  }
  return { ...await comConversa(vistas, sinal, prazoDosDetalhesMs), parcial: true }
}

export async function lerPedidosDoHub(sinal) {
  const itens = await chamarApi('/api/kds/pedidos', { sinal })
  if (!Array.isArray(itens) || itens.some((item) => !item?.id || typeof item.status !== 'string')) throw new Error('Não foi possível conferir os pedidos.')
  return { itens, parcial: itens.length >= 200 }
}

// #1839 D: pratos com pendência de apresentação, para a linha viva do cartão Cardápio.
export async function lerCardapioDoHub(sinal) {
  const itens = (await chamarApi('/api/atendimento/comanda/cardapio/gestao', { sinal })) ?? []
  if (!Array.isArray(itens)) throw new Error('Não foi possível conferir o cardápio.')
  return { itens: itens.map((item) => ({ hoje: item.disponivel === true, arquivado: item.arquivado === true, pendencias: item.pendencias ?? [] })) }
}

// #3459: os números dos atalhos Clientes e Pedidos, com a consulta das telas de destino. Clientes: o total da aba Todas
// (sem filtro) e as abas "Sem pedido" (`lead`) e "Recompra". Só contagens: a página vem com uma linha e ela é descartada.
export async function lerClientesDoHub(sinal) {
  const contexto = contextoCadastro()
  const contar = async (extra) => {
    const parametros = new URLSearchParams({ ...(contexto.empresaId ? { empresaId: contexto.empresaId } : {}), page: 1, pageSize: 1, ...extra })
    const r = await chamarApi(`/api/clientes?${parametros}`, { identidadeEsperada: contexto.identidade, sinal, prazoComCancelamento: true, envelope: true })
    const total = r?.meta?.totalCount ?? r?.meta?.total
    if (!Number.isInteger(total)) throw new Error('A contagem de clientes não foi recebida.')
    return total
  }
  const [total, semPedido, recompra] = await Promise.all([contar({}), contar({ relacionamento: 'lead' }), contar({ relacionamento: 'recompra' })])
  return { total, semPedido, recompra }
}
// Pedidos: o resumo do período Hoje da tela Pedidos (a API soma e compara com ontem até esta hora).
export const lerVendasDoHub = (sinal) => obterResumoDePedidos({ periodo: 'hoje' }, contextoCadastro(), sinal)

export async function lerCaixaDoHub(sinal) {
  const dados = await chamarApi('/api/caixa/dia', { sinal })
  if (!Number.isFinite(dados?.saldoEsperado) || typeof dados.aberto !== 'boolean') throw new Error('O saldo do caixa não foi informado.')
  // #2078: a mesma tradução da tela do Caixa (`meio`, `esquecidoAberto`), para o Hall contar a gaveta igual.
  return caixaDiaDaApi(dados)
}
