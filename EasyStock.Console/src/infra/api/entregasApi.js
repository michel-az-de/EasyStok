import { chamarApi } from './cliente'

// Entregas no modo API (F04). Pedidos pelo KDS (S19, com endereço e aprovação),
// entregadores, viagens e chamados (S44, `api/atendimento`), aprovação manual
// (S12, `api/storefront/pedidos`) e o cadastro da loja (S45, `api/minha-vitrine/entrega`).
// Toda rota usa a empresa do token; a API confere cada id contra ela.
export const listarPedidosEntrega = (status, data) =>
  chamarApi(`/api/kds/pedidos?status=${encodeURIComponent(status)}${data ? `&data=${data}` : ''}`)

// #2096: o cliente confirmou a encomenda (204); DELETE desfaz.
export const marcarConfirmacaoDoCliente = (pedidoId) =>
  chamarApi(`/api/pedidos/${encodeURIComponent(pedidoId)}/confirmacao-cliente`, { metodo: 'POST' })
export const desfazerConfirmacaoDoCliente = (pedidoId) =>
  chamarApi(`/api/pedidos/${encodeURIComponent(pedidoId)}/confirmacao-cliente`, { metodo: 'DELETE' })

export const listarAgendaEncomendas = (de, ate) =>
  chamarApi(`/api/atendimento/agenda?de=${encodeURIComponent(de)}&ate=${encodeURIComponent(ate)}`)

// Entregadores (policy Operador).
export const listarEntregadores = () => chamarApi('/api/atendimento/entregadores')
export const criarEntregador = (corpo) => chamarApi('/api/atendimento/entregadores', { metodo: 'POST', corpo })
export const desativarEntregador = (id) => chamarApi(`/api/atendimento/entregadores/${id}`, { metodo: 'DELETE' })

// Viagens: cada ação devolve a viagem montada de novo (com o link de rota).
const V = '/api/atendimento/viagens'
export const listarViagens = () => chamarApi(V)
// #2401 (C3.5): a chave faz a repetição depois de uma resposta perdida devolver a mesma viagem.
export const criarViagem = (entregadorId, chave = null) =>
  chamarApi(V, { metodo: 'POST', corpo: { entregadorId: entregadorId ?? null }, chave })
export const definirEntregadorViagem = (id, entregadorId) =>
  chamarApi(`${V}/${id}/entregador`, { metodo: 'PUT', corpo: { entregadorId: entregadorId || null } })
export const incluirParada = (id, pedidoId) => chamarApi(`${V}/${id}/paradas`, { metodo: 'POST', corpo: { pedidoId } })
export const retirarParada = (id, pedidoId) => chamarApi(`${V}/${id}/paradas/${pedidoId}`, { metodo: 'DELETE' })
export const reordenarParada = (id, pedidoId, ordem) =>
  chamarApi(`${V}/${id}/paradas/${pedidoId}/ordem`, { metodo: 'PUT', corpo: { ordem } })
// `keepalive` (#2005, estoque-10): a saída e a entrega pendentes saem ao fechar ou esconder a aba.
export const sairParaEntrega = (id) => chamarApi(`${V}/${id}/sair`, { metodo: 'POST', keepalive: true })
// I9.2 (#1691): corrida externa da viagem, com custo.
export const listarCorridas = (id) => chamarApi(`${V}/${id}/corridas`)
export const registrarCorrida = (id, corpo, chave = null) => chamarApi(`${V}/${id}/corridas`, { metodo: 'POST', corpo, chave })
export const corrigirCorrida = (id, corridaId, corpo) => chamarApi(`${V}/${id}/corridas/${corridaId}`, { metodo: 'PUT', corpo })
// #2162: corrida chamada pela API da Lalamove. A cotação vale 5 min; o preço da chamada vem dela, relida no servidor.
export const conexaoDespacho = () => chamarApi('/api/atendimento/corridas/conexao')
export const cotarCorrida = (id, veiculo) => chamarApi(`${V}/${id}/corridas/cotacao`, { metodo: 'POST', corpo: { veiculo } })
export const chamarCorrida = (id, corpo) => chamarApi(`${V}/${id}/corridas/chamar`, { metodo: 'POST', corpo })
export const atualizarCorrida = (id, corridaId) => chamarApi(`${V}/${id}/corridas/${corridaId}`)
// #3789: o servidor consulta, cancela e consulta de novo na Lalamove, com 15 s em cada chamada.
export const cancelarCorrida = (id, corridaId) =>
  chamarApi(`${V}/${id}/corridas/${corridaId}/cancelar`, { metodo: 'POST', prazoMs: 50000 })
// #2168: a corrida que a Lalamove não confirmou só sai com a atendente dizendo que conferiu o painel.
export const liberarCorrida = (id, corridaId) => chamarApi(`${V}/${id}/corridas/${corridaId}/liberar`, { metodo: 'POST' })
export const gorjetaCorrida = (id, corridaId, centavos) =>
  chamarApi(`${V}/${id}/corridas/${corridaId}/gorjeta`, { metodo: 'POST', corpo: { centavos } })
// #1776 (item 19): com saldo a receber a API responde 409 SALDO_A_RECEBER até `confirmarSaldoAReceber`.
export const marcarParadaEntregue = (id, pedidoId, confirmarSaldoAReceber = false) =>
  chamarApi(`${V}/${id}/paradas/${pedidoId}/entregue`, { metodo: 'POST', corpo: { confirmarSaldoAReceber }, keepalive: true })
export const desfazerViagem = (id) => chamarApi(`${V}/${id}/desfazer`, { metodo: 'POST' })
// J2 (#1990): "Entrega própria" desativada volta em vez de virar cadastro duplicado.
export const listarEntregadoresComInativos = () => chamarApi('/api/atendimento/entregadores?incluirInativos=true')
export const reativarEntregador = (id) => chamarApi(`/api/atendimento/entregadores/${id}/reativar`, { metodo: 'POST' })

// Chamados de entregador (texto livre).
const C = '/api/atendimento/chamados-entregador'
export const listarChamados = () => chamarApi(C)
export const abrirChamado = (texto, viagemId) => chamarApi(C, { metodo: 'POST', corpo: { texto, viagemId: viagemId ?? null } })
export const atenderChamado = (id) => chamarApi(`${C}/${id}/atender`, { metodo: 'POST' })
export const cancelarChamado = (id) => chamarApi(`${C}/${id}/cancelar`, { metodo: 'POST' })

// S12: a exceção (fora de área) que a dona aprova ou recusa.
export const aprovarPedido = (id) => chamarApi(`/api/storefront/pedidos/${id}/aprovar`, { metodo: 'POST', corpo: {} })
export const recusarPedido = (id, motivo) =>
  chamarApi(`/api/storefront/pedidos/${id}/recusar`, { metodo: 'POST', corpo: { motivo } })

// S45 (policy Admin): janelas, zonas de frete e bloqueios.
const E = '/api/minha-vitrine/entrega'
export const listarJanelas = () => chamarApi(`${E}/janelas`)
export const criarJanela = (corpo) => chamarApi(`${E}/janelas`, { metodo: 'POST', corpo })
export const atualizarJanela = (id, corpo) => chamarApi(`${E}/janelas/${id}`, { metodo: 'PUT', corpo })
export const excluirJanela = (id) => chamarApi(`${E}/janelas/${id}`, { metodo: 'DELETE' })
export const definirJanelaAtiva = (id, ativa) => chamarApi(`${E}/janelas/${id}/ativa`, { metodo: 'POST', corpo: { ativa } })
export const listarZonas = () => chamarApi(`${E}/zonas`)
export const criarZona = (corpo) => chamarApi(`${E}/zonas`, { metodo: 'POST', corpo })
export const atualizarZona = (id, corpo) => chamarApi(`${E}/zonas/${id}`, { metodo: 'PUT', corpo })
export const excluirZona = (id) => chamarApi(`${E}/zonas/${id}`, { metodo: 'DELETE' })
export const definirZonaAtiva = (id, ativa) => chamarApi(`${E}/zonas/${id}/ativa`, { metodo: 'POST', corpo: { ativa } })
export const listarBloqueios = (de, ate) => chamarApi(`${E}/bloqueios?de=${de}&ate=${ate}`)
export const criarBloqueio = (corpo) => chamarApi(`${E}/bloqueios`, { metodo: 'POST', corpo })
export const removerBloqueio = (id) => chamarApi(`${E}/bloqueios/${id}`, { metodo: 'DELETE' })
// I2.2 (#1651): frete por distância (cozinha, raio e faixas) e o "testar um endereço".
export const obterFreteRaio = () => chamarApi(`${E}/raio`)
export const salvarFreteRaio = (corpo) => chamarApi(`${E}/raio`, { metodo: 'PUT', corpo })
export const testarFreteRaio = (corpo) => chamarApi(`${E}/raio/testar`, { metodo: 'POST', corpo })
