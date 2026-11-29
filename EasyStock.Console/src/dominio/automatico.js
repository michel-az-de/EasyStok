// Modo do atendimento automático de UMA conversa. Três situações e um lugar só
// para mostrar: automático ligado, pausado porque a dona escreveu (RN-04) e
// passou para você, que é quando o agente devolve com acao passar_para_dona
// (RN-52 restrição alimentar, RN-53 saldo zerado).
//
// D4: a dona assume a qualquer momento e a volta ao automático é decisão dela,
// nunca do relógio. Por isso não existe aqui nenhuma regra de tempo que religue
// o automático sozinho.
//
// Puro. Conversa antiga, sem os campos novos, cai no padrão seguro: automático
// ligado e nada de "precisa de você".

import { aguardaAprovacao, rotuloDeVencido, situacaoDaCobranca } from './cobranca'
import { prazoDoPagamento } from './lembrete'
import { duracao, moeda } from './formato'
import { ehAtrasoDeEntrega, motivoParaAutomatico, ocorrenciaAberta } from './ocorrencia.js'
import { pedidoAtrasado } from './cozinha.js'
import { AGUARDANDO_EQUIPE, MOTIVO_PADRAO, origemDaPassagem, passagemPendente } from './passagem.js'
import { numeroCurto, pedidoEncerrado } from './pedido.js'
import { rotuloDoPedido } from './rotulos.js'
import { MOTIVO_PERGUNTA_FORA_DO_ROTEIRO, ehPerguntaSemResposta, mensagensSemRespostaReal, ultimaFala } from './mensagem.js'
import { minutosAbertos } from './funcionamento.js'
import { INTENCOES, classificarIntencao, itemDaRestricao, restricaoForte, sinalDoCliente } from './agente.js'

export const MODOS = {
  LIGADO: 'ligado',
  PAUSADO: 'pausado',
  COM_VOCE: 'com-voce',
  ENCERRADO: 'encerrado',
  BLOQUEADO: 'bloqueado',
}

// Marca guardada em `automaticoPausado[conversaId]` quando a pausa nasceu do
// botão Assumir. Escrever na conversa continua gravando `true`.
export const PAUSA_POR_ASSUMIR = 'assumiu'

// Modo API (F07, item 3): outro atendente assumiu a conversa. O automático
// também está calado, mas não foi ela que assumiu.
export const PAUSA_POR_OUTRO = 'outro'

// Pausa que a situação da conversa na API significa para quem está logado.
// `Assumida` sem responsável é a fila humana: o agente escalou (ou o canal pediu
// gente) e a conversa é dela; o texto sai da `passagem`, não da pausa.
export function pausaDaSituacao({ situacao, assumidaPorUsuarioId } = {}, usuarioId = null) {
  if (situacao !== 'Assumida') return false
  if (!assumidaPorUsuarioId) return true
  return assumidaPorUsuarioId === usuarioId ? PAUSA_POR_ASSUMIR : PAUSA_POR_OUTRO
}

// #2135: a pausa que vale para a conversa. No modo API o servidor manda (`pausaApi`, lida da situação
// da conversa a cada sincronização) e o `pausado` do chamador só vale na demonstração. Assim o chip, o
// cartão, o som e o painel do agente dão a mesma resposta mesmo que um deles passe a pausa errada.
export const pausaDaConversa = (conversa, pausado = true) =>
  conversa?.situacaoApi != null ? (conversa.pausaApi ?? false) : pausado

// Os três momentos que pedem som na cozinha (D6). O nome mora aqui, no
// domínio, porque a tela precisa listar e infra precisa tocar, e nenhuma das
// duas pode depender da outra.
export const EVENTOS_DE_SOM = {
  NOVO_ATENDIMENTO: 'novo-atendimento',
  PAGAMENTO_CONFIRMADO: 'pagamento-confirmado',
  PASSOU_PARA_VOCE: 'passou-para-voce',
}

export const ROTULO_DO_SOM = {
  [EVENTOS_DE_SOM.NOVO_ATENDIMENTO]: 'novo atendimento',
  [EVENTOS_DE_SOM.PAGAMENTO_CONFIRMADO]: 'pagamento confirmado',
  [EVENTOS_DE_SOM.PASSOU_PARA_VOCE]: 'passou para você',
}

export const listaDeEventosDeSom = () => Object.values(EVENTOS_DE_SOM)

const DESCRICOES = {
  [MODOS.LIGADO]: {
    rotulo: 'Assistente respondendo',
    tom: 'ok',
    // Rodada 12 (issue #16): sem linha, "Automático ligado" não dizia o que
    // isso muda para ela.
    detalhe: 'O Assistente responde esta conversa. Toque em Assumir para responder você.',
  },
  [MODOS.PAUSADO]: {
    rotulo: 'Você respondendo',
    tom: 'info',
    detalhe: 'Os avisos de preparo e entrega do pedido continuam saindo. O resto espera você devolver.',
  },
  // Mesma pausa, outra porta de entrada: ela apertou Assumir sem escrever nada.
  assumiu: {
    rotulo: 'Você respondendo',
    tom: 'info',
    detalhe: 'Os avisos de preparo e entrega do pedido continuam saindo. O resto espera você devolver.',
  },
  // Modo API: a conversa está com outro atendente (F07, item 3).
  outro: {
    rotulo: 'Outro atendente respondendo',
    tom: 'info',
    detalhe: 'O Assistente não responde enquanto outro atendente cuida desta conversa.',
  },
  [MODOS.COM_VOCE]: {
    rotulo: 'Passou para você',
    tom: 'aviso',
    detalhe: 'O Assistente precisa da sua ajuda nesta conversa.',
  },
  [MODOS.ENCERRADO]: {
    rotulo: 'Conversa concluída',
    tom: 'neutro',
    detalhe: 'Reabra a conversa para retomar o atendimento.',
  },
  // Cadastro bloqueado não tem botão de reabrir nem de assumir: a única porta
  // é o desbloqueio na ficha. Mandar reabrir aqui era prometer um botão que a
  // barra esconde justamente por causa do bloqueio.
  [MODOS.BLOQUEADO]: {
    rotulo: 'Cadastro bloqueado',
    tom: 'perigo',
    detalhe: 'Envios bloqueados em todos os canais. A gerência desbloqueia na ficha.',
  },
}

const DESCRICAO_DA_PAUSA = { [PAUSA_POR_ASSUMIR]: DESCRICOES.assumiu, [PAUSA_POR_OUTRO]: DESCRICOES.outro }

// Precedência: bloqueio cala todo o resto, depois conversa encerrada, depois
// passou para você, depois pausa, e por último o automático ligado. `bloqueada`
// chega por parâmetro para o domínio não fazer duas contas da mesma pergunta.
export function modoDoAtendimento(conversa, pausado = false, bloqueada = false) {
  if (!conversa) return { chave: MODOS.LIGADO, ...DESCRICOES[MODOS.LIGADO] }
  if (bloqueada) {
    return { chave: MODOS.BLOQUEADO, ...DESCRICOES[MODOS.BLOQUEADO] }
  }
  if (conversa.estado === 'Encerrado') {
    return { chave: MODOS.ENCERRADO, ...DESCRICOES[MODOS.ENCERRADO] }
  }
  const motivo = conversa.passagem?.motivo ?? null
  // Passou para você e ninguém pegou ainda: é o estado que grita. A linha
  // diz a origem inteira (quem, por quê, que horas), a mesma do cartão do
  // Balcão e do lembrete (dominio/passagem.js, rodada 12).
  if (passagemPendente(conversa)) {
    const base = DESCRICOES[MODOS.COM_VOCE]
    return { chave: MODOS.COM_VOCE, ...base,
      ...(['chat-site', 'fila'].includes(conversa.passagem.origem) ? { rotulo: AGUARDANDO_EQUIPE } : {}),
      detalhe: origemDaPassagem(conversa.passagem).longo }
  }
  if (pausado) {
    const base = DESCRICAO_DA_PAUSA[pausado] ?? DESCRICOES[MODOS.PAUSADO]
    return {
      chave: MODOS.PAUSADO,
      ...base,
      detalhe: motivo ? `${motivo}. ${base.detalhe}` : base.detalhe,
    }
  }
  return { chave: MODOS.LIGADO, ...DESCRICOES[MODOS.LIGADO] }
}

// Motivo curto da passagem, na voz da casa. É o que aparece no cartão do
// balcão, então cabe em uma linha.
const MOTIVO_POR_INTENCAO = {
  restricao: 'Restrição alimentar, confira os ingredientes antes de responder',
  'elogio-ou-queixa': 'Retorno sobre o pedido, precisa da sua voz',
  'pergunta-entrega': 'Pergunta de entrega fora do combinado',
  'fechar-pedido': 'Fechamento de pedido que o Assistente não conclui',
  acompanhar: 'Cobrança de prazo que só você pode confirmar',
  'pedido-especial': 'Pede algo que o Assistente não resolve sozinho',
}


// RN-11: motivo específico para a dona, sem depender da intenção classificada
// (o lead pode ter insistido com uma frase que não bate pista nenhuma).
const MOTIVO_AREA_FORA = 'Lead fora da área de entrega insistiu, decida a exceção'

// `textoDoPedido` (#1613) é o que a cliente pediu com nome próprio: cancelar,
// desconto, ameaça. Vem de `classificarIntencao(...).pedidoParaDona?.texto`.
export function motivoDaPassagem(intencaoChave, semSaldo = [], areaForaInsistida = false, textoDoPedido = null) {
  if (areaForaInsistida) return MOTIVO_AREA_FORA
  if (semSaldo.length > 0) {
    return `${semSaldo[0].nome} sem saldo, o Assistente não vende`
  }
  if (textoDoPedido) return textoDoPedido
  return MOTIVO_POR_INTENCAO[intencaoChave] ?? MOTIVO_PADRAO
}

// --- Próximo passo depois de ela responder -----------------------------------
// Rodada 12 (issue #16), dúvida da Thatiane: "respondi, e agora? encerro ou
// espero?". Só aparece quando é ELA quem conduz (automático pausado) e a
// última fala da conversa é dela. Nota interna e aviso do sistema não contam
// como fala. Pedido em andamento nunca sugere encerrar: a conversa ainda vai
// levar os avisos da esteira até a entrega.
const INTENCOES_DE_VENDA = [INTENCOES.PEDIR_CARDAPIO, INTENCOES.FECHAR_PEDIDO, INTENCOES.PERGUNTA_ENTREGA, INTENCOES.PAGAMENTO]
  .map((i) => i.chave)
const DESPEDIDA = /\b(obrigad|valeu|agradec|recebi|chegou|adorei|gostei|delicia)/

export function proximoPassoDepoisDeResponder(conversa, pausado) {
  if (!conversa || !pausado || conversa.estado === 'Encerrado') return null
  const fala = ultimaFala(conversa)
  // #1761: "Respondido." aparecia sem ninguém ter respondido: a última fala era a automática (o
  // resumo do pedido) ou uma mensagem que nem saiu. Só vale a que ela escreveu e foi enviada.
  if (!fala || fala.dir !== 'out' || fala.automatica || ['falhou', 'enviando'].includes(fala.status)) return null
  if (conversa.pedido && !pedidoEncerrado(conversa.pedido)) {
    return {
      chave: 'aguardar',
      texto: 'Você respondeu. Próximo passo sugerido: aguardar o cliente. O pedido ainda está em andamento, '
        + 'então não conclua; devolva ao Assistente se quiser que ele responda quando o cliente voltar.',
    }
  }
  // #1989: a venda começa antes do primeiro item na comanda (o cliente pediu, mandou o endereço ou
  // perguntou como pagar). Sugerir encerrar aí, logo na primeira resposta, é atrapalhar a venda.
  // Agradecimento que cita "pedido" ou "marmita" é despedida, não venda.
  const ultimaDoCliente = [...conversa.mensagens ?? []].reverse().find((m) => m.dir === 'in')
  const despedida = DESPEDIDA.test(semAcento(ultimaDoCliente?.texto ?? ''))
  if (!conversa.pedido && !despedida && INTENCOES_DE_VENDA.includes(classificarIntencao(conversa).intencao.chave)) {
    return {
      chave: 'aguardar-venda',
      texto: 'Você respondeu. Próximo passo sugerido: montar o pedido ou aguardar o cliente. A venda está em andamento, '
        + 'então não conclua.',
    }
  }
  return {
    chave: 'encerrar-ou-aguardar',
    texto: 'Você respondeu. Próximo passo sugerido: se o assunto acabou, conclua a conversa; '
      + 'se ainda espera o cliente, devolva ao Assistente para ele responder quando o cliente voltar.',
  }
}

// --- Precisa de você ---------------------------------------------------------
// TRÊS motivos, não um. Contar só a devolução do agente marcava 0 com quatro
// cobranças vencidas na fila e gente esperando resposta há nove minutos, e um
// filtro que marca zero com trabalho na mesa é um filtro que ninguém liga.
//
// Um motivo por conversa, por precedência: o cartão de triagem não comporta
// dois. O texto sai escrito no cartão, porque "precisa de você" sem o porquê
// obriga a abrir a conversa para descobrir o que era.

// Silêncio que já pede a voz dela. Abaixo disso o automático ainda tem chance.
// #1427: é o SLA de primeira resposta da loja, um só (não por canal), que a
// dona edita na aba Atendimento. Chega em `conversa.slaMinutos` (a API manda
// em cada linha da inbox); sem ele, o padrão. O nome antigo fica para quem
// ainda importa.
export const SLA_RESPOSTA_PADRAO = 5
export const MINUTOS_DE_ESPERA = SLA_RESPOSTA_PADRAO

export const slaDaConversa = (conversa) =>
  Number.isFinite(conversa?.slaMinutos) && conversa.slaMinutos > 0 ? conversa.slaMinutos : SLA_RESPOSTA_PADRAO

// Minutos que contam para o SLA. Com `expediente` ({ funcionamento,
// lojaAberta }), só o tempo com a loja aberta: quem escreveu às 21h58 com a
// loja fechando às 22h estoura às 8h03, não às 22h03. Sem ele, o relógio
// inteiro (quem ainda não passa o expediente segue como antes).
function minutosDeEspera(em, agora, sla, expediente) {
  const inicio = new Date(em).getTime()
  const minutos = expediente ? minutosAbertos(inicio, agora, expediente, sla + 1) : (agora - inicio) / 60000
  return minutos
}

// Última fala do cliente sem resposta. As mensagens carregadas decidem; sem
// nenhuma carregada, vale o que a API diz no resumo (`aguardaResposta` e
// `ultimaEntradaEm`, #1427), sem texto.
function ultimaSemResposta(conversa) {
  const ultima = mensagensSemRespostaReal(conversa).at(-1)
  if (ultima) return ultima
  if ((conversa.mensagens ?? []).length === 0 && conversa.aguardaResposta && conversa.ultimaEntradaEm) {
    return { em: conversa.ultimaEntradaEm, texto: null }
  }
  return null
}

// `bloqueio` chega normalizado do repositório: com o campo, a conversa está
// bloqueada. Conversa bloqueada sai da lista padrão do balcão, então contar ela
// aqui deixaria a contagem maior que a lista.
const foraDeAlcance = (conversa) =>
  Boolean(conversa.bloqueio) || conversa.estado === 'Encerrado'

// `pausado` é o automático desligado PARA ESTA conversa (RN-04). Default
// `true` porque a maioria dos chamadores ainda não carrega
// `automaticoPausado`; a Frente A do Balcão passa o valor real.
//
// Rodada 13 (issue #41, varredura): contar só quando pausado deixava de fora
// pergunta real que o automático nunca vai responder sozinho (fora do
// roteiro, RN correspondente) enquanto ele segue "ligado" na conversa — José
// Moretti perguntou "Consegue entregar na hora do almoço?" e ficou fora de
// "Precisa de você" até alguém pausar manualmente. `mensagensSemRespostaReal`
// (dominio/mensagem.js) já resolve a outra metade do achado: aviso de
// esteira que sai sozinho durante a espera não conta como resposta e não
// zera a pendência.
//
// Com o automático ligado (não pausado) só entra quando a última fala
// pendente tem cara de pergunta de verdade (`ehPerguntaSemResposta`, mesmo
// heurístico do fallback de `aplicacao/casos/simulacao.js`): ele ainda pode
// estar conduzindo um fluxo normal (captura de endereço, por exemplo), e um
// "obrigada" ou uma frase qualquer não pode virar pendência só por ele não
// ter respondido nada depois. Pausado (RN-04, ela escreveu ou assumiu) o
// silêncio já é dela: qualquer mensagem pendente conta, pergunta ou não.
// #3339 (R1D-04, R2F-02): reclamação e devolução já têm dona e prazo mesmo com o automático ligado;
// palavras de impedimento ("não consigo abrir o link") são pergunta sem resposta, sem o "?".
// Só o impedimento de usar o link ou a comanda (não "não consigo decidir"), para não encher a fila.
const IMPEDIMENTO = /\bn[aã]o (consigo (abrir|acessar|pagar|entrar|ver|enviar|copiar|usar|finalizar|fechar)|abre|funciona|carrega)\b/

function esperaDoCliente(conversa, agora, pausado = true, expediente = null) {
  const ultima = ultimaSemResposta(conversa)
  if (!ultima) return null
  if (!pausado) {
    const texto = (ultima.texto ?? '').toLowerCase()
    const pendentes = mensagensSemRespostaReal(conversa).filter((m) => m.texto)
    const urgente = sinalDoCliente({ ...conversa, mensagens: pendentes }).paraDona === 'devolucao'
    const impedido = IMPEDIMENTO.test(texto)
    if (!urgente && !impedido && !ehPerguntaSemResposta(ultima.texto ?? '')) return null
  }
  const sla = slaDaConversa(conversa)
  if (minutosDeEspera(ultima.em, agora, sla, expediente) <= sla) return null
  return {
    chave: 'esperando',
    estourado: true,
    rotulo: 'Esperando você',
    // #3436: esperar é atenção (âmbar), não risco; o vermelho fica para a restrição e o problema no pedido.
    tom: 'aviso',
    // Minuto cru acima de uma hora nunca mais (seção 1): "duracao" já sabe
    // virar "1 h 12", "23 h" ou "2 d".
    texto: `Cliente falou por último e espera ${duracao(agora - new Date(ultima.em).getTime())}`,
    // #3384: só a duração, para o cabeçalho dizer o mesmo atraso da fila.
    espera: duracao(agora - new Date(ultima.em).getTime()),
  }
}

// Ocorrência aberta no pedido (seção 1 e 7, RN-35/RN-36; rodada 10 achado 7):
// reclamação de cliente OU entrega que passou do prometido, mesmo slot (só
// uma ocorrência por pedido de cada vez), rótulo por origem. A ocorrência real
// mora em `pedido.ocorrencia` (dominio/ocorrencia.js), aberta automaticamente.
function ocorrenciaPendente(conversa) {
  const ocorrencia = conversa.pedido?.ocorrencia
  if (!ocorrenciaAberta(ocorrencia)) return null
  if (ehAtrasoDeEntrega(ocorrencia)) {
    return {
      chave: 'atraso-entrega',
      rotulo: 'Entrega atrasada',
      tom: 'perigo',
      texto: motivoParaAutomatico(ocorrencia),
    }
  }
  return {
    chave: 'reclamacao',
    rotulo: 'Reclamação',
    tom: 'perigo',
    texto: motivoParaAutomatico(ocorrencia),
  }
}

// Rodada 10, item "falta construir" 3 / achado 3: pedido atrasado (ainda na
// cozinha, antes de sair) é um dos 3 sons mínimos do US-010, e não dependia
// de o cliente escrever de novo para acender "Precisa de você". `janelas`
// chega por parâmetro (mesmo motivo de `dominio/areaEntrega.js`: domínio não
// lê catálogo sozinho).
function pedidoAtrasadoVisivel(conversa, janelas, agora) {
  if (!pedidoAtrasado(conversa.pedido, janelas, agora)) return null
  return {
    chave: 'pedido-atrasado',
    rotulo: 'Pedido atrasado',
    tom: 'perigo',
    texto: `${rotuloDoPedido(conversa.pedido.numero)} passou do horário calculado para começar o preparo`,
  }
}

// #2185 (F3): pedido de fora da área espera a aprovação da loja. A Ficha já dizia "Esperando sua aprovação";
// a lista mostrava "Pago" e o chip não contava. Quem decide é a dona, então entra em "Precisa de você".
function aguardandoAprovacao(conversa) {
  if (!aguardaAprovacao(conversa.pedido)) return null
  return {
    chave: 'aprovacao',
    rotulo: 'Aguardando aprovação',
    tom: 'aviso',
    texto: `${rotuloDoPedido(conversa.pedido.numero)} espera a aprovação da loja`,
  }
}

// Pix vencido nos dois mundos: com Pix emitido vale o relógio dele, e sem
// Pix vale o prazo da comanda gerada, que é o mesmo do lembrete de pagamento.
function cobrancaVencida(conversa, agora) {
  const pedido = conversa.pedido
  if (!pedido) return null
  const expirou = pedido.cobranca
    ? situacaoDaCobranca(pedido.cobranca, agora).chave === 'expirada'
    : (prazoDoPagamento(conversa, agora) ?? Infinity) <= agora
  if (!expirou) return null
  const rotulo = rotuloDeVencido(pedido.cobranca)
  return {
    chave: 'cobranca',
    rotulo,
    tom: 'perigo',
    texto: `${rotuloDoPedido(pedido.numero)}: ${rotulo}`,
  }
}

// Escreveu com a loja fechada ou fora do horário (dominio/simulacoes.js
// marca `conversa.aguardandoAbertura`, pedido do dono 24/09/2026): fica de
// fora de "Precisa de você" enquanto a loja segue fechada (é fila, não
// urgência) e sobe assim que `aberta` vira `true` de novo, sem precisar de
// nenhuma ação própria no reducer — o mesmo `agora`/estado da loja que já
// roda a cada tique decide.
function aguardandoAbertura(conversa, aberta) {
  if (!aberta || !conversa.aguardandoAbertura) return null
  return {
    chave: 'aguardando-abertura',
    rotulo: 'Loja abriu',
    tom: 'aviso',
    texto: 'Escreveu com a loja fechada, confira antes de responder',
  }
}

// #3339 (R3R-01): Pix pago a menos que a dona ainda não aceitou ou cobrou sobe na fila. A ficha já
// mostra "Valor diferente"; sem isto o cartão e a barra ficavam em "Assistente respondendo".
function valorDiferente(conversa, agora) {
  const cobranca = conversa.pedido?.cobranca
  if (!cobranca || situacaoDaCobranca(cobranca, agora).chave !== 'divergente') return null
  return {
    chave: 'valor-diferente',
    rotulo: 'Valor diferente',
    tom: 'aviso',
    texto: `Pagou ${moeda(cobranca.valorPago)} de ${moeda(cobranca.valor)} do pedido ${numeroCurto(conversa.pedido.numero)}, confira`,
  }
}

// #1606: fala pendente que a casa nunca resolve sozinha sobe NA HORA, sem
// esperar o SLA e sem depender de terminar em "?" ou de a passagem ter sido
// gravada. É o mesmo classificador do agente (dominio/agente.js), lido só nas
// mensagens ainda sem resposta. Sem texto carregado (resumo da API), não opina.
const COBRANCA_SEM_PAGAMENTO = ['aguardando', 'expirada']

// #3381: o aviso diz o que evitar ("Sem lactose: confira os ingredientes"), curto para caber sem corte no cabeçalho;
// o motivo inteiro fica em `detalhe` (title e leitor de tela). Sem item reconhecido, o texto genérico de sempre.
// #3436: é risco à saúde, então `perigo` (vermelho), acima da espera em âmbar. Pergunta de ingrediente e verbo
// sem palavra de saúde ("não pode comer glúten"; revisão da PR #3448) ficam em `aviso`.
export function avisoDeRestricao(item, forte = true) {
  const base = { chave: 'restricao', rotulo: 'Restrição alimentar', tom: forte ? 'perigo' : 'aviso' }
  if (!item) return { ...base, texto: MOTIVO_POR_INTENCAO.restricao }
  return { ...base, texto: `Sem ${item}: confira os ingredientes`, detalhe: MOTIVO_POR_INTENCAO.restricao }
}

// #3436: a restrição alimentar está nas falas do cliente ainda sem resposta real. É o que sobe acima do
// prazo estourado na fila; um "ok, obrigada" depois da resposta não conta, nem pergunta de ingrediente ou verbo
// sem palavra de saúde (revisão da PR #3448). O risco se lê desde a reabertura, como o tom: a alérgica já
// respondida que pergunta "o risoto leva?" sobe de novo.
// #3374 (r2): a restrição vale para o pedido depois da resposta; fica com a conversa aberta, lida desde a última reabertura (#1600).
const falasDesdeReabertura = (conversa) => {
  const todas = conversa.mensagens ?? []
  return todas.slice(todas.findLastIndex((m) => m.reabertura) + 1).filter((m) => m.texto)
}
export function restricaoSemResposta(conversa) {
  const pendentes = mensagensSemRespostaReal(conversa).filter((m) => m.texto)
  return pendentes.length > 0 && sinalDoCliente({ ...conversa, mensagens: pendentes }).paraDona === 'restricao'
    && restricaoForte({ mensagens: falasDesdeReabertura(conversa) })
}

export function sinalUrgente(conversa, agora) {
  const pendentes = mensagensSemRespostaReal(conversa).filter((m) => m.texto)
  const comTexto = falasDesdeReabertura(conversa)
  const restricaoDita = comTexto.length > 0 && sinalDoCliente({ ...conversa, mensagens: comTexto }).paraDona === 'restricao'
  const restricao = avisoDeRestricao(restricaoDita ? itemDaRestricao({ mensagens: comTexto }) : null,
    restricaoForte({ mensagens: comTexto }))
  if (pendentes.length === 0) return restricaoDita ? restricao : null
  const pedido = conversa.pedido
  const { paraDona, textoParaDona, alegaPagamento } = sinalDoCliente({ ...conversa, mensagens: pendentes })
  const semPagamento = Boolean(pedido?.cobranca)
    && COBRANCA_SEM_PAGAMENTO.includes(situacaoDaCobranca(pedido.cobranca, agora).chave)
  if (paraDona === 'devolucao') {
    return {
      chave: 'devolucao',
      rotulo: 'Problema no pedido',
      tom: 'perigo',
      texto: 'Cliente reclamou do pedido ou pediu o dinheiro de volta',
    }
  }
  if (paraDona === 'restricao' || restricaoDita) return restricao
  if (alegaPagamento && semPagamento) {
    return {
      chave: 'diz-que-pagou',
      rotulo: 'Diz que pagou',
      tom: 'aviso',
      texto: `${rotuloDoPedido(pedido.numero)}: diz que pagou, mas o Pix não foi confirmado, confira`,
    }
  }
  // "Já paguei" com o dinheiro reconhecido é assunto encerrado, não pendência.
  if (paraDona === 'pede-a-dona' && !(alegaPagamento && !semPagamento)) {
    return { chave: 'pede-a-dona', rotulo: 'Precisa de você', tom: 'aviso', texto: textoParaDona ?? MOTIVO_PADRAO }
  }
  // #1989: endereço, item novo e "entregam no meu bairro?" no meio da venda não são cobrança do
  // pedido. Conta só as perguntas ainda sem resposta, e ao menos uma delas é pelo andamento.
  const perguntas = pendentes.map(leituraDaPergunta).filter((l) => l.pergunta)
  if (perguntas.length >= 2 && perguntas.some((l) => l.andamento) && pedido && !pedidoEncerrado(pedido)) {
    return {
      chave: 'insistencia',
      rotulo: 'Cobrando o pedido',
      tom: 'perigo',
      texto: `Cliente perguntou ${perguntas.length} vezes do pedido ${numeroCurto(pedido.numero)} e ninguém respondeu`,
    }
  }
  return null
}

// Pergunta é a fala com "?" ou a que começa perguntando sem ele ("cadê", "já saiu", "que horas
// chega"); "pode demorar, sem pressa" não é. Andamento: "Quer saber do pedido" do classificador
// do agente, ou saída e chegada ("saiu", "chega").
const semAcento = (texto) => texto.toLowerCase().normalize('NFD').replace(/[̀-ͯ]/g, '')
const PERGUNTA_SEM_INTERROGACAO = /^(e ai,?\s+)?(cade\b|ja saiu|saiu\b|quanto tempo|que horas|quando (chega|sai)|previsao)/
const SAIDA_OU_CHEGADA = /\b(saiu|sai|chega|chegar|chegando)\b/
function leituraDaPergunta(mensagem) {
  const texto = semAcento(mensagem.texto).trim()
  return {
    pergunta: texto.includes('?') || PERGUNTA_SEM_INTERROGACAO.test(texto),
    andamento: SAIDA_OU_CHEGADA.test(texto)
      || classificarIntencao({ mensagens: [mensagem] }).intencao.chave === INTENCOES.ACOMPANHAR.chave,
  }
}

// `janelas` é novo na rodada 10 (achado 3): default `[]` para quem ainda não
// passa o catálogo continuar funcionando exatamente como antes (pedido
// atrasado simplesmente não entra na conta, nunca quebra).
// `expediente` (#1427) é `{ funcionamento, lojaAberta }`: com ele, o SLA de
// resposta pausa fora do horário. Default `null` conta o relógio inteiro.
//
// #2135: UMA decisão para o chip, o destaque do cartão, a ordem, o som e o painel do agente. Encerrada
// e bloqueada saem antes de tudo (a lista de cima nunca as mostra, então o chip não pode contá-las). No
// modo API o servidor manda primeiro: a passagem que ele gravou vence, e a pausa vem da situação da
// conversa (`pausaDaConversa`), não do que o chamador supõe. A leitura de texto do navegador
// (`sinalUrgente`, o classificador do agente) só entra depois, onde o servidor não escalou. A exceção é a
// restrição alimentar declarada e sem resposta (#3486): ela vence a passagem, cujo motivo segue na faixa da conversa.
export function motivoDePrecisar(conversa, agora, pausado = true, aberta = true, janelas = [], expediente = null) {
  if (!conversa) return null
  if (foraDeAlcance(conversa)) return null
  // #3339 (R2F-03): o motivo genérico "Pergunta fora do roteiro" não vence um sinal específico
  // (cobrança, devolução, valor). Só cede a eles; outro motivo da passagem segue na frente, salvo a
  // restrição declarada e sem resposta (#3486).
  const passagem = passagemPendente(conversa)
    ? { chave: 'passagem', rotulo: 'Precisa de você', tom: 'aviso', texto: conversa.passagem.motivo ?? MOTIVO_PADRAO }
    : null
  if (passagem && passagem.texto !== MOTIVO_PERGUNTA_FORA_DO_ROTEIRO) {
    return (restricaoSemResposta(conversa) && sinalUrgente(conversa, agora)) || passagem
  }
  return aguardandoAbertura(conversa, aberta)
    ?? ocorrenciaPendente(conversa)
    ?? sinalUrgente(conversa, agora)
    ?? valorDiferente(conversa, agora)
    ?? passagem
    ?? aguardandoAprovacao(conversa)
    ?? pedidoAtrasadoVisivel(conversa, janelas, agora)
    ?? esperaDoCliente(conversa, agora, pausaDaConversa(conversa, pausado), expediente)
    ?? cobrancaVencida(conversa, agora)
}

// DEN-06: cobrança vencida repete o aviso do pedido e do lembrete de pagamento: neutra no cartão e na barra (#3318).
export const tomDoMotivo = (motivo) => (motivo?.chave === 'cobranca' ? 'neutro' : motivo?.tom)

export const precisaDeVoce = (conversa, agora, pausado = true, aberta = true, janelas = [], expediente = null) =>
  motivoDePrecisar(conversa, agora, pausado, aberta, janelas, expediente) != null

export const motivoVisivel = (conversa, agora, pausado = true, aberta = true, janelas = [], expediente = null) =>
  motivoDePrecisar(conversa, agora, pausado, aberta, janelas, expediente)?.texto ?? null

// SLA de primeira resposta estourado (#1427): o cartão pisca e sobe para o
// topo de "Precisa de você". Independe da precedência do motivo do cartão:
// passagem ou reclamação com o cliente esperando além do prazo também piscam,
// porque quem espera é o mesmo cliente.
export const esperaAtrasada = (conversa, agora, pausado = true, expediente = null) =>
  Boolean(conversa) && !foraDeAlcance(conversa)
    ? esperaDoCliente(conversa, agora, pausaDaConversa(conversa, pausado), expediente)
    : null
export const respostaAtrasada = (conversa, agora, pausado = true, expediente = null) =>
  esperaAtrasada(conversa, agora, pausado, expediente) != null

// A Frente A do Balcão (rodada 5) passa o valor real de `automaticoPausado`
// aqui: contar com o default (automático pausado) inflava "Precisa de você"
// com conversa que o automático ainda vai responder sozinho.
export const contarPrecisaDeVoce = (conversas, agora, automaticoPausado = {}, aberta = true, janelas = [], expediente = null) =>
  (conversas ?? []).filter((c) => precisaDeVoce(c, agora, automaticoPausado[c.id] ?? false, aberta, janelas, expediente)).length
