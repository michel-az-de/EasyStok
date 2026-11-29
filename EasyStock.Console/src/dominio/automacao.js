// Mensagens automáticas. Regra é DADO, não código: acrescentar uma regra é
// acrescentar uma entrada, e nenhum componente precisa mudar.
//
// Cada regra declara quando dispara, o que manda e se está ligada. O disparo
// é sempre visível na conversa, marcado como automático, porque a dona
// precisa saber o que a casa falou em nome dela.
import { faixaParaCliente, preencherFaixa } from './entrega'
import { rotaDoCardapioLink } from './cardapioLink'
import { descreverProximaAbertura, proximaAbertura } from './funcionamento'
import { nomeDoMeio } from './cobranca'
import { FUSO, moeda } from './formato'
import { itensDetalhados } from './pedido'

export const GATILHOS = {
  PRIMEIRO_CONTATO: 'primeiro-contato',
  FORA_DO_HORARIO: 'fora-do-horario',
  LOJA_FECHADA: 'loja-fechada',
  PEDIDO_GERADO: 'pedido-gerado',
  PAGAMENTO_CONFIRMADO: 'pagamento-confirmado',
  SEM_RESPOSTA: 'sem-resposta',
  POS_ENTREGA: 'pos-entrega',
  // Rodada 5, "Encerrar" v2 (decisão 46, pedido do dono 24/09): mensagem de
  // despedida oferecida na confirmação de encerrar. Nome fixo: a frente que
  // lê a biblioteca de respostas depois desta busca por este gatilho.
  ENCERRAMENTO: 'encerramento',
  // #1610: lembrete do link de pagamento perto de vencer. Só existe no modo API
  // (quem dispara é o job de cobranças do EasyStok); a demonstração não tem.
  COBRANCA_VENCENDO: 'cobranca-vencendo',
  // Saudação solta (enum SaudacaoSolta do EasyStok): só um oi ou bom dia em conversa parada.
  SAUDACAO_SOLTA: 'saudacao-solta',
}

export const REGRAS_PADRAO = [
  {
    id: 'boas-vindas',
    nome: 'Primeira resposta',
    gatilho: GATILHOS.PRIMEIRO_CONTATO,
    descricao: 'Primeira mensagem de quem nunca falou com a casa, com a loja aberta.',
    ativa: true,
    // US-001 (regra de negócio) e UC-01 passo 2: o cardápio vai como link de
    // verdade, o mesmo que o botão "Enviar cardápio" do composer monta
    // (dominio/cardapioLink.js, linkDoCardapio). Antes só prometia em texto,
    // sem anexar nada (achado P0.1, banca10/simulacao).
    texto: 'Oi! Aqui é a Casa da Baba, massa artesanal com entrega agendada. '
      + 'O cardápio de hoje está aqui: {linkCardapio} '
      + 'Escolha com calma e a Casa anota.',
  },
  // Fora do horário e Loja fechada (pedido do dono, 24/09/2026): dois
  // gatilhos próprios de novo (o corte #16 da rodada 5 tinha fundido "Fora
  // do horário" em "Primeira resposta", ver auditoria/decisoes/23 e 24).
  // `dominio/simulacoes.js` decide qual das duas dispara, combinando
  // `dominio/funcionamento.js` (horário configurado) com o estado manual da
  // loja; as duas seguram o cliente sem vender e sem prometer entrega.
  {
    id: 'fora-do-horario',
    nome: 'Fora do horário',
    gatilho: GATILHOS.FORA_DO_HORARIO,
    descricao: 'Cliente escreve com a loja aberta no controle, mas fora do horário configurado.',
    ativa: true,
    texto: 'Oi! A Casa fechou por hoje e volta {abre}. '
      + 'Pode deixar seu pedido aqui, e a Casa confirma na abertura.',
  },
  {
    id: 'loja-fechada',
    nome: 'Loja fechada',
    gatilho: GATILHOS.LOJA_FECHADA,
    descricao: 'A dona fechou a loja na mão, no controle do topo, mesmo dentro do horário.',
    ativa: true,
    texto: 'Oi! A Casa está fechada agora. '
      + 'Pode deixar seu pedido aqui, e a Casa avisa quando abrir.',
  },
  // A regra "Link de pagamento" saiu daqui. Texto de regra é texto fixo, e o
  // Pix só existe depois da emissão: a regra prometia "segue o link" sem link
  // nenhum. Gerar o pedido emite a cobrança e manda o texto de cobranca.js, com
  // valor, prazo, link e copia e cola de verdade.
  {
    id: 'recibo',
    nome: 'Confirmação de pagamento',
    gatilho: GATILHOS.PAGAMENTO_CONFIRMADO,
    descricao: 'Confirma o recebimento e avisa a janela de entrega.',
    ativa: true,
    // #2734 (T8): o mesmo texto que o EasyStok usa enquanto a dona não grava o dela
    // (RegraAutomatica.TextoPadraoPagamentoConfirmado). Copiar, não reescrever.
    texto: 'Oi, {nome}! Pagamento recebido do pedido {pedido}: {itens}, total {total}, {forma_pagamento} em {data}. Pronto para {faixa}.',
  },
  {
    id: 'agradecimento',
    nome: 'Agradecimento e avaliação',
    gatilho: GATILHOS.POS_ENTREGA,
    descricao: 'Depois que o pedido é marcado como entregue.',
    ativa: true,
    texto: 'A Casa agradece o pedido. Se puder, conte o que achou. Boa massa!',
  },
  {
    id: 'encerramento',
    nome: 'Encerramento do atendimento',
    gatilho: GATILHOS.ENCERRAMENTO,
    descricao: 'Oferecida na confirmação de Concluir conversa, só sai quando a dona marca "mandar mensagem".',
    ativa: true,
    texto: 'Por hoje é só, {nome}. Precisando, é só chamar por aqui. Boa massa!',
  },
]

export const regraDoGatilho = (regras, gatilho) =>
  regras.find((r) => r.gatilho === gatilho && r.ativa) ?? null

// #3461: o texto de antes do recibo. Sem dado do pedido o servidor cai nele; a demonstração faz o mesmo.
const TEXTO_SEM_RECIBO = 'Oi, {nome}! Pagamento recebido. Seu pedido está confirmado para {faixa}.'

// Espelha RegraAutomatica.Renderizar: com chave do recibo e recibo incompleto (ou sem {pedido}) cai no texto sem recibo,
// seja o padrão ou o da loja; só o padrão sem a forma de pagamento usa o texto sem a forma.
const TEXTO_SEM_FORMA = 'Oi, {nome}! Pagamento recebido do pedido {pedido}: {itens}, total {total} em {data}. Pronto para {faixa}.'
const falta = (contexto, chave) => String(contexto[chave] ?? '').trim() === ''

export function textoDaRegra(regra, contexto = {}) {
  if (!regra) return null
  const incompleto = regra.gatilho === GATILHOS.PAGAMENTO_CONFIRMADO
    && VARIAVEIS_DO_RECIBO.some(({ chave }) => regra.texto.includes(`{${chave}}`))
    && [...VARIAVEIS_DO_RECIBO.map((v) => v.chave), 'pedido'].some((chave) => falta(contexto, chave))
  const padrao = regra.texto === REGRAS_PADRAO.find((r) => r.id === regra.id)?.texto
  const soFaltaAForma = padrao && ['itens', 'total', 'data', 'pedido'].every((chave) => !falta(contexto, chave))
  const base = !incompleto ? regra.texto : soFaltaAForma ? TEXTO_SEM_FORMA : TEXTO_SEM_RECIBO
  const texto = contexto.faixa != null ? preencherFaixa(base, contexto.faixa) : base
  return texto.replace(/\{(\w+)\}/g, (todo, chave) => contexto[chave] ?? todo)
}

export const contarAtivas = (regras) => regras.filter((r) => r.ativa).length

// As cinco variáveis que o texto aceita. Quem escreve precisa ver a lista.
export const VARIAVEIS = [
  { chave: 'nome', descricao: 'primeiro nome de quem está na conversa' },
  { chave: 'faixa', descricao: 'janela de entrega do pedido' },
  { chave: 'pedido', descricao: 'número do pedido em andamento, o mesmo que o cliente lê' },
  { chave: 'abre', descricao: 'quando a loja abre de novo (só na regra Fora do horário)' },
  { chave: 'linkCardapio', descricao: 'link do cardápio (só na regra Primeira resposta)' },
]

// Contexto da prévia: no que {nome}, {faixa} e {pedido} viram na conversa
// escolhida. Conversa sem pedido ou sem janela cai em padrão seguro.
//
// `agora`, quando chega, aplica o respiro (RN-06, RN-22, US-028) antes de
// {faixa} virar texto: ponto único, `faixaParaCliente` em dominio/entrega.js.
export function contextoDePrevia(conversa, faixa, agora) {
  return {
    nome: conversa?.nome?.split(' ')[0] ?? 'cliente',
    faixa: (agora != null && faixa ? faixaParaCliente(faixa, agora) : faixa) ?? 'o horário combinado',
    pedido: conversa?.pedido?.numero ?? 'seu pedido',
    // Prévia não tem `origem` de verdade (window é infra, este arquivo é
    // domínio puro): mostra a rota, que já é o bastante para ela conferir o
    // texto antes de salvar. O link que sai de verdade usa `linkDoCardapio`
    // com a origem real (dominio/simulacoes.js, respostaParaMensagemDeCliente).
    linkCardapio: rotaDoCardapioLink(conversa?.id ?? 'preview'),
  }
}

// #3010: exemplo verossímil para a prévia de quem lê o modelo sem uma conversa à frente: as cinco variáveis
// preenchidas, o horário de abertura vindo do funcionamento da loja e o link na origem da tela.
export function exemploDaPrevia({ agora, funcionamento, origem = '' } = {}) {
  return {
    nome: 'Maria',
    faixa: 'amanhã às 14:00',
    pedido: '12',
    // Sem próxima abertura a frase de aviso do funcionamento não cabe dentro do texto do cliente: usa o horário-exemplo.
    abre: agora && proximaAbertura(agora, funcionamento) ? descreverProximaAbertura(agora, funcionamento) : 'amanhã às 11:00',
    linkCardapio: origem + rotaDoCardapioLink('exemplo'),
    ...EXEMPLOS_DO_RECIBO,
  }
}

// ---------------------------------------------------------------------------
// Modo API (#1441): as automáticas do EasyStok (S42, `GatilhoAutomacao`)
// casadas com as regras desta tela pelo gatilho. A descrição diz quando o
// EasyStok dispara de verdade (AutomacoesAtendimentoHandlers), não o roteiro
// da demonstração. Na primeira mensagem sai uma só: loja fechada na mão vence
// fora do horário, que vence a primeira resposta.
// ---------------------------------------------------------------------------
export const GATILHOS_DA_API = {
  PrimeiroContato: {
    id: 'boas-vindas', gatilho: GATILHOS.PRIMEIRO_CONTATO, nome: 'Primeira resposta',
    descricao: 'Primeira mensagem de uma conversa nova, com a loja aberta no horário.',
  },
  SaudacaoSolta: {
    id: 'saudacao-solta', gatilho: GATILHOS.SAUDACAO_SOLTA, nome: 'Saudação solta',
    descricao: 'Quando o cliente manda só um oi ou bom dia em conversa parada. O Assistente não gasta IA.',
  },
  ForaDoHorario: {
    id: 'fora-do-horario', gatilho: GATILHOS.FORA_DO_HORARIO, nome: 'Fora do horário',
    descricao: 'Primeira mensagem de uma conversa nova, fora do horário do expediente.',
  },
  LojaFechada: {
    id: 'loja-fechada', gatilho: GATILHOS.LOJA_FECHADA, nome: 'Loja fechada',
    descricao: 'Primeira mensagem de uma conversa nova, com a loja fechada na mão.',
  },
  PagamentoConfirmado: {
    id: 'recibo', gatilho: GATILHOS.PAGAMENTO_CONFIRMADO, nome: 'Pagamento confirmado',
    descricao: 'Quando o pagamento do pedido é confirmado.',
  },
  PosEntrega: {
    id: 'agradecimento', gatilho: GATILHOS.POS_ENTREGA, nome: 'Depois da entrega',
    descricao: 'Quando o pedido é marcado como entregue.',
  },
  Encerramento: {
    id: 'encerramento', gatilho: GATILHOS.ENCERRAMENTO, nome: 'Encerramento',
    descricao: 'Quando o atendimento é encerrado pelo console.',
  },
  // #1610: nasce ligada no EasyStok, com texto padrão. Uma vez por link.
  CobrancaVencendo: {
    id: 'cobranca-vencendo', gatilho: GATILHOS.COBRANCA_VENCENDO, nome: 'Link de pagamento vencendo',
    descricao: 'Uma vez por link, 10 minutos antes de vencer, se o pedido ainda não foi pago. Só avisa: não reemite nem cancela.',
  },
}

// Automáticas de entrada (#1474): a primeira mensagem de conversa nova já leva a saudação ou a
// mensagem do expediente da tela Horários e mensagens, ligada ou não a regra. Dizer "não sai
// nada" quando ela está sem texto era mentira; com ela ligada, o cliente recebe duas.
const GATILHOS_DE_ENTRADA = new Set([GATILHOS.PRIMEIRO_CONTATO, GATILHOS.FORA_DO_HORARIO, GATILHOS.LOJA_FECHADA])
export const ehAutomaticaDeEntrada = (regra) => GATILHOS_DE_ENTRADA.has(regra?.gatilho)

// O que a primeira mensagem leva em cada gatilho: no primeiro contato, a saudação; fora do
// horário e com a loja fechada, a mensagem do expediente (seção "Quando a loja não atende").
const MENSAGEM_DE_ENTRADA = {
  [GATILHOS.PRIMEIRO_CONTATO]: 'a saudação de Horários e mensagens',
  [GATILHOS.FORA_DO_HORARIO]: 'a mensagem de Horários e mensagens › Fora do horário',
  [GATILHOS.LOJA_FECHADA]: 'a mensagem de Horários e mensagens › Loja fechada',
}

// #1474: no pagamento e na entrega o EasyStok já avisa o cliente pelo status do pedido
// ("Pagamento recebido…", "pedido entregue"); a automática sai além desse aviso.
const AVISO_DO_PEDIDO = {
  [GATILHOS.PAGAMENTO_CONFIRMADO]: 'o aviso de pagamento confirmado do pedido',
  [GATILHOS.POS_ENTREGA]: 'o aviso de pedido entregue',
}

export function avisoDaAutomaticaDeEntrada(regra) {
  const doPedido = AVISO_DO_PEDIDO[regra?.gatilho]
  if (doPedido) {
    // #2007 (11d): a de pagamento sai no lugar do aviso do pedido (uma mensagem só); a pós-entrega sai além dele.
    if (regra.ativa && regra.texto && regra.gatilho === GATILHOS.PAGAMENTO_CONFIRMADO) return `Ligada: este texto substitui ${doPedido}.`
    if (regra.ativa && regra.texto) return `Ligada: o cliente recebe duas mensagens, ${doPedido} e este texto.`
    return `Mesmo desligada, o cliente já recebe ${doPedido}.`
  }
  if (!ehAutomaticaDeEntrada(regra)) return null
  const entrada = MENSAGEM_DE_ENTRADA[regra.gatilho]
  if (regra.ativa && regra.texto) return `Ligada: o cliente recebe duas mensagens, ${entrada} e este texto.`
  if (regra.ativa) return `Sem texto: a primeira mensagem leva só ${entrada}.`
  return `Mesmo desligada, a primeira mensagem já leva ${entrada}.`
}

// O EasyStok só preenche estas três (ModeloTextoAtendimento); qualquer outra
// chave entre chaves sai para o cliente do jeito que está escrita.
export const VARIAVEIS_DA_API = [
  { chave: 'nome', descricao: 'primeiro nome do cliente' },
  { chave: 'pedido', descricao: 'número do pedido em andamento, o mesmo que o cliente lê' },
  { chave: 'faixa', descricao: 'dia e hora agendados da entrega' },
]

// #3461: só no gatilho de pagamento confirmado o EasyStok preenche também as chaves do recibo
// (RegraAutomatica / ModeloTextoAtendimento); nos outros gatilhos elas saem escritas.
export const VARIAVEIS_DO_RECIBO = [
  { chave: 'itens', descricao: 'itens do pedido pago' },
  { chave: 'total', descricao: 'valor total pago' },
  { chave: 'forma_pagamento', descricao: 'como o cliente pagou' },
  { chave: 'data', descricao: 'dia do pagamento' },
]
export const EXEMPLOS_DO_RECIBO = { itens: '2x Pizza', total: 'R$ 80,00', forma_pagamento: 'Pix', data: '29/11 às 09:30' }

// #3461: o recibo do pedido simulado (demonstração): itens, total, forma e data. Pedido sem itens ou sem
// cobrança não tem recibo: devolve {} e o texto cai no antigo.
export function reciboDoPedido(pedido, cardapio, agora) {
  const cobranca = pedido?.cobranca
  if (!pedido?.itens?.length || cobranca?.valor == null) return {}
  return {
    itens: itensDetalhados(pedido, cardapio).map((l) => `${l.qtd}x ${l.produto?.nome ?? l.sku}`).join(', '),
    total: moeda(cobranca.valor),
    forma_pagamento: nomeDoMeio(cobranca.metodoRecebido ?? cobranca.meio),
    data: `${new Date(agora).toLocaleDateString('pt-BR', { timeZone: FUSO, day: '2-digit', month: '2-digit' })} às ${new Date(agora).toLocaleTimeString('pt-BR', { timeZone: FUSO, hour: '2-digit', minute: '2-digit' })}`,
  }
}
export const variaveisDaApi = (gatilho) =>
  gatilho === GATILHOS.PAGAMENTO_CONFIRMADO ? [...VARIAVEIS_DA_API, ...VARIAVEIS_DO_RECIBO] : VARIAVEIS_DA_API

// #2734 (T2): o EasyStok só troca {nome}, {pedido} e {faixa}, em minúsculas e sem espaço
// (ModeloTextoAtendimento.cs, regex `\{([a-z]+)\}`). {Nome}, {nome_cliente}, { nome } e {endereço} saem
// escritos assim para o cliente. A busca é larga de propósito: acha tudo o que parece variável.
const MARCADOR_LIVRE = /\{(\s*[\p{L}\p{N}_]+\s*)\}/gu
const semAcentoNemCaixa = (texto) => String(texto).normalize('NFD').replace(/\p{M}/gu, '').toLowerCase()

// A variável que o EasyStok preenche e que a grafia escrita quis dizer ({Nome} e {nome_cliente} querem {nome}), ou null.
export function sugestaoDeVariavel(chave, gatilho) {
  const chaves = variaveisDaApi(gatilho).map((v) => v.chave)
  const limpa = semAcentoNemCaixa(String(chave).trim())
  return chaves.includes(limpa) ? limpa : limpa.split('_').find((parte) => chaves.includes(parte)) ?? null
}

export function variaveisForaDaApi(texto, gatilho) {
  const conhecidas = new Set(variaveisDaApi(gatilho).map((v) => v.chave))
  const chaves = [...String(texto ?? '').matchAll(MARCADOR_LIVRE)].map((m) => m[1])
  return [...new Set(chaves.filter((c) => !conhecidas.has(c)))]
}

// #2476 (U8): a automática sai sozinha, sem ninguém revisar. Com variável que o EasyStok não preenche, o cliente
// leria "{linkCardapio}"; por isso ela não liga nem salva assim. Devolve o motivo, ou null quando pode. Quem não
// edita (Operador) não recebe a ordem de trocar o texto, só o porquê.
export function bloqueioDaAutomatica(texto, editavel = true, gatilho) {
  const fora = variaveisForaDaApi(texto, gatilho)
  const soltas = fora.map((v) => `{${v}}`).join(', ')
  if (!soltas) return null
  if (!editavel) return `Tem ${soltas}, que o EasyStok não preenche: assim ela não liga.`
  const trocas = fora.map((v) => [v, sugestaoDeVariavel(v, gatilho)])
  if (trocas.every(([, certa]) => certa)) {
    const chaves = variaveisDaApi(gatilho).map((v) => `{${v.chave}}`)
    const preenche = `${chaves.slice(0, -1).join(', ')} e ${chaves.at(-1)}`
    return `Escreva ${trocas.map(([v, certa]) => `{${certa}} no lugar de {${v}}`).join(', ')}: o EasyStok só preenche ${preenche}.`
  }
  return `Troque ou apague ${soltas}: o EasyStok não preenche e o cliente leria assim.`
}

// #2734 (T7): a prévia do modo API faz a mesma troca do servidor. Variável conhecida com valor vira o valor;
// o resto (desconhecida, ou conhecida sem valor, que no servidor nem sai) fica escrito e marcado como erro.
// `conhecidas` é o catálogo da tela (`VARIAVEIS` na demonstração, que preenche as cinco).
// Devolve pedaços `{ texto, tipo }`, tipo `texto`, `valor` ou `erro`, para a tela marcar o que o cliente não leria bem.
export function previaDoServidor(texto, valores = {}, conhecidas = VARIAVEIS_DA_API) {
  const partes = []
  let cursor = 0
  const origem = String(texto ?? '')
  for (const m of origem.matchAll(MARCADOR_LIVRE)) {
    if (m.index > cursor) partes.push({ texto: origem.slice(cursor, m.index), tipo: 'texto' })
    const chave = m[1]
    const valor = conhecidas.some((v) => v.chave === chave) ? String(valores[chave] ?? '').trim() : ''
    partes.push(valor ? { texto: valor, tipo: 'valor' } : { texto: m[0], tipo: 'erro' })
    cursor = m.index + m[0].length
  }
  if (cursor < origem.length) partes.push({ texto: origem.slice(cursor), tipo: 'texto' })
  return partes
}

// #2734 (T5): o EasyStok não manda a automática quando falta valor (DispararAutomacaoUseCase: VariavelSemValor),
// mesmo ligada. O que falta depende do gatilho: a primeira mensagem nasce antes de existir pedido.
const GATILHOS_SEM_PEDIDO = new Set([GATILHOS.PRIMEIRO_CONTATO, GATILHOS.FORA_DO_HORARIO, GATILHOS.LOJA_FECHADA])
const GATILHOS_DE_PEDIDO = new Set([GATILHOS.PAGAMENTO_CONFIRMADO, GATILHOS.POS_ENTREGA, GATILHOS.COBRANCA_VENCENDO])

export function avisoDeValorFaltando(gatilho, texto) {
  const usadas = new Set([...String(texto ?? '').matchAll(/\{([a-z]+)\}/g)].map((m) => m[1]))
  const frases = []
  if (usadas.has('nome')) frases.push('Com {nome} esta mensagem não sai se o contato não tiver nome, mesmo ligada.')
  const semPedido = GATILHOS_SEM_PEDIDO.has(gatilho)
  const faltaPedido = ['pedido', 'faixa'].filter((c) => usadas.has(c) && (semPedido || !GATILHOS_DE_PEDIDO.has(gatilho)))
  if (faltaPedido.length > 0) {
    const lista = faltaPedido.map((c) => `{${c}}`).join(' e ')
    frases.push(semPedido
      ? `Com ${lista} esta mensagem não sai: a primeira mensagem de uma conversa nova ainda não tem pedido.`
      : `Com ${lista} esta mensagem não sai se a conversa não tiver pedido em andamento.`)
  }
  if (GATILHOS_DE_PEDIDO.has(gatilho) && usadas.has('faixa')) {
    frases.push('Com {faixa} esta mensagem não sai se o pedido não tiver horário agendado, mesmo ligada.')
  }
  return frases.length === 0 ? null : frases.join(' ')
}

// O que a casa mandou sozinha nesta conversa, do mais novo ao mais antigo:
// agente (IA) e mensagens do sistema (automáticas, avisos de pedido).
export const enviosAutomaticos = (mensagens) => (mensagens ?? [])
  .filter((m) => m.dir === 'out' && m.automatica)
  .sort((a, b) => new Date(b.em) - new Date(a.em))

// #2783: tudo que o editor da mensagem automática mostra sobre o texto digitado, igual em Respostas e em Automações.
// `valores` são os de exemplo da prévia; `contexto` (só demonstração) é o da conversa escolhida, que preenche as
// cinco variáveis como a conversa de verdade. Devolve as variáveis aceitas, o que impede salvar (`bloqueio`), os
// avisos e a prévia em partes (`tipo: 'erro'` é a chave que o servidor deixaria escrita).
export function analisarAutomatica({ regra, texto, fonteApi, editavel, valores, contexto = null }) {
  const variaveis = fonteApi ? variaveisDaApi(regra.gatilho) : VARIAVEIS
  return {
    variaveis,
    bloqueio: fonteApi ? bloqueioDaAutomatica(texto, editavel, regra.gatilho) : null,
    semValor: fonteApi ? avisoDeValorFaltando(regra.gatilho, texto) : null,
    avisoEntrada: fonteApi ? avisoDaAutomaticaDeEntrada(regra) : null,
    partes: !fonteApi && contexto
      ? [{ texto: textoDaRegra({ ...regra, texto }, regra.gatilho === GATILHOS.PAGAMENTO_CONFIRMADO ? { ...EXEMPLOS_DO_RECIBO, ...contexto } : contexto), tipo: 'texto' }]
      : previaDoServidor(texto, valores, variaveis),
  }
}
