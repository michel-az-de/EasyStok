import { useState } from 'react'
import { perguntaAntesDeFechar } from '../dominio/caixa'

// #4133: fechar o caixa com diferença grande pede um segundo sim, no Caixa do dia e no "Abrir a loja". Par da
// `useConfirmacaoDaAbertura`: `segurar()` diz se parou para perguntar; mudar o valor (`desfazer()`) volta a pedir.
// A pergunta guarda os números de quando abriu: a releitura automática não troca o que ela está lendo, e o sim vale para
// o `esperadoVisto` dela. Se a gaveta mudou no meio, `relerParaFechar` recusa e diz por quê.
export function useConfirmacaoDoFechamento(centavosContados, conferencia, esperadoVisto) {
  const [pergunta, setPergunta] = useState(null)
  return {
    pergunta,
    segurar: () => {
      const nova = perguntaAntesDeFechar(centavosContados, conferencia)
      if (nova) setPergunta({ ...nova, esperadoVisto })
      return Boolean(nova)
    },
    desfazer: () => setPergunta(null),
  }
}
