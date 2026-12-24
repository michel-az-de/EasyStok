// #4070: a sugestão da Claude em cima do campo. Regra pura: quando pedir, uma vez por fala do cliente, guardada em memória.

// Só com o cliente esperando resposta. O rascunho da assistente (#3900) tem prioridade: nunca dois cartões.
export function chaveDaSugestao({ conversaId, mensagens, pode, temRascunho, ativo }) {
  if (!ativo || !pode || temRascunho || !conversaId) return null
  const ultima = mensagens?.findLast((m) => m.dir !== 'sistema')
  return ultima?.dir === 'in' ? `${conversaId}:${ultima.id}` : null
}

// 503 é a IA fora do ar no servidor: para de pedir por um tempo e volta a tentar sozinha.
export const DESLIGADA_POR_MS = 5 * 60 * 1000

export function criarSugestoes({ pedir, espera = 600, agendar = setTimeout, cancelar = clearTimeout, agora = Date.now }) {
  const guardadas = new Map()
  const ouvintes = new Set()
  let desligadaAte = 0
  const desligada = () => agora() < desligadaAte
  const gravar = (chave, valor) => { guardadas.set(chave, valor); avisarTodos() }

  const avisarTodos = () => ouvintes.forEach((avisar) => avisar())
  // O segundo aviso é para o cartão e o "Sugerir" reaparecerem sem esperar outro redesenho.
  function desligar() {
    desligadaAte = agora() + DESLIGADA_POR_MS
    agendar(avisarTodos, DESLIGADA_POR_MS)
    avisarTodos()
  }
  async function pedirDeNovo(chave, conversaId) {
    if (desligada() || !chave) return
    const anterior = guardadas.get(chave)?.texto ?? null
    const emVoo = { pensando: true, texto: anterior }
    gravar(chave, emVoo)
    let texto = null
    try { texto = (await pedir(conversaId))?.texto?.trim() || null } catch (erro) { if (erro?.status === 503) desligar() }
    // Descartada enquanto pedia: a resposta que chega depois não traz o cartão de volta.
    if (guardadas.get(chave) === emVoo) gravar(chave, { pensando: false, texto: texto ?? anterior })
  }

  return {
    assinar: (avisar) => { ouvintes.add(avisar); return () => ouvintes.delete(avisar) },
    ver: (chave) => (!desligada() && guardadas.get(chave)) || null,
    // Espera a atendente parar na conversa; devolve como desistir.
    observar(chave, conversaId) {
      if (!chave || desligada() || guardadas.has(chave)) return () => {}
      const espero = agendar(() => pedirDeNovo(chave, conversaId), espera)
      return () => cancelar(espero)
    },
    outra: pedirDeNovo,
    ligada: () => !desligada(),
    async avulsa(conversaId, para) {
      try { return (await pedir(conversaId, para))?.texto?.trim() || null } catch (erro) {
        if (erro?.status === 503) desligar()
        return null
      }
    },
    dispensar: (chave) => gravar(chave, { pensando: false, texto: null }),
  }
}
