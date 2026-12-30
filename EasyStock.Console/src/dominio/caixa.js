// Caixa do dia (rodada 13, issue #44). Modelado igual ao EasyStok (mapa da
// rodada, `auditoria/decisoes/106-r13-caixa.md`): não existe "sessão de
// caixa" como agregado, o dia é a AGREGAÇÃO de lançamentos `MovimentoCaixa`
// com `tipo` abertura/entrada/saida/fechamento e `categoria` texto livre
// (sangria e despesa são `saida` com categoria diferente, não tipos próprios).
// Puro: nenhuma função aqui lê relógio nem gera id sozinha, tudo chega por
// parâmetro, igual ao resto do domínio.
//
// Pagamento de pedido (Pix, maquininha etc., domínio de `dominio/cobranca.js`)
// NUNCA vira `MovimentoCaixa`: fica em `PedidoPagamento` (aqui, o registro que
// `dominio/pagamento.js: pagamentosDoPedido` já devolve) e o resumo do caixa
// SOMA os dois mundos sem misturar os dados de um dentro do outro.

import { dataIsoNoFuso, horaCurta, inicioDoDiaNoFuso, moeda, plural } from './formato.js'
import { aDevolverDe } from './cobranca.js'
import { METODO_IFOOD, meioEhIfood, normalizarMetodoCaixa, pagamentosDoPedido } from './pagamento.js'
import { itemPorSku } from './cardapio.js'
import { numeroDoDiaNaTela } from './pedido.js'

export const TIPOS_MOVIMENTO = {
  ABERTURA: 'abertura', ENTRADA: 'entrada', SAIDA: 'saida', FECHAMENTO: 'fechamento',
}

// Sugestões de categoria (mapa EasyStok: "sangria e despesa são `saida` com
// categoria diferente"). Texto livre por baixo: a dona pode digitar outra
// categoria, estas são só atalho de um toque. #1474: suprimento é reforço de
// troco, dinheiro que ENTRA na gaveta; como saída ele subtraía da conta dela.
export const CATEGORIAS_SAIDA_SUGERIDAS = ['Sangria', 'Despesa']
// #1683: a venda de balcão recebida na hora não tinha atalho; a única entrada sugerida era o troco.
export const CATEGORIAS_ENTRADA_SUGERIDAS = ['Venda no balcão', 'Suprimento']
export const EXPLICACAO_DAS_CATEGORIAS = {
  [TIPOS_MOVIMENTO.SAIDA]: 'Sangria: tirar dinheiro para guardar. Despesa: pagar um gasto.',
  [TIPOS_MOVIMENTO.ENTRADA]: 'Suprimento: pôr troco.',
}

// #1683: fechar o caixa também decide a loja. O caixa do dia não reabre e a loja só abre com ele
// aberto (`aberturaDaLoja.js`, situação `fechadoHoje`).
export const AVISO_AO_FECHAR_CAIXA = 'Depois de fechar, o caixa de hoje não reabre. Sem caixa aberto, a loja não abre mais hoje. Os lançamentos de hoje não podem mais ser estornados.'

// J2 (#1990), item 5: devolução pendente não trava o fechamento (o dinheiro pode sair amanhã), mas o
// modal diz quanto e onde se resolve. Sem nada a devolver, nada.
// Pedido que não deu para conferir (`falhas`) é dito, para "nada a devolver" não ser presumido.
function avisoDeDevolucoes({ total = 0, pedidos = 0, falhas = 0 } = {}, orientacao, recorte = '') {
  const semConferir = falhas > 0 ? ` ${plural(falhas, 'pedido cancelado não foi conferido', 'pedidos cancelados não foram conferidos')}.` : ''
  if (!(total > 0)) return semConferir ? `Não deu para conferir tudo:${semConferir}` : null
  return `Há ${moeda(total)} a devolver de ${plural(pedidos, 'pedido cancelado', 'pedidos cancelados')}${recorte}. ${orientacao}${semConferir}`
}

export const avisoDeDevolucoesPendentes = (leitura) =>
  avisoDeDevolucoes(leitura, 'O fechamento não espera: registre a devolução no Pós-venda de cada pedido.')

// #2267: no Caixa do dia e no Extrato o pagamento do pedido cancelado parecia receita comum.
// #2512 (Q03): com `recorte`, o Caixa diz de quando é o pagamento que ele conta (hoje, ou desde a
// abertura no caixa esquecido aberto) e manda ao Extrato, que soma os cancelados de 90 dias.
export const avisoDeDevolucoesNasTelas = (leitura, recorte = null) => {
  if (!recorte) return avisoDeDevolucoes(leitura, 'Esse dinheiro entrou e está nos totais, mas não é da loja: registre a devolução no Pós-venda do pedido.')
  const quando = recorte.desde ? `desde ${recorte.desde.slice(8, 10)}/${recorte.desde.slice(5, 7)}` : 'hoje'
  return avisoDeDevolucoes(
    leitura,
    'Esse dinheiro está nos totais, mas não é da loja: registre a devolução no Pós-venda do pedido. Cancelados de outros dias ficam no Extrato.',
    ` com pagamento recebido ${quando}`,
  )
}

// #2275: o Extrato lê os cancelados dos últimos 90 dias, não o período da tela: o aviso diz isso e não
// afirma que o valor está nos totais.
export const avisoDeDevolucoesNoExtrato = (leitura) =>
  avisoDeDevolucoes(leitura, 'São pedidos cancelados dos últimos 90 dias: registre a devolução no Pós-venda de cada pedido.')

// #2275: o aviso do Caixa do dia conta só o que está nos totais: o pagamento que entrou no período
// (o mesmo recorte dos totais), sem o que já foi devolvido dele, limitado ao que ainda falta devolver.
// Período é "AAAA-MM-DD" de `de` a `ate` (o dia; ou desde a abertura, no caixa esquecido aberto).
// Cancelado de fora do período não some: segue no Pós-venda e no Extrato. Pagamento sem data válida não conta.
// #3862: o pagamento do iFood não entra no período; quem devolve é o iFood e ele nunca foi à gaveta da loja.
export function aDevolverDoDia(dados, de, ate = de) {
  const aDevolver = aDevolverDe(dados)
  const noPeriodo = (dados?.pagamentos ?? [])
    .filter((p) => {
      if (meioEhIfood(p.metodo)) return false
      const ms = Date.parse(p.pagoEm)
      if (!Number.isFinite(ms)) return false
      const dia = dataIsoNoFuso(ms)
      return dia >= de && dia <= ate
    })
    .reduce((soma, p) => soma + Math.max(0, (Number(p.valor) || 0) - (Number(p.devolvido) || 0)), 0)
  return Math.round(Math.min(aDevolver, noPeriodo) * 100) / 100
}

// #2275: um token só para o status do caixa, no topo e na tabela. O caixa esquecido aberto é aviso.
export const tomDoCaixa = ({ fechado = false, esquecido = false } = {}) => (fechado ? 'neutro' : esquecido ? 'aviso' : 'ok')

// #1584: a sugestão é do tipo. Trocar Entrada/Saída com "Sangria" marcada gravava uma entrada
// rotulada Sangria. A sugerida do outro tipo sai; a que a dona digitou fica.
export function categoriaAoTrocarTipo(categoria, novoTipo) {
  const doOutroTipo = novoTipo === TIPOS_MOVIMENTO.SAIDA ? CATEGORIAS_ENTRADA_SUGERIDAS : CATEGORIAS_SAIDA_SUGERIDAS
  return doOutroTipo.includes(categoria) ? '' : categoria
}

// Métodos de pagamento do CAIXA (mapa EasyStok, campo fechado, diferente do
// meio da cobrança por conversa: pix/dinheiro/credito/debito/transferencia/outro).
export const METODOS_CAIXA = ['pix', 'dinheiro', 'credito', 'debito', 'transferencia', 'outro']

export { normalizarMetodoCaixa }

const NOME_DO_METODO_CAIXA = {
  pix: 'Pix', dinheiro: 'Dinheiro', credito: 'Crédito', debito: 'Débito',
  transferencia: 'Transferência', outro: 'Outro', [METODO_IFOOD]: 'iFood',
}
export const nomeDoMetodoCaixa = (metodo) => NOME_DO_METODO_CAIXA[normalizarMetodoCaixa(metodo)] ?? 'Outro'

// Proposta ajustável para a Thati: o protótipo nasceu antes deste caixa
// existir e a cobrança por conversa (F4, `dominio/cobranca.js`) guarda um meio
// próprio (pix, cartão por link, maquininha, vale-refeição), diferente dos
// seis métodos fechados do caixa do EasyStok. Esta tabela só serve para o
// RESUMO do caixa somar os dois mundos numa mesma linha; ninguém decidiu ainda
// se a maquininha cai em crédito ou débito, nem se o vale vai para "outro".
// Ajustável aqui, sem mexer em mais nada.
const METODO_CAIXA_DA_COBRANCA = {
  pix: 'pix', 'cartao-link': 'credito', maquininha: 'credito', 'vale-refeicao': 'outro', 'dinheiro-entrega': 'dinheiro',
}
export const metodoCaixaDoMeio = (meio) => (
  METODOS_CAIXA.includes(meio) ? meio : (METODO_CAIXA_DA_COBRANCA[meio] ?? 'outro')
)

// Mesmo dia de calendário (o dia do caixa segue o relógio simulado da tela,
// nunca o relógio real da máquina). #1600: dia da loja, não do aparelho.
const mesmoDia = (a, b) => inicioDoDiaNoFuso(a) === inicioDoDiaNoFuso(b)

export const movimentosDoDia = (movimentos, agora) =>
  (movimentos ?? []).filter((m) => mesmoDia(m.criadoEm, agora))

export const caixaAberturaDoDia = (movimentos, agora) =>
  movimentosDoDia(movimentos, agora).find((m) => m.tipo === TIPOS_MOVIMENTO.ABERTURA) ?? null

export const caixaFechamentoDoDia = (movimentos, agora) =>
  movimentosDoDia(movimentos, agora).find((m) => m.tipo === TIPOS_MOVIMENTO.FECHAMENTO) ?? null

export const caixaAberto = (movimentos, agora) =>
  Boolean(caixaAberturaDoDia(movimentos, agora)) && !caixaFechamentoDoDia(movimentos, agora)

// Abrir de novo no mesmo dia não existe (um dia, uma abertura): quem quiser
// corrigir o saldo inicial lança uma entrada com a diferença.
export const podeAbrirCaixa = (movimentos, agora) => !caixaAberturaDoDia(movimentos, agora)

// Lançar (entrada/saída/venda avulsa) e fechar exigem o dia aberto e ainda não
// fechado. "Não é possível estornar movimento de dia já fechado" (mapa
// EasyStok) é a mesma trava, olhando o dia DO LANÇAMENTO, não o de hoje.
export const podeLancarNoCaixa = (movimentos, agora) => caixaAberto(movimentos, agora)

export function abrirCaixaMovimento(saldoInicial, agora, autorNome) {
  const valor = Math.max(Number(saldoInicial) || 0, 0)
  return {
    id: `mov-${agora}-abertura`,
    tipo: TIPOS_MOVIMENTO.ABERTURA,
    categoria: 'Abertura de caixa',
    valor,
    meio: null,
    descricao: '',
    criadoEm: agora,
    autorNome,
    estornadoEm: null,
    estornadoPorNome: null,
    motivoEstorno: null,
  }
}

// Entrada ou saída com categoria (aceite: "lançar entrada/saída com
// categoria"). `null` quando os dados não formam um lançamento válido (sem
// categoria, sem valor positivo): o caso do reducer decide o que fazer com o
// `null` (não muda o estado), esta função não precisa saber de estado nenhum.
export function criarMovimentoCaixa({
  tipo, categoria, valor, meio, descricao, agora, autorNome,
}) {
  if (tipo !== TIPOS_MOVIMENTO.ENTRADA && tipo !== TIPOS_MOVIMENTO.SAIDA) return null
  const valorNum = Number(valor)
  if (!Number.isFinite(valorNum) || valorNum <= 0) return null
  const categoriaLimpa = (categoria ?? '').trim()
  if (!categoriaLimpa) return null
  return {
    id: `mov-${agora}-${tipo}`,
    tipo,
    categoria: categoriaLimpa,
    valor: valorNum,
    meio: METODOS_CAIXA.includes(meio) ? meio : 'dinheiro',
    descricao: (descricao ?? '').trim(),
    criadoEm: agora,
    autorNome,
    estornadoEm: null,
    estornadoPorNome: null,
    motivoEstorno: null,
  }
}

// Estorno soft, no próprio lançamento (mapa EasyStok): `estornadoEm`,
// `estornadoPorNome`, `motivoEstorno`, nunca delete. Abertura e fechamento não
// se estornam (são o marco do dia, não dinheiro solto); dia fechado bloqueia
// (RN do mapa, texto literal "Não é possível estornar movimento de dia já
// fechado"); motivo é obrigatório, mesma trava de `dominio/cobranca.js:
// estornarCobranca`.
export function estornarMovimentoCaixa(movimento, agora, motivo, autorNome, diaFechado) {
  const motivoLimpo = (motivo ?? '').trim()
  if (!movimento || movimento.estornadoEm || !motivoLimpo) return movimento ?? null
  if (movimento.tipo === TIPOS_MOVIMENTO.ABERTURA || movimento.tipo === TIPOS_MOVIMENTO.FECHAMENTO) {
    return movimento
  }
  if (diaFechado) return movimento
  return {
    ...movimento, estornadoEm: agora, estornadoPorNome: autorNome, motivoEstorno: motivoLimpo,
  }
}

// Pagamentos de pedido do dia, líquidos de estorno (RN-36/UC-06: estorno
// devolve o valor, e o caixa precisa refletir isso). `conversas` é o estado
// de verdade (uma por cliente); cada uma contribui os pagamentos arquivados
// (`pedido.pagamentos`, cobranças substituídas) e o da cobrança ativa, se paga
// hoje. Comida não retorna (RN-36): o estorno não desfaz a venda, só o
// dinheiro, então o líquido pode ser zero mas a linha de venda continua
// existindo em `totalVendas` via `pedidosPagosNoDia`.
export function pagamentosDoDia(conversas, agora) {
  const linhas = []
  for (const conversa of conversas ?? []) {
    const pedido = conversa.pedido
    if (!pedido) continue
    for (const registro of pedido.pagamentos ?? []) {
      if (mesmoDia(registro.em, agora)) linhas.push({ valor: registro.valor, meio: registro.meio })
    }
    const cobranca = pedido.cobranca
    if (cobranca?.pagaEm && mesmoDia(cobranca.pagaEm, agora)) {
      const bruto = cobranca.valorPago ?? cobranca.valor
      const estornoHoje = cobranca.estornadaEm && mesmoDia(cobranca.estornadaEm, agora)
        ? cobranca.valorEstornado ?? 0
        : 0
      const liquido = bruto - estornoHoje
      if (liquido !== 0) linhas.push({ valor: liquido, meio: cobranca.meio ?? 'pix' })
    }
  }
  return linhas
}

// Pedidos com pagamento reconhecido hoje (bruto, sem descontar estorno): é o
// "TotalVendas" do EasyStok, a régua para comparar com o que efetivamente
// entrou (TotalPagamentosPedidos). Reusa `pagamentosDoPedido`
// (dominio/pagamento.js), mesma fonte que `dominio/resumoDoDia.js` já usa.
export function pedidosPagosNoDia(conversas, agora) {
  const vistos = new Set()
  const pedidos = []
  for (const conversa of conversas ?? []) {
    const pedido = conversa.pedido
    if (!pedido || vistos.has(pedido.numero)) continue
    const pago = pagamentosDoPedido(pedido).some((p) => mesmoDia(p.em, agora))
    if (pago) {
      vistos.add(pedido.numero)
      pedidos.push(pedido)
    }
  }
  return pedidos
}

// Vendas do dia para a lista da aba Caixa (aceite: "estorno em um toque... a
// partir do caixa e do pedido", RN-36/UC-06). O estorno em si REAPROVEITA a
// ação `marcarEstorno` que já existe (Frente Cobrança/Reclamação, RN-34 a
// RN-38): esta função só decide quais pedidos entram na lista e com que
// rótulo, a tela é quem chama a ação de verdade.
export function vendasDoDia(conversas, agora) {
  const linhas = []
  for (const conversa of conversas ?? []) {
    const pedido = conversa.pedido
    const cobranca = pedido?.cobranca
    if (!cobranca?.pagaEm || !mesmoDia(cobranca.pagaEm, agora)) continue
    linhas.push({
      conversaId: conversa.id,
      numero: pedido.numero,
      nome: conversa.nome,
      valor: cobranca.valorPago ?? cobranca.valor,
      // Cobrança sem `meio` é da massa anterior à Frente Cobrança (mesma nota
      // de `dominio/cobranca.js: nomeDoMeio`): mesmo default 'pix' das duas
      // leituras, senão o resumo por método (que já aplica esse default via
      // `pagamentosDoDia`) e esta lista discordavam entre si.
      meio: metodoCaixaDoMeio(cobranca.meio ?? 'pix'),
      estornado: Boolean(cobranca.estornadaEm),
      valorEstornado: cobranca.valorEstornado ?? 0,
    })
  }
  return linhas
}

// Resumo em tempo real (aceite: "resumo por método em tempo real"). `cardapio`
// entra só para `totalDoPedido`; nenhuma outra conta de estoque mora aqui.
export function resumoCaixa(movimentos, conversas, cardapio, agora) {
  const doDia = movimentosDoDia(movimentos, agora).filter((m) => !m.estornadoEm)
  const abertura = doDia.find((m) => m.tipo === TIPOS_MOVIMENTO.ABERTURA) ?? null
  const entradas = doDia.filter((m) => m.tipo === TIPOS_MOVIMENTO.ENTRADA)
  const saidas = doDia.filter((m) => m.tipo === TIPOS_MOVIMENTO.SAIDA)
  const saldoInicial = abertura?.valor ?? 0
  const totalEntradasExtras = entradas.reduce((soma, m) => soma + m.valor, 0)
  const totalSaidasExtras = saidas.reduce((soma, m) => soma + m.valor, 0)

  const pagamentos = pagamentosDoDia(conversas, agora)
  const totalPagamentosPedidos = pagamentos.reduce((soma, p) => soma + p.valor, 0)

  // "TotalVendas" soma o total da COMANDA (não só o que caiu líquido): pedido
  // com estorno parcial continua vendido por inteiro, só recebeu menos.
  const totalVendas = pedidosPagosNoDia(conversas, agora)
    .reduce((soma, pedido) => soma + (pedido.itens ?? []).reduce((s, linha) => {
      const item = itemPorSku(cardapio ?? [], linha.sku) // M1.4b: linha de porção tem sku composto
      return s + (item?.preco ?? 0) * linha.qtd
    }, 0), 0)

  const porMetodo = new Map()
  const soma = (chave, valor) => porMetodo.set(chave, (porMetodo.get(chave) ?? 0) + valor)
  for (const p of pagamentos) soma(metodoCaixaDoMeio(p.meio), p.valor)
  for (const m of entradas) soma(m.meio, m.valor)
  for (const m of saidas) soma(m.meio, -m.valor)

  const saldoEsperado = saldoInicial + totalEntradasExtras - totalSaidasExtras + totalPagamentosPedidos

  return {
    aberto: caixaAberto(movimentos, agora),
    abertura,
    saldoInicial,
    totalEntradasExtras,
    totalSaidasExtras,
    totalPagamentosPedidos,
    totalVendas,
    saldoEsperado,
    porMetodo: [...porMetodo.entries()]
      .filter(([, valor]) => valor !== 0)
      .map(([metodo, valor]) => ({ metodo, nome: nomeDoMetodoCaixa(metodo), valor })),
    lancamentosEntrada: entradas,
    lancamentosSaida: saidas,
    quantidadeVendas: pagamentos.length,
  }
}

// Snapshot imutável `FechamentoCaixa` (mapa EasyStok: SaldoInicial, TotalVendas,
// TotalPagamentosPedidos, TotalEntradasExtras, TotalSaidasExtras, SaldoFinal),
// carregado dentro do MARCADOR `MovimentoCaixa` tipo `fechamento` (o protótipo
// guarda tudo numa lista só de lançamentos, sem uma segunda coleção). Conferência
// (aceite): `contado` é o que ela contou na mão, `diferenca` é contado - esperado.
export function fecharCaixaMovimento(resumo, contado, agora, autorNome) {
  const contadoNum = Number(contado)
  const saldoContado = Number.isFinite(contadoNum) ? contadoNum : resumo.saldoEsperado
  return {
    id: `mov-${agora}-fechamento`,
    tipo: TIPOS_MOVIMENTO.FECHAMENTO,
    categoria: 'Fechamento do dia',
    valor: resumo.saldoEsperado,
    meio: null,
    descricao: '',
    criadoEm: agora,
    autorNome,
    estornadoEm: null,
    estornadoPorNome: null,
    motivoEstorno: null,
    fechamento: {
      saldoInicial: resumo.saldoInicial,
      totalVendas: resumo.totalVendas,
      totalPagamentosPedidos: resumo.totalPagamentosPedidos,
      totalEntradasExtras: resumo.totalEntradasExtras,
      totalSaidasExtras: resumo.totalSaidasExtras,
      saldoFinal: resumo.saldoEsperado,
      saldoContado,
      diferenca: saldoContado - resumo.saldoEsperado,
    },
  }
}

// --- Caixa do dia no modo API: gaveta separada (#1474) ----------------------
// O "saldo esperado" da API soma tudo que entrou no dia, Pix e cartão também. A dona
// confere a GAVETA, então a conta dela é só dinheiro: saldo inicial + entradas em
// dinheiro - saídas em dinheiro + pagamentos e vendas em dinheiro. Lançamento estornado
// não conta. Movimento sem método é do caixa físico (nasceu antes de o método existir);
// pagamento sem método fica fora da gaveta, porque ninguém sabe onde ele caiu.
const centavos = (v) => Math.round((Number(v) || 0) * 100)
const ehDinheiro = (meio, semMetodoEhDinheiro) => normalizarMetodoCaixa(meio) === 'dinheiro' || (meio == null && semMetodoEhDinheiro)
const sinalDoMovimento = (tipo) => (tipo === TIPOS_MOVIMENTO.ENTRADA ? 1 : tipo === TIPOS_MOVIMENTO.SAIDA ? -1 : 0)

// #1627: o que veio sem forma de pagamento fica à parte (`semForma`). A venda do pedido entregue
// pelo PWA nasce sem forma no EasyStok (#1630); somada em "Pix e cartão", a tela afirmava que
// dinheiro vivo estava fora da gaveta e a conferência do fechamento dava sobra.
// #1683: `pixECartao` soma tudo o que não é dinheiro (transferência, outro e vale também); o
// rótulo passou a dizer isso. A conta não mudou.
export const ROTULO_FORA_DA_GAVETA = 'Pix, cartão e outros (não passa pela gaveta)'
export const ROTULO_PAGO_NO_IFOOD = 'Pago no iFood (fora do caixa)'
// #3862: linha à parte, fora das contas do caixa: o bruto que o cliente pagou no iFood (o repasse vem depois, líquido de taxas).
export const linhasPagoNoIfood = (dia) => (dia?.pagoNoIfood > 0 ? [{ rotulo: ROTULO_PAGO_NO_IFOOD, valor: dia.pagoNoIfood }] : [])
export const ROTULO_FORA_DO_DINHEIRO = 'Pix, cartão e outros'
export function gavetaDoDia(dia) {
  let gaveta = centavos(dia?.saldoInicial)
  let fora = 0
  let semForma = 0
  for (const m of dia?.movimentos ?? []) {
    if (m.estornadoEm) continue
    const valor = sinalDoMovimento(m.tipo) * centavos(m.valor)
    if (ehDinheiro(m.meio, true)) gaveta += valor
    else fora += valor
  }
  for (const l of dia?.linhasExtras ?? []) {
    // #3862: o repasse do iFood não é caixa nenhum: não entra na gaveta nem em Pix e cartão.
    if (meioEhIfood(l.meio)) continue
    if (ehDinheiro(l.meio, false)) gaveta += centavos(l.valor)
    else if (l.meio == null) semForma += centavos(l.valor)
    else fora += centavos(l.valor)
  }
  return { naGaveta: gaveta / 100, pixECartao: fora / 100, semForma: semForma / 100 }
}

// #2512 (Q08, N3): o resumo em duas contas que fecham no mesmo total. "Onde está" separa a gaveta do que
// não está nela; "De onde veio" diz a origem. Numa fileira só, o Pix do pedido aparecia ao lado do saldo
// inicial (como se estivesse na gaveta) e de novo em "Fora da gaveta". `saida` marca a linha que subtrai.
// Sem abertura ninguém disse quanto havia na gaveta (#1627): nada de "gaveta" nem de "saldo inicial".
export function resumoEmDuasContas(dia, gaveta, semAbertura = false) {
  const lugar = [
    { forte: !semAbertura, rotulo: semAbertura ? 'Em dinheiro' : 'Na gaveta (dinheiro)', valor: gaveta.naGaveta },
    { rotulo: semAbertura ? ROTULO_FORA_DO_DINHEIRO : ROTULO_FORA_DA_GAVETA, valor: gaveta.pixECartao },
    gaveta.semForma !== 0 && { rotulo: 'Sem forma de pagamento', valor: gaveta.semForma },
  ].filter(Boolean)
  const origem = [
    !semAbertura && { rotulo: 'Saldo inicial', valor: dia.saldoInicial },
    dia.totalVendas !== 0 && { rotulo: 'Vendas', valor: dia.totalVendas },
    { rotulo: 'Pagamentos de pedidos', valor: dia.totalPagamentosPedidos },
    { rotulo: 'Outras entradas', valor: dia.totalEntradasExtras },
    { rotulo: 'Outras saídas', valor: dia.totalSaidasExtras, saida: true },
  ].filter(Boolean)
  return { lugar, origem, pagoNoIfood: linhasPagoNoIfood(dia) }
}

// #2512 (Q04): no caixa aberto há dias, "21:39" sozinho não diz de que dia é o lançamento. A data entra
// quando o dia do lançamento (no fuso da loja) não é o dia do caixa.
export function quandoNoCaixa(iso, dataDoCaixa) {
  const ms = Date.parse(iso)
  if (!Number.isFinite(ms)) return ''
  const hora = horaCurta(iso)
  const dia = dataIsoNoFuso(ms)
  return dia === dataDoCaixa ? hora : `${dia.slice(8, 10)}/${dia.slice(5, 7)} ${hora}`
}

// #2535 (Q05): o fechamento de uma sessão de vários dias grava em `observacoes`, depois da nota do operador,
// o aviso de lançamentos que ficaram fora dele. Antes da #2256 a frase era "Atencao: ha lancamentos entre ...
// NAO foram incluidos ..."; hoje é "Atenção: há lançamentos entre ... não entraram ...". As duas trazem o
// período no mesmo formato, e é só ele que a tela precisa para dizer o que houve e para onde ir.
const AVISO_FORA_DO_FECHAMENTO = /^\s*Aten[cç][aã]o: h[aá] lan[cç]amentos entre (\d{2})\/(\d{2})\/\d{4} e (\d{2})\/(\d{2})\/\d{4}.*$/imu

export function observacaoDoFechamento(texto) {
  const bruto = String(texto ?? '')
  const achado = bruto.match(AVISO_FORA_DO_FECHAMENTO)
  if (!achado) return { nota: bruto.trim(), foraDoFechamento: null }
  const [linha, diaDe, mesDe, diaAte, mesAte] = achado
  return { nota: bruto.replace(linha, '').trim(), foraDoFechamento: { de: `${diaDe}/${mesDe}`, ate: `${diaAte}/${mesAte}` } }
}

export const avisoForaDoFechamento = ({ de, ate }) => `Os lançamentos de ${de} a ${ate} ficaram fora deste fechamento.`

// --- Fluxo de caixa de vários dias (#1624) ----------------------------------
// Uma linha por dia, com as palavras da dona: entrou (vendas, pagamentos de pedido e outras
// entradas), saiu (saídas) e o saldo do dia. O saldo inicial fica de fora: é dinheiro que já
// estava na gaveta, não entrou no dia. `sem-abertura` é dia com dinheiro e sem "abrir o caixa":
// o PWA não abre caixa, e Pix de pedido entra de qualquer jeito.
//
// #1627: suprimento (reforço de troco) e sangria (retirada para o cofre) só trocam o dinheiro de
// lugar: ficam fora de entrou e de saiu, senão um dia de 300 em vendas com 100 de suprimento e 350
// de sangria mostrava "saldo do dia 50". Vale para a categoria sugerida pela tela; categoria que a
// dona escreveu de outro jeito continua contando.
// `depoisDoFechamento`: o dia fechado vem da API com os números do fechamento (#1630); o Pix que
// entra depois de fechar chega à parte em `posFechamento` e vai na linha, sem mudar o dia.
const TROCAS_DE_GAVETA = new Set(['suprimento', 'sangria'])
export const ehTrocaDeGaveta = (movimento) => TROCAS_DE_GAVETA.has(String(movimento.categoria ?? '').trim().toLocaleLowerCase('pt-BR'))
const trocasDoDia = (dia, tipo) => (dia?.movimentos ?? [])
  .filter((m) => m.tipo === tipo && !m.estornadoEm && ehTrocaDeGaveta(m))
  .reduce((soma, m) => soma + centavos(m.valor), 0)

export function linhaDoFluxo(dia) {
  const entrou = centavos(dia?.totalVendas) + centavos(dia?.totalPagamentosPedidos) + centavos(dia?.totalEntradasExtras) - trocasDoDia(dia, TIPOS_MOVIMENTO.ENTRADA)
  const saiu = centavos(dia?.totalSaidasExtras) - trocasDoDia(dia, TIPOS_MOVIMENTO.SAIDA)
  // A API manda `aberto` também no dia que já fechou: fechado vem primeiro.
  const situacao = dia?.fechado ? 'fechado' : dia?.aberto ? 'aberto' : entrou !== 0 || saiu !== 0 ? 'sem-abertura' : 'sem-movimento'
  const depois = dia?.fechado ? centavos(dia?.posFechamento) : 0
  return { data: dia?.data ?? null, entrou: entrou / 100, saiu: saiu / 100, saldo: (entrou - saiu) / 100, situacao, depoisDoFechamento: depois / 100 }
}

// #3389 (6): a regra de antes (tudo menos "sem movimento"), tirando só o dia aberto com entrou e saiu em zero.
// O fechado conta mesmo zerado; a `situacao` segue alimentando a pílula.
const abertoZerado = (linha) => linha.situacao === 'aberto' && linha.entrou === 0 && linha.saiu === 0
export const diasComMovimento = (linhas) => linhas.filter((linha) => linha.situacao !== 'sem-movimento' && !abertoZerado(linha)).length

// As linhas da tabela: hoje primeiro, depois os dias anteriores. Caixa esquecido aberto (#596): a
// linha de hoje soma a sessão desde a abertura, então os dias que já estão dentro dela saem da
// tabela (somariam duas vezes) e a linha diz desde quando (`desde`).
export function linhasDoFluxo(hoje, anteriores) {
  const desde = hoje?.esquecidoAberto ? hoje.abertoDesde ?? null : null
  return [
    { ...linhaDoFluxo(hoje), desde },
    ...(anteriores ?? []).filter((d) => !desde || d.data < desde).map((d) => ({ ...linhaDoFluxo(d), desde: null })),
  ]
}

export function totaisDoFluxo(linhas) {
  const soma = (campo) => (linhas ?? []).reduce((total, l) => total + centavos(l[campo]), 0) / 100
  return { entrou: soma('entrou'), saiu: soma('saiu'), saldo: soma('saldo') }
}

// O dia tem dinheiro para mostrar mesmo sem abertura? A rota do dia devolve o lançamento estornado marcado
// (A3, #1769): dia cujo único lançamento foi estornado não tem movimento.
export const temMovimentoNoDia = (dia) =>
  (dia?.movimentos ?? []).some((m) => !m.estornadoEm && m.tipo !== TIPOS_MOVIMENTO.ABERTURA && m.tipo !== TIPOS_MOVIMENTO.FECHAMENTO)
  || (dia?.linhasExtras ?? []).length > 0
  || [dia?.totalVendas, dia?.totalPagamentosPedidos, dia?.totalEntradasExtras, dia?.totalSaidasExtras].some((v) => centavos(v) !== 0)

// Lançamentos do dia numa lista só, na ordem da hora (movimentos e pagamentos vinham em
// dois blocos e a sangria das 20:30 aparecia entre 20:18 e 20:28). DateTime sem fuso vem
// da API em UTC: o Z completa antes de comparar. #2078 (B15): o mais recente primeiro; num dia de
// 18 lançamentos o último ficava em 18º, abaixo da dobra.
export const instanteDe = (valor) => Date.parse(/[zZ]|[+-]\d{2}:\d{2}$/.test(valor ?? '') ? valor : `${valor}Z`)

export function lancamentosEmOrdem(dia) {
  const movimentos = (dia?.movimentos ?? [])
    .filter((m) => m.tipo !== TIPOS_MOVIMENTO.FECHAMENTO)
    .map((m) => ({ ...m, origemLinha: 'movimento' }))
  const extras = (dia?.linhasExtras ?? []).map((l) => ({ ...l, origemLinha: 'extra' }))
  return [...movimentos, ...extras].sort((a, b) => instanteDe(b.em) - instanteDe(a.em))
}

// Conferência da gaveta (#1474): o campo "contei" nasce vazio (`null`), porque nascer com o
// esperado mostrava "bate certo" sem ninguém contar. Diferença dita do jeito que ela fala:
// faltam, sobram ou bate certo. Até 5 reais de diferença é aviso; acima, perigo.
// #2078 (E5): a gravidade também vai em palavra; "Faltam R$ 3" e "Faltam R$ 300" só mudavam a cor.
export function conferenciaDaGaveta(centavosContados, esperado, avisoDeGrande = 'Diferença grande: conte de novo antes de fechar.') {
  if (centavosContados == null) return { pronta: false, texto: null, tom: 'neutro', diferenca: null, gravidade: null }
  const diferenca = (centavosContados - centavos(esperado)) / 100
  if (diferenca === 0) return { pronta: true, texto: 'Bate certo', tom: 'ok', diferenca, gravidade: null }
  const texto = `${diferenca < 0 ? 'Faltam' : 'Sobram'} ${moeda(Math.abs(diferenca))}`
  const pequena = Math.abs(diferenca) <= 5
  return {
    pronta: true, texto, tom: pequena ? 'aviso' : 'perigo', diferenca,
    gravidade: pequena ? 'Diferença pequena.' : avisoDeGrande,
  }
}

// #2113 (D1 da #2084): no caixa esquecido, a API diz o esperado do dia da abertura (o que o fechamento
// retrata, ADR-0034) e o dinheiro de hoje que já está na gaveta e fica no caixa de hoje. Sem os campos
// (API anterior à #2084), nulo, e a conferência é a de sempre.
// #4133: o dinheiro dos dias do meio não entra em nenhum dos dois, mas está na gaveta: `noMeio` diz quanto é. Ela conta a
// gaveta inteira, e a conferência compara com a gaveta inteira (`gavetaDoDia`), a mesma conta da observação do fechamento.
export const ROTULO_ENTROU_DEPOIS = 'Entrou depois, fica no caixa de hoje'
export const ROTULO_DIAS_DO_MEIO = 'Movimento dos dias do meio, fora dos dois caixas'
export const ROTULO_CONTADO_DO_ESQUECIDO = 'Quanto você contou na gaveta (todo o dinheiro)'
export function esperadoDoEsquecido(dia) {
  if (!dia?.esquecidoAberto || dia.dinheiroEsperadoNoFechamento == null) return null
  const esperado = dia.dinheiroEsperadoNoFechamento, entrouDepois = dia.dinheiroEntrouDepois ?? 0
  return { esperado, entrouDepois, noMeio: (centavos(gavetaDoDia(dia).naGaveta) - centavos(esperado) - centavos(entrouDepois)) / 100 }
}

// #4133: caixa fechado não reabre. Com diferença grande (a mesma régua do aviso), quem fecha vê os dois números e responde
// antes de gravar. O esperado sai da própria diferença.
export function perguntaAntesDeFechar(centavosContados, conferencia) {
  if (conferencia.tom !== 'perigo') return null
  const contado = moeda(centavosContados / 100)
  const esperado = moeda((centavosContados - centavos(conferencia.diferenca)) / 100)
  return {
    titulo: `Fechar com ${conferencia.diferenca > 0 ? 'sobra' : 'falta'} de ${moeda(Math.abs(conferencia.diferenca))}?`,
    texto: `Você contou ${contado} e o esperado na gaveta é ${esperado}. Depois de fechado, este caixa não reabre.`,
  }
}

// #2113 (#2098): a linha do pagamento de pedido diz qual pedido, com o número que a cozinha fala.
export function tituloDaLinhaExtra(linha) {
  if (linha.tipo === 'estorno') return linha.descricao || 'Estorno de venda' // #3766: o servidor diz "Venda cancelada" quando foi cancelamento
  if (linha.origem !== 'Pedido') return 'Venda'
  const numero = numeroDoDiaNaTela(linha.pedidoNumeroDoDia)
  return numero ? `Pagamento do pedido nº ${numero}` : 'Pagamento de pedido'
}
