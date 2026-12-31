import { useCallback } from 'react'
import { useAviso } from './Aviso'

// Fica atrás de uma janela aberta: precisa durar até a pessoa sair dela.
const DURACAO_MS = 30_000

// #4174: a falha da nota que saiu da vista (outra tela, outra conversa, uma janela por cima) diz de quem é a nota. No aviso
// da sessão, que existe em toda tela: o de cima é só do Atendimento.
export function useAvisoDaNota() {
  const { mostrar } = useAviso()
  return useCallback((nome, falha) => mostrar({ texto: `Nota de ${nome}: ${falha.fora}`, tom: 'erro', duracao: DURACAO_MS }), [mostrar])
}
