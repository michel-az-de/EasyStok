// Motivo da passagem para a equipe na fala do balcão (#1761). O EasyStok grava o motivo como o
// sistema escreve e a nota interna com o prefixo
// "escalado para a dona: ". A atendente lia "escalado" no cartão, na faixa e na conversa.
// Puro: recebe o texto gravado, devolve o que a tela mostra.

import { dataHora } from './formato'
import { FRASES_DA_API, ROTULOS } from './rotulos'

// Motivo desconhecido segue como veio, sem o trecho técnico entre parênteses.
export function motivoDeEscalada(motivo) {
  const texto = String(motivo ?? '').trim()
  if (!texto) return null
  return texto.replace(/\s*\([^)]*\)/g, '').replace(/\s{2,}/g, ' ').trim() || null
}

// #2543 (Q13): rótulo curto do chip no cartão da lista para cada motivo fixo que a API grava. Sem
// ele, o chip cortava a frase em 28 letras ("Contato encaminhado à…"). A frase inteira continua na
// barra da conversa. `ferramentas/prova-2543-chip-do-motivo.mjs` confere cada trecho no C#.
const ROTULOS_CURTOS = [
  [FRASES_DA_API.AJUDA_PELA_COMANDA, () => ROTULOS.CHIP_AJUDA_NO_PEDIDO],
  [/^conversa reaberta/i, 'Conversa reaberta'],
  [/^telefone do formulário do site já tem cadastro/i, 'Conferir cadastro'],
  [/^a alteração da comanda gerou um pix novo/i, 'Enviar o Pix novo'],
  [/^a cobrança da alteração da comanda não saiu/i, 'Cobrar a alteração'],
  [/^a alteração da comanda foi aplicada, mas o pedido foi encerrado/i, 'Conferir o pedido'],
  [/^a loja está sem chave pix/i, 'Loja sem chave Pix'],
  [/^link do mercado pago indisponível/i, 'Link não saiu'],
]

export function rotuloCurtoDoMotivo(motivo) {
  const texto = String(motivo ?? '').trim()
  const rotulo = ROTULOS_CURTOS.find(([padrao]) => padrao.test(texto))?.[1]
  return typeof rotulo === 'function' ? rotulo() : rotulo ?? null
}

// `EscalarConversaUseCase.PrefixoMotivo`: a nota que o EasyStok põe na conversa ao passar para a equipe.
const NOTA_DE_ESCALADA = /^escalado para a dona:\s*/i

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
