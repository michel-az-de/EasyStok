// #2232 (banca UX, L8): hora da última mensagem na lista de conversas, no formato de app de
// mensagem: "21:48" no dia da loja, "agora" ou "2 min" na última hora, "ontem" e "20/12" antes (#4068). Substitui a
// duração ("9 d", "23 h 50"), que obrigava a fazer conta. Puro; o dia é o da loja (FUSO).

import { diasDeCalendarioEntre, horaCurta, partesNoFuso } from './formato'

export function horaDaLista(iso, agora) {
  const ms = new Date(iso).getTime()
  if (!Number.isFinite(ms)) return ''
  const dias = diasDeCalendarioEntre(ms, agora)
  const minutos = Math.floor((agora - ms) / 60000)
  if (minutos < 1) return 'agora'
  if (minutos < 60) return `${minutos} min`
  if (dias <= 0) return horaCurta(ms)
  if (dias === 1) return 'ontem'
  const { dia, mes, ano } = partesNoFuso(ms)
  const curta = `${String(dia).padStart(2, '0')}/${String(mes).padStart(2, '0')}`
  return ano === partesNoFuso(agora).ano ? curta : `${curta}/${ano}`
}
