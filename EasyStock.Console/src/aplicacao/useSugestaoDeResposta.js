import { useEffect, useSyncExternalStore } from 'react'
import { chaveDaSugestao, criarSugestoes } from '../dominio/sugestaoDeResposta'
import { sugerirResposta } from '../infra/api/conversasApi'

// #4070: uma loja só para a página inteira, para trocar de conversa ou de tela não pedir de novo.
const loja = criarSugestoes({ pedir: (conversaId, para = 'resposta') => sugerirResposta(conversaId, para) })

export function useSugestaoDeResposta({ conversaId, mensagens, pode, temRascunho, ativo }) {
  const chave = chaveDaSugestao({ conversaId, mensagens, pode, temRascunho, ativo })
  const estado = useSyncExternalStore(loja.assinar, () => loja.ver(chave))
  // #4070: assina a pausa do 503, para a conversa aberta durante ela ganhar sugestão quando a IA volta.
  const ligada = useSyncExternalStore(loja.assinar, loja.ligada)
  useEffect(() => loja.observar(chave, conversaId), [chave, conversaId, ligada])
  if (!estado || (!estado.pensando && !estado.texto)) return null
  return { ...estado, outra: () => loja.outra(chave, conversaId), dispensar: () => loja.dispensar(chave) }
}

// #4070: o "Sugerir" da nota usa a mesma loja, para o 503 desligar os dois.
export function useSugestaoDeNota() {
  const disponivel = useSyncExternalStore(loja.assinar, loja.ligada)
  return { disponivel, pedir: (conversaId) => loja.avulsa(conversaId, 'nota') }
}
