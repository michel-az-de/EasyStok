// Motivo da passagem para a equipe na fala do balcão (#1761). O EasyStok grava o motivo como o
// sistema escreve ("agente desligado (LLM indisponível)") e a nota interna com o prefixo
// "escalado para a dona: ". A atendente lia "LLM" e "escalado" no cartão, na faixa e na conversa.
// Puro: recebe o texto gravado, devolve o que a tela mostra.

import { dataHora } from './formato'
import { FRASES_DA_API, ROTULOS } from './rotulos'

export const AUTOMATICO_DESLIGADO = 'o Assistente está desligado'

const MOTIVOS_CONHECIDOS = [
  [/^agente desligado/i, AUTOMATICO_DESLIGADO],
  [/^atendimento automático desligado/i, AUTOMATICO_DESLIGADO],
]

// #3339 (R2I-08): a guarda barrou a resposta e o parêntese traz a categoria ("valor R$ 45,00 sem origem em
// ferramenta"). Ela sai do parêntese para os dois pontos, para o chip ler o porquê.
const RESPOSTA_BARRADA = /^resposta do agente barrada \(([^)]*)\)(.*)$/i

// Motivo desconhecido segue como veio, sem o trecho técnico entre parênteses.
export function motivoDeEscalada(motivo) {
  const texto = String(motivo ?? '').trim()
  if (!texto) return null
  const conhecido = MOTIVOS_CONHECIDOS.find(([padrao]) => padrao.test(texto))
  if (conhecido) return conhecido[1]
  const barrada = RESPOSTA_BARRADA.exec(texto)
  if (barrada) return `resposta do Assistente barrada: ${barrada[1].trim()}${barrada[2]}`.replace(/\s{2,}/g, ' ').trim()
  return texto.replace(/\s*\([^)]*\)/g, '').replace(/\s{2,}/g, ' ').trim() || null
}

// #2543 (Q13): rótulo curto do chip no cartão da lista para cada motivo fixo que a API grava. Sem
// ele, o chip cortava a frase em 28 letras ("Contato encaminhado à…"). A frase inteira continua na
// barra da conversa. `ferramentas/prova-2543-chip-do-motivo.mjs` confere cada trecho no C#.
const ROTULOS_CURTOS = [
  // #3339: o motivo da guarda, um rótulo por categoria. Cada padrão casa com o texto que `RESPOSTA_BARRADA` gera.
  [/^resposta do assistente barrada: valor /i, 'Valor sem origem'],
  [/^resposta do assistente barrada: link /i, 'Link sem origem'],
  [/^resposta do assistente barrada: afirma situação/i, 'Situação não confirmada'],
  [/^resposta do assistente barrada: afirma pagamento/i, 'Pagamento não confirmado'],
  [/^resposta do assistente barrada: afirma frete/i, 'Frete não confirmado'],
  [/^resposta do assistente barrada: promete frete grátis/i, 'Desconto sem aval'],
  [/^resposta do assistente barrada: promete encaminhamento/i, 'Encaminhamento não feito'],
  [/^resposta do assistente barrada: texto com chamada/i, 'Texto de ferramenta'],
  [/^resposta do assistente barrada: ferramenta falhou/i, 'Ferramenta falhou'],
  [/^(contato )?encaminhado à responsável/i, 'Com a responsável'],
  [/^contato da equipe/i, 'Contato da equipe'],
  [/^o robô respondeu \d+ vezes/i, 'Limite de respostas'],
  [/^o assistente falhou ao responder|^o agente não conseguiu responder/i, 'Assistente falhou'],
  [/^o agente não produziu resposta/i, 'Assistente sem resposta'],
  [/^o modelo recusou responder/i, 'Modelo recusou'],
  [/^resposta do (agente|assistente) barrada/i, 'Resposta para conferir'],
  [/^o agente atingiu o limite/i, 'Assistente não concluiu'],
  [/^o menu de janelas não saiu/i, 'Menu não enviado'],
  [/^o canal \S+ não tem agente/i, 'Canal sem Assistente'],
  [/^cliente avaliou o pedido como negativo/i, 'Avaliação negativa'],
  [/^botão de avaliação/i, 'Avaliação a conferir'],
  [/^cliente confirmou o endereço/i, 'Endereço não gravado'],
  [FRASES_DA_API.AJUDA_PELA_COMANDA, () => ROTULOS.CHIP_AJUDA_NO_PEDIDO],
  [/^conversa reaberta/i, 'Conversa reaberta'],
  [/^cota mensal de tokens do assistente esgotada/i, 'Cota do mês esgotada'],
  [/^telefone do formulário do site já tem cadastro/i, 'Conferir cadastro'],
  [/^cliente pediu outro pedido com um pedido em andamento/i, 'Outro pedido em andamento'],
  [/^pedido lançado pela equipe/i, 'Pedido lançado pela equipe'],
]

export function rotuloCurtoDoMotivo(motivo) {
  const texto = String(motivo ?? '').trim()
  const rotulo = ROTULOS_CURTOS.find(([padrao]) => padrao.test(texto))?.[1]
  return typeof rotulo === 'function' ? rotulo() : rotulo ?? null
}

// `EscalarConversaUseCase.PrefixoMotivo`: a nota que o EasyStok põe na conversa ao passar para a equipe.
const NOTA_DE_ESCALADA = /^escalado para a dona:\s*/i

// #1761 (L6): com o automático desligado na loja, "Devolver ao automático" promete o que não
// acontece. O Console não lê essa chave da loja no EasyStok; o sinal que ele tem é o motivo da
// passagem, que some quando alguém assume ou troca quando a conversa é reaberta, e a nota que o
// EasyStok deixou na conversa. Vale a nota de passagem mais recente.
export function automaticoDesligadoNaConversa(conversa) {
  if (conversa?.passagem?.motivo === AUTOMATICO_DESLIGADO) return true
  const mensagens = conversa?.mensagens ?? []
  const indice = mensagens.findLastIndex((m) => m.dir === 'sistema' && m.texto?.startsWith('Passou para você'))
  if (indice < 0 || mensagens[indice].texto !== `Passou para você: ${AUTOMATICO_DESLIGADO}`) return false
  // Se o automático respondeu depois da nota, a loja o religou: o sinal antigo não vale mais.
  return !mensagens.slice(indice + 1).some((m) => m.origemAutomatica === 'agente')
}

export function notaDeSistema(texto) {
  const cru = String(texto ?? '')
  if (!NOTA_DE_ESCALADA.test(cru)) return cru
  const motivo = motivoDeEscalada(cru.replace(NOTA_DE_ESCALADA, ''))
  return motivo ? `Passou para você: ${motivo}` : 'Passou para você'
}

// Só a nota interna reconhecida pela tradução usa este formato. O histórico gravado fica intacto.
export function notaDeReabertura(texto) {
  const partes = /^(Conversa reaberta por .+\. Encerramento anterior: )(\d{2})\/(\d{2})\/(\d{4}) (\d{2}):(\d{2}):(\d{2}) UTC\.$/.exec(texto)
  if (!partes) return texto
  const [, prefixo, dia, mes, ano, hora, minuto, segundo] = partes
  const iso = `${ano}-${mes}-${dia}T${hora}:${minuto}:${segundo}.000Z`
  const data = new Date(iso)
  // Date aceita alguns dias inexistentes por transbordo (31/02). Não reinterpretar esses registros.
  if (Number.isNaN(data.getTime()) || data.toISOString() !== iso) return texto
  return `${prefixo}${dataHora(data)} (horário da loja).`
}
