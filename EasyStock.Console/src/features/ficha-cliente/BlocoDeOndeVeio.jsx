import { CaminhoDaPessoa } from '../../componentes/CaminhoDaPessoa'
import { caminhoParaMostrar } from '../../dominio/clienteNovo'
import css from './ficha.module.css'

// #3972: de onde a pessoa veio, acima dos blocos do atendimento: o que ela precisa quando é o primeiro contato.
export function BlocoDeOndeVeio({ conversa, conversas }) {
  const caminho = caminhoParaMostrar(conversa, conversas)
  if (!caminho) return null
  return (
    <section className={css.deOndeVeio} aria-label="De onde veio" data-de-onde-veio>
      <h3>De onde veio</h3>
      <p><CaminhoDaPessoa {...caminho} /></p>
    </section>
  )
}
