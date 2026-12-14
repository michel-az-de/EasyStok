import { chamarApi } from './cliente'

export function inferirCadastroDaConversa(conversaId, { sinal, identidadeEsperada } = {}) {
  return chamarApi('/api/atendimento/ia/cadastro', {
    metodo: 'POST', corpo: { conversaId }, sinal, identidadeEsperada,
  })
}
