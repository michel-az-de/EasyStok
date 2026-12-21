// #3900: o rascunho que a assistente deixa na conversa (modo sombra). Regras puras; a leitura e o envio moram na aplicação.

// Sem persona o cartão ainda diz de quem é.
export const tituloDoRascunho = (persona) => `Rascunho da ${String(persona ?? '').trim() || 'assistente'}`

// Texto nulo ou em branco é "não há rascunho para mostrar": o servidor já esconde o velho, aqui só se confere.
export function rascunhoDaApi(dados) {
  const texto = typeof dados?.texto === 'string' ? dados.texto : ''
  if (!texto.trim()) return null
  return { texto, em: dados.em ?? null, persona: dados.persona ?? null }
}

// "há 5 min", "há 2 h", "há 1 d"; sem data válida não diz nada em vez de inventar.
export function quandoFoiEscrito(iso, agora) {
  const instante = iso ? new Date(iso).getTime() : NaN
  if (Number.isNaN(instante)) return null
  const minutos = Math.max(0, Math.floor((agora - instante) / 60000))
  if (minutos < 1) return 'agora'
  if (minutos < 60) return `há ${minutos} min`
  const horas = Math.floor(minutos / 60)
  if (horas < 24) return `há ${horas} h`
  return `há ${Math.floor(horas / 24)} d`
}

// A assistente grava o rascunho depois da mensagem do cliente: enquanto a última for dele, vale a pena reler.
export const ultimaMensagemEDoCliente = (mensagens) => mensagens?.at(-1)?.dir === 'in'
