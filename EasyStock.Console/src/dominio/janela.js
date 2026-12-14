// Janela de resposta da mensageria. A regra mora aqui, a tela apenas exibe.
// Quem decide se o canal tem janela é o próprio canal, que chega por parâmetro.

import { bloqueioDe, estaBloqueada, resumoDoBloqueio } from './conversa'
import { CANAL_DESCONHECIDO, canalPorNome } from './canal'
import { dataIsoNoFuso, partesNoFuso, somarDiasIso } from './formato'

export const SEM_JANELA = {
  tom: 'neutro', rotulo: 'Sem janela neste canal', rotuloCurto: 'Sem janela', textoLivre: true,
}

const CANAL_SEM_REGRA = {
  tom: 'aviso', rotulo: 'Canal sem regra cadastrada', rotuloCurto: 'Canal ?', textoLivre: false,
}

const MS_POR_MINUTO = 60000

// #3374 (C13): o fim da janela como a atendente fala, a hora de parede da LOJA ("18h", "amanhã 9h40"),
// nunca a do aparelho: com o processo em UTC ou em Tóquio a frase é a mesma.
function fimPorExtenso(fim, agora) {
  const f = partesNoFuso(fim)
  // "amanhã" é o dia civil seguinte na loja, não agora + 24 h (vale mesmo se o horário de verão voltar).
  const dia = dataIsoNoFuso(fim), hoje = dataIsoNoFuso(agora)
  const hora = f.minutos ? `${f.horas}h${String(f.minutos).padStart(2, '0')}` : `${f.horas}h`
  if (dia === hoje) return hora
  if (dia === somarDiasIso(hoje, 1)) return `amanhã ${hora}`
  return `${String(f.dia).padStart(2, '0')}/${String(f.mes).padStart(2, '0')} ${hora}`
}

// A janela nasce da última mensagem do cliente. Quando a conversa traz
// `janelaExpiraEm`, esse valor manda, porque veio da mensageria; senão a conta
// é a regra do canal aplicada à última entrada.
function fimDaJanela(conversa, canal) {
  if (conversa.janelaExpiraEm) return new Date(conversa.janelaExpiraEm).getTime()
  const entradas = conversa.mensagens.filter((m) => m.dir === 'in')
  const ultima = entradas.at(-1)
  if (!ultima) return null
  return new Date(ultima.em).getTime() + canal.horasJanela * 60 * MS_POR_MINUTO
}

export function estadoDaJanela(conversa, agora, canal) {
  const regra = canal ?? CANAL_DESCONHECIDO
  if (regra.desconhecido) return CANAL_SEM_REGRA
  if (!regra.temJanela) return SEM_JANELA

  const fim = fimDaJanela(conversa, regra)
  if (fim == null) {
    return {
      tom: 'aviso', rotulo: 'Janela não iniciada', rotuloCurto: 'Não iniciada', textoLivre: false,
      restam: 0,
    }
  }
  const restam = Math.floor((fim - agora) / MS_POR_MINUTO)
  if (restam <= 0) {
    return {
      tom: 'perigo', rotulo: 'Janela fechada', rotuloCurto: 'Fechada', textoLivre: false, restam: 0,
    }
  }
  const horas = Math.floor(restam / 60)
  const minutos = restam % 60
  const curto = horas > 0 ? `${horas} h ${minutos} min` : `${minutos} min`
  return {
    tom: restam <= 30 ? 'aviso' : 'ok',
    rotulo: `${curto} na janela`,
    rotuloCurto: curto,
    ate: fimPorExtenso(fim, agora),
    textoLivre: true,
    // Minutos até fechar. Exposto para quem só quer mostrar aviso perto do
    // fim (corte #32 do cartão do Balcão), sem mexer no tom nem no texto que
    // o resto da tela já usa para decidir se pode escrever.
    restam,
  }
}

// #3234 (C2) revê a #1761 (L4): no desktop a linha do cabeçalho cabe, e o prazo da janela aberta fica
// sempre à vista. Fechada, não iniciada ou sem regra, a janela é dita uma vez só: pela faixa junto do
// campo (`motivo` de `permissaoDeEscrita`) quando é ela o assunto; concluída ou bloqueada, a faixa fala
// de outra coisa e o cabeçalho segue dizendo. Canal sem janela não mostra nada.
// Bloqueada com a janela aberta, o prazo promete uma escrita que o bloqueio impede: não aparece.
const FAIXA_DE_OUTRO_ASSUNTO = new Set(['bloqueio', 'reabrir'])
// #3384 (P1-4): a janela é o que o WhatsApp deixa aberto, não o prazo da loja. #3386: o canal já vem escrito antes
// ("WhatsApp · aberto até ..."), então o prazo não repete o nome. A espera atrasada tem `esperaNoCabecalho`.
export function prazoNoCabecalho(janela, motivo = null) {
  if (!janela) return null
  if (janela.textoLivre) {
    if (janela.restam == null || motivo?.acao === 'bloqueio') return null
    return `aberto até ${janela.ate}`
  }
  return motivo && !FAIXA_DE_OUTRO_ASSUNTO.has(motivo.acao) ? null : janela.rotulo
}
// #3386 (revisão): a espera atrasada aparece uma vez só e nunca escondida. Se a barra já a diz (motivo "esperando"),
// o cabeçalho não repete; se a barra mostra outro motivo (passagem, reclamação, restrição), o cabeçalho a diz.
// `espera` é a duração já escrita ("2 h 50"), a mesma que o motivo da fila usa.
export const esperaNoCabecalho = (espera, motivoDaBarra = null) =>
  espera && motivoDaBarra?.chave !== 'esperando' ? `Cliente espera há ${espera}` : null
// Abaixo de 1280 px a linha do cabeçalho volta a quebrar: lá o prazo só aparece perto do fim (#1761 L4).
export const MINUTOS_PARA_MOSTRAR_PRAZO = 120
export const prazoFolgado = (janela) => Boolean(janela?.textoLivre) && janela.restam != null && janela.restam >= MINUTOS_PARA_MOSTRAR_PRAZO

// #1761 (L9): "Modelos aprovados" só ocupa a linha acima do campo quando a janela fechou ou falta
// menos de 1 h. Antes disso o texto livre resolve; a recusa fora da janela leva ao modelo pela bolha.
export const MINUTOS_PARA_OFERECER_MODELO = 60
export const modelosAVista = (janela) => Boolean(janela) && janela.restam != null
  && (!janela.textoLivre || janela.restam < MINUTOS_PARA_OFERECER_MODELO)

// Fora da janela, quem não tem mensagem padrão do WhatsApp não tem saída nenhuma: o texto
// que a pessoa digitasse cairia calado na mensageria.
function motivoForaDaJanela(janela, canal) {
  if (canal.aceitaModelo) {
    return {
      titulo: `${janela.rotulo}.`,
      detalhe: 'Só mensagem padrão do WhatsApp sai até ele responder.',
      acao: 'janela',
    }
  }
  return {
    titulo: `${janela.rotulo} no ${canal.nome}.`,
    detalhe: 'Sem modelo aqui. Chame pelo WhatsApp ou espere ele escrever.',
    acao: 'janela',
  }
}

// #3339 (R1D-14): o campo fechado diz o motivo que a faixa diz, para a atendente não ver só "indisponível".
export const motivoDoCampoFechado = (motivo) => motivo?.titulo ?? 'Mensagem indisponível nesta conversa'

// #2185: "Cadastro bloqueado. Bloqueado. Motivo: X Vale em todos..." repetia a palavra e engolia o ponto
// do motivo. A frase agora é uma lista de períodos: quando e quem (só se houver), motivo, alcance, saída.
function detalheDoBloqueio(bloqueio) {
  const quando = bloqueio?.em || bloqueio?.por ? resumoDoBloqueio(bloqueio) : ''
  const motivo = String(bloqueio?.motivo ?? '').trim().replace(/[.!?]+$/, '')
  return [quando, motivo && `Motivo: ${motivo}.`, 'Vale em todos os canais.', 'A gerência desbloqueia na ficha.']
    .filter(Boolean).join(' ')
}

// Um único lugar decide se o composer aceita texto livre, se sobra o modelo
// aprovado como saída, e por quê. `ofereceModelo` nasce aqui porque depende das
// MESMAS condições de `pode`: bloqueio, conversa encerrada, canal cadastrado e
// janela. A tela estava recalculando isso por fora, e duas contas para a mesma
// pergunta divergem no dia em que alguém mexe só numa.
export function permissaoDeEscrita(conversa, agora, canal) {
  if (!conversa) return { pode: false, ofereceModelo: false, motivo: null }
  const regra = canal ?? CANAL_DESCONHECIDO
  const janela = estadoDaJanela(conversa, agora, regra)
  // Bloqueio vence tudo, inclusive janela aberta e conversa encerrada.
  if (estaBloqueada(conversa)) {
    const bloqueio = bloqueioDe(conversa)
    return {
      pode: false,
      ofereceModelo: false,
      janela,
      motivo: {
        titulo: 'Cadastro bloqueado.',
        detalhe: detalheDoBloqueio(bloqueio),
        acao: 'bloqueio',
      },
    }
  }
  if (conversa.estado === 'Encerrado') {
    return {
      pode: false,
      ofereceModelo: false,
      janela,
      motivo: {
        titulo: 'Conversa concluída.',
        detalhe: 'Reabra a conversa para voltar a escrever.',
        acao: 'reabrir',
      },
    }
  }
  if (regra.desconhecido) {
    return {
      pode: false,
      ofereceModelo: false,
      janela,
      motivo: {
        titulo: `Canal ${conversa.canal} não está cadastrado.`,
        detalhe: 'Sem a regra do canal, a casa não promete envio aqui.',
      },
    }
  }
  // Fora da janela o mensagem padrão do WhatsApp é a única saída, e só existe onde o canal
  // tem modelo. Dentro da janela o texto livre resolve, então não se oferece.
  if (!janela.textoLivre) {
    return {
      pode: false,
      ofereceModelo: regra.aceitaModelo,
      janela,
      motivo: motivoForaDaJanela(janela, regra),
    }
  }
  return { pode: true, ofereceModelo: false, janela, motivo: null }
}

// Encerramento automático (rodada 5, "Encerrar" v2, pedido do dono 24/09):
// conversa aberta cuja janela de resposta fechou (sem mensagem do cliente
// além da janela de 24 h do canal) encerra sozinha. Reaproveita a MESMA conta
// que já barra o composer (`estadoDaJanela`) para decidir quem fecha: tom
// "perigo" só existe quando o canal tem janela, já houve mensagem do
// cliente, e o prazo acabou — as três condições que a regra pede, de graça.
export function conversasParaEncerrarPorJanela(conversas, agora, canais) {
  return (conversas ?? [])
    .filter((c) => c.estado !== 'Encerrado' && !c.reabertaNaMao)
    .filter((c) => estadoDaJanela(c, agora, canalPorNome(canais, c.canal)).tom === 'perigo')
    .map((c) => c.id)
}

// Marca do motivo que nenhum caminho de envio fura. Fora da janela sobra o
// mensagem padrão do WhatsApp, conversa encerrada reabre; cadastro bloqueado não tem saída.
export const MOTIVO_BLOQUEIO = 'bloqueio'

// Uma pergunta, uma resposta: "esta conversa pode receber envio?". Quem decide é
// a MESMA função que o composer consulta. Antes o reducer e a barra do composer
// respondiam por conta própria, e mensagem saía para cadastro bloqueado.
export const envioBloqueado = (conversa, agora, canal) =>
  permissaoDeEscrita(conversa, agora, canal).motivo?.acao === MOTIVO_BLOQUEIO
