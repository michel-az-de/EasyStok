import { API_BASE } from '../fonteDados'
import { janelaDoId } from '../../dominio/agendaDeEntrega'
import { urlDeExibicaoDaFoto } from '../../dominio/vitrineCardapio'
import { partesDoSku, skuDaPorcao } from '../../dominio/cardapio'
import { comChavesUnicas } from '../../dominio/pedido'
import { MEIOS_NA_ENTREGA, MEIO_PIX_DIRETO, observacaoDoPagamentoNaEntrega, pagamentoNaEntregaDasObservacoes } from '../../dominio/cobranca'
import { chamarApi, lerDaLoja } from './cliente'
import { instante } from './traducaoConversas'
import { lerSessao } from './sessao'

// Comanda da conversa na API real (F03): cardápio e janelas da vitrine da empresa logada,
// o pedido da conversa (S10) com a cobrança do Mercado Pago (S11) e o estado dos dois.
// A regra (preço, frete, vaga, prazo, cobrança) é do EasyStok; aqui só se traduz o formato.
const BASE = '/api/atendimento'
const pedidoDaConversa = (conversaId) => `${BASE}/conversas/${conversaId}/pedido`

const LINHA_DO_CONTRATO = { paraServir: 'servir', prepararEmCasa: 'casa' }

// Item do cardápio público → produto do console. O `sku` é o `cardapioItemId`, que é o que
// o pedido recebe. Sem controle de saldo, `estoque` fica nulo (o domínio lê como sem limite).
export const produtoDaApi = (item, porcoes = []) => ({
  sku: item.id,
  // M1.4b (#1531): porções do prato (só a comanda as vê por enquanto); vazio = preço único.
  porcoes: (porcoes ?? []).map((p) => ({
    id: p.id, rotulo: p.rotulo, preco: p.preco, peso: p.peso ?? '', disponivel: p.disponivel !== false, padrao: p.padrao === true,
  })),
  nome: item.nome,
  descricao: item.descricao ?? '',
  tempoPreparoMinutos: item.tempoPreparoMinutos ?? null,
  linha: LINHA_DO_CONTRATO[item.linha] ?? 'servir',
  porcao: item.pesoExibicao ?? '',
  preco: item.precoCentavos / 100,
  estoque: item.estoqueAtual ?? null,
  disponivelHoje: item.disponivel !== false,
  categoria: item.categoria ?? null,
  // #1448: a foto passa pela rota de mídia da API, de qualquer host gravado na URL.
  foto: urlDeExibicaoDaFoto(item.imagemUrl, API_BASE),
  fotos: (item.fotos?.length ? item.fotos : item.imagemUrl ? [item.imagemUrl] : [])
    .map((url) => urlDeExibicaoDaFoto(url, API_BASE)).filter(Boolean),
  // M1.2 (#1482): item novo em validação (RN-15) e novidade com prazo (fim do dia, hora da loja).
  emValidacao: item.emValidacao === true,
  novidadeAte: item.novidadeAte ? `${item.novidadeAte}T23:59:59-03:00` : null,
})

const DIA_DA_SEMANA = ['dom', 'seg', 'ter', 'qua', 'qui', 'sex', 'sáb']

function rotuloDoDia(data) {
  const [ano, mes, dia] = data.split('-').map(Number)
  const semana = DIA_DA_SEMANA[new Date(ano, mes - 1, dia).getDay()]
  return `${semana} ${String(dia).padStart(2, '0')}/${String(mes).padStart(2, '0')}`
}

// A janela da API tem data; o id do console junta os dois para o pedido saber o que reservar.
export const idDaJanela = (janelaId, data) => `${janelaId}|${data}`
export { janelaDoId }

export const janelaDaApi = (j) => ({
  id: idDaJanela(j.janelaId, j.data),
  rotulo: `${rotuloDoDia(j.data)} · ${j.horaInicio && j.horaFim ? `${j.horaInicio.slice(0, 5)} às ${j.horaFim.slice(0, 5)} · ` : ''}${j.label}`,
  vagas: j.vagasRestantes,
  capacidade: j.capacidade,
})

const ESTADO_DO_STATUS = {
  rascunho: 'aguardando',
  aguardando_pagamento: 'aguardando',
  aguardando_aprovacao_baba: 'pago',
  aprovado_baba: 'pago',
  aguardando: 'pago',
  preparando: 'preparo',
  pronto: 'embalado',
  saiu_para_entrega: 'entrega',
  entregue: 'entregue',
  cancelado: 'cancelado',
}

// #1474 (R1): etapa da esteira do console → status da API (`StatusPedidoMapper`), o mesmo que a
// Cozinha manda. "Pago" não se marca por aqui: entra pela cobrança ou pela baixa à mão.
export const STATUS_DO_PASSO = {
  preparo: 'preparando',
  embalado: 'pronto',
  entrega: 'saiu_para_entrega',
  entregue: 'entregue',
}

export const FORMA_NA_ENTREGA = 'na_entrega'
export const FORMA_ONLINE = 'online'
// #2233: Pix pela chave da loja, sem Mercado Pago (`MEIO_PIX_DIRETO`).
export const FORMA_PIX_DIRETO = 'pix_direto'
export const formaDoMeio = (meio) => {
  if (meio === MEIO_PIX_DIRETO) return FORMA_PIX_DIRETO
  return MEIOS_NA_ENTREGA.has(meio) ? FORMA_NA_ENTREGA : FORMA_ONLINE
}

const ms = (valor) => (valor ? new Date(instante(valor)).getTime() : null)

// Cobrança da API → formato de `dominio/cobranca.js`, para `situacaoDaCobranca` e as telas
// lerem igual ao modo demonstração. Expirada sai pelo próprio `expiraEm` vencido.
function cobrancaDaApi(c, meioAnterior, naEntregaGravado = null) {
  if (!c) return null
  const naEntrega = c.provedor === FORMA_NA_ENTREGA
  // #2233: Pix direto é baixa à mão como a na entrega, com o copia e cola da chave da loja.
  const pixDireto = c.provedor === FORMA_PIX_DIRETO
  // Sem meio anterior (polling, recarga), o meio é o padrão da forma: link do Mercado Pago
  // online, maquininha na entrega. Antes caía em `undefined` e a tela mostrava "Pix" (F07).
  // J2 (#1990): sem meio anterior (página recarregada), o dinheiro na entrega gravado nas observações
  // vale mais que o padrão da forma. O meio que a tela já tem continua mandando.
  const meio = pixDireto
    ? MEIO_PIX_DIRETO
    : meioAnterior && meioAnterior !== MEIO_PIX_DIRETO && naEntrega === MEIOS_NA_ENTREGA.has(meioAnterior)
    ? meioAnterior
    : naEntrega && naEntregaGravado
      ? naEntregaGravado.meio
      : (naEntrega ? 'maquininha' : 'cartao-link')
  const criadaEm = ms(c.criadaEm)
  return {
    id: c.cobrancaId,
    meio,
    metodoRecebido: c.metodoPagamento ?? null,
    manual: naEntrega || pixDireto,
    valor: c.valor,
    copiaECola: pixDireto ? c.pixCopiaCola ?? null : null,
    link: c.linkPagamento ?? null,
    criadaEm,
    expiraEm: ms(c.expiraEm),
    comprovanteEm: null,
    pagaEm: ms(c.pagaEm),
    valorPago: c.valorPago ?? null,
    liberadaEm: null,
    tentativa: c.tentativa,
    diferenca: false,
    estornadaEm: c.status === 'Estornada' ? criadaEm : null,
    canceladaEm: c.status === 'Cancelada' ? criadaEm : null,
    statusApi: c.status,
  }
}

// Pedido persistido: a janela vem da vaga no servidor, inclusive após recarregar a página.
export function pedidoDaApi(p, anterior = null) {
  if (!p) return null
  const naEntregaGravado = pagamentoNaEntregaDasObservacoes(p.observacoes)
  const cobranca = cobrancaDaApi(p.cobranca, anterior?.meio, naEntregaGravado)
  const cobertura = p.alocado ?? p.totalPago ?? 0
  if (cobranca) cobranca.diferenca = cobertura > 0
    && ['Pendente', 'Expirada'].includes(cobranca.statusApi)
    && Math.round(cobranca.valor * 100) === Math.round((p.total - cobertura) * 100)
  return {
    pedidoId: p.pedidoId,
    // Mesmo código curto do backend (VariaveisAtendimento.CodigoCurto): o que o cliente lê.
    numero: p.numeroComanda || p.pedidoId.replace(/-/g, '').slice(0, 8).toUpperCase(),
    estado: ESTADO_DO_STATUS[p.status] ?? 'aguardando',
    statusApi: p.status,
    // #2005 (console-22): status novo no servidor que o console não conhece. Cai em "aguardando" só para a
    // tela não quebrar; a cobrança e a baixa ficam bloqueadas (a Ficha mostra o status cru).
    statusDesconhecido: p.status != null && !Object.hasOwn(ESTADO_DO_STATUS, p.status),
    // #1474: pedido fora da área liberado espera aprovação; a baixa manual é barrada antes.
    requerAprovacao: Boolean(p.requerAprovacao),
    janela: p.janela ? idDaJanela(p.janela.janelaId, p.janela.data) : null,
    janelaRotulo: p.janela ? janelaDaApi(p.janela).rotulo : null,
    entregador: anterior?.entregador ?? null,
    // #3531: o servidor não guarda a identidade da linha; o prato repetido ganha número ao ser lido.
    itens: comChavesUnicas(p.itens.map((i) => ({
      // M1.4b (#1531): linha de porção volta com o sku composto, o mesmo que a comanda somou.
      sku: i.variacaoId ? skuDaPorcao(i.cardapioItemId, i.variacaoId) : i.cardapioItemId,
      qtd: i.quantidade, obs: i.observacao ?? '', acrescimo: false, entrouEm: null,
      // #1683: retrato da linha no pedido; a Ficha usa quando o prato saiu do cardápio visível.
      nome: i.nome, precoUnitario: i.precoUnitario, porcao: i.porcao ?? '',
    }))),
    observacoes: p.observacoes ?? '',
    trocoPara: naEntregaGravado?.trocoPara ?? null,
    agradecimentoEnviado: anterior?.agradecimentoEnviado ?? false,
    pagamentos: [],
    totalPagoApi: p.totalPago ?? 0,
    alocadoApi: p.alocado ?? undefined,
    // #3611: o servidor decide o que falta receber e se cancelar exige a gerência; nulos sem o saldo financeiro.
    aReceberApi: p.aReceber ?? undefined,
    exigeGerenciaApi: p.exigeGerenciaParaCancelar ?? undefined,
    sinalNaReserva: Boolean(p.sinalNaReserva),
    pagamentosApi: p.pagamentos?.map((pag) => ({
      valor: pag.valor, coberto: pag.valor, em: ms(pag.pagoEm), meio: pag.metodo, pagamentoId: pag.id,
      ...(pag.registradoPorNome ? { autorNome: pag.registradoPorNome } : {}),
    })),
    meio: cobranca?.meio ?? anterior?.meio ?? null,
    cobranca,
    frete: p.frete,
    desconto: p.desconto ?? 0,
    totalApi: p.total,
    ...(p.leitura ? { leitura: p.leitura } : {}),
  }
}

export const listarCardapio = async () => {
  const r = await lerDaLoja(`${BASE}/comanda/cardapio`)
  return (r?.itens ?? []).map((item) => produtoDaApi(item, r?.porcoes?.[item.id]))
}

export async function listarJanelas({ itens = [], dataInicio = null, dataFim = null } = {}) {
  const busca = new URLSearchParams()
  if (dataInicio) busca.set('dataInicio', dataInicio)
  if (dataFim) busca.set('dataFim', dataFim)
  for (const sku of itens) busca.append('itens', partesDoSku(sku).itemSku)
  const resposta = await chamarApi(`${BASE}/comanda/janelas?${busca}`)
  return {
    lojaDisponivel: Boolean(resposta?.lojaDisponivel),
    janelas: (resposta?.janelas ?? []).map(janelaDaApi),
  }
}

// #1548: a API não carimba o pedido, então cada leitura leva a ordem em que SAIU. A polling e a
// recarga de uma ação se cruzam; o reducer descarta a que saiu antes (`pedidoMesclado`).
let ultimaLeitura = 0
export async function obterPedido(conversaId) {
  ultimaLeitura = Math.max(Date.now(), ultimaLeitura + 1)
  const leitura = ultimaLeitura
  const pedido = await chamarApi(pedidoDaConversa(conversaId))
  return pedido && { ...pedido, leitura }
}

export async function listarJanelasPedido(pedidoId, data = '') {
  const busca = data ? `?dataInicio=${encodeURIComponent(data)}&dataFim=${encodeURIComponent(data)}` : ''
  const resposta = await chamarApi(`/api/pedidos/${pedidoId}/janelas${busca}`)
  return {
    lojaDisponivel: resposta.lojaDisponivel,
    janelas: resposta.janelas.map(janelaDaApi),
    atual: resposta.atual ? janelaDaApi(resposta.atual) : null,
  }
}

export const trocarJanelaPedido = (pedidoId, janela, avisarCliente) =>
  chamarApi(`/api/pedidos/${pedidoId}/janela`, {
    metodo: 'PATCH', corpo: { ...janelaDoId(janela), avisarCliente }, sinal: AbortSignal.timeout(15000),
  })

// Comanda local → corpo do POST. Itens com o mesmo sku e anotações diferentes seguem como
// linhas próprias (RN-20); acréscimo só existe depois do pagamento, fora deste caminho.
export function corpoDoPedido(pedido) {
  const janela = janelaDoId(pedido?.janela)
  // J2 (#1990): dinheiro na entrega e o troco vão nas observações do pedido (a Cozinha e as
  // Entregas leem). Outro meio não manda o campo: o corpo segue o de antes.
  const observacoes = observacaoDoPagamentoNaEntrega({ meio: pedido?.meio, trocoPara: pedido?.trocoPara })
  return {
    ...(pedido?.identidadeProposta ? { clienteId: pedido.identidadeProposta.clienteId, vinculoRevisao: pedido.identidadeProposta.vinculoRevisao } : {}),
    ...(observacoes ? { observacoes } : {}),
    itens: (pedido?.itens ?? []).map((l) => {
      const { itemSku, variacaoId } = partesDoSku(l.sku)
      return { cardapioItemId: itemSku, qtd: l.qtd, observacao: l.obs || null, ...(variacaoId ? { variacaoId } : {}) }
    }),
    janelaId: janela?.janelaId ?? null,
    dataEntrega: janela?.data ?? null,
    forma: formaDoMeio(pedido?.meio),
    // #2219: frete combinado com o cliente (CEP fora da área). Zero é frete grátis combinado.
    ...(pedido?.freteCombinado != null ? { freteCombinado: pedido.freteCombinado } : {}),
    // #3537: endereço salvo escolhido no cadastro. Sem ele, a API usa o padrão do cliente.
    ...(pedido?.enderecoId ? { enderecoId: pedido.enderecoId } : {}),
  }
}

export const gerarPedido = (conversaId, corpo) =>
  chamarApi(pedidoDaConversa(conversaId), { metodo: 'POST', corpo })

// #1884 ("Quanto fica?"): o corpo do pedido sem forma de pagamento nem envio.
export function corpoDaSimulacao(pedido) {
  const { itens, janelaId, dataEntrega, freteCombinado, enderecoId } = corpoDoPedido(pedido)
  return { itens, janelaId, dataEntrega, ...(freteCombinado != null ? { freteCombinado } : {}), ...(enderecoId ? { enderecoId } : {}) }
}

// Só lê: o servidor calcula frete, total, sinal e restante com as regras do pedido e não cria nada.
export const simularPedido = (conversaId, corpo, sinal = undefined) =>
  chamarApi(`${pedidoDaConversa(conversaId)}/simulacao`, { metodo: 'POST', corpo, sinal })

// Emissão do link da S11 para pedido que nasceu sem cobrança (Mercado Pago fora na hora).
export const reemitirCobranca = (pedidoId) =>
  chamarApi(`/api/pedidos/${pedidoId}/cobranca`, { metodo: 'POST' })

export const conferirPagamentoOnline = (pedidoId) =>
  chamarApi(`/api/pedidos/${pedidoId}/cobranca/conferir`, { metodo: 'POST', sinal: AbortSignal.timeout(20000) })

// Troca de forma da S11: com conversa aberta, o link novo sai ao cliente pelo EasyStok.
export const trocarFormaPagamento = (pedidoId, forma) =>
  chamarApi(`/api/pedidos/${pedidoId}/cobranca/forma`, { metodo: 'POST', corpo: { forma } })

// J2 (#1990): a rota mora em `pagamentosPedidoApi.js`, que as Entregas também usam.
export { registrarPagamentoManual } from './pagamentosPedidoApi'

// Com o id, repetir o pedido depois de resposta perdida não desfaz o pagamento anterior.
export const desfazerPagamentoManual = (pedidoId, motivo, pagamentoId = null) =>
  chamarApi(`/api/pedidos/${pedidoId}/pagamento-manual/desfazer`, {
    metodo: 'POST', corpo: pagamentoId ? { motivo, pagamentoId } : { motivo },
  })

export const cancelarPedido = (pedidoId, motivo) =>
  chamarApi(`/api/pedidos/${pedidoId}/cancelar`, {
    metodo: 'POST', corpo: { empresaId: lerSessao()?.empresa?.id, id: pedidoId, motivo, origem: 'console' },
    sinal: AbortSignal.timeout(15000),
  })
