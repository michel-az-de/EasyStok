// #4070: a sugestão da Claude em cima do campo. Regra pura: quando pedir, uma vez por fala do cliente, guardada em memória.

// Só com o cliente esperando resposta. O rascunho da assistente (#3900) tem prioridade: nunca dois cartões.
export function chaveDaSugestao({ conversaId, mensagens, pode, temRascunho, ativo }) {
  if (!ativo || !pode || temRascunho || !conversaId) return null
  const ultima = mensagens?.findLast((m) => m.dir !== 'sistema')
  return ultima?.dir === 'in' ? `${conversaId}:${ultima.id}` : null
}

export function criarSugestoes({ pedir, espera = 600, agendar = setTimeout, cancelar = clearTimeout }) {
  const guardadas = new Map()
  const ouvintes = new Set()
  let desligada = false // 503: IA desligada no servidor, vale até recarregar a página
  const gravar = (chave, valor) => { guardadas.set(chave, valor); ouvintes.forEach((avisar) => avisar()) }

  async function pedirDeNovo(chave, conversaId) {
    if (desligada || !chave) return
    const anterior = guardadas.get(chave)?.texto ?? null
    const emVoo = { pensando: true, texto: anterior }
    gravar(chave, emVoo)
    let texto = null
    try { texto = (await pedir(conversaId))?.texto?.trim() || null } catch (erro) { if (erro?.status === 503) desligada = true }
    // Descartada enquanto pedia: a resposta que chega depois não traz o cartão de volta.
    if (guardadas.get(chave) === emVoo) gravar(chave, { pensando: false, texto: texto ?? anterior })
  }

  return {
    assinar: (avisar) => { ouvintes.add(avisar); return () => ouvintes.delete(avisar) },
    ver: (chave) => (!desligada && guardadas.get(chave)) || null,
    // Espera a atendente parar na conversa; devolve como desistir.
    observar(chave, conversaId) {
      if (!chave || desligada || guardadas.has(chave)) return () => {}
      const espero = agendar(() => pedirDeNovo(chave, conversaId), espera)
      return () => cancelar(espero)
    },
    outra: pedirDeNovo,
    ligada: () => !desligada,
    async avulsa(conversaId, para) {
      try { return (await pedir(conversaId, para))?.texto?.trim() || null } catch (erro) {
        if (erro?.status === 503) { desligada = true; ouvintes.forEach((avisar) => avisar()) }
        return null
      }
    },
    dispensar: (chave) => gravar(chave, { pensando: false, texto: null }),
  }
}
