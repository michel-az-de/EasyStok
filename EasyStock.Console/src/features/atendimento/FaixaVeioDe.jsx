import { CaminhoDaPessoa } from '../../componentes/CaminhoDaPessoa'
import { caminhoParaMostrar } from '../../dominio/clienteNovo'
import css from './atendimento.module.css'

// #3972: faixa "Veio de" sob o cabeçalho da conversa.
// Só aparece quando há o que contar: uma origem, ou mais de um canal no caminho.
export function FaixaVeioDe({ conversa, conversas }) {
  const caminho = caminhoParaMostrar(conversa, conversas)
  if (!caminho) return null
  return (
    <p className={css.faixaVeioDe} data-veio-de>
      <strong>Veio de</strong>
      <CaminhoDaPessoa {...caminho} />
    </p>
  )
}
