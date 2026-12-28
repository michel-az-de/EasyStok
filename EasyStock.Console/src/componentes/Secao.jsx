import { useId } from 'react'
import css from './Secao.module.css'

// Um pedaço de tela com nome: título pequeno, contagem ao lado, ações à direita e o conteúdo embaixo, sem caixa.
// O título da tela não é daqui: ele mora na barra (TopoDaTela).
export function Secao({ titulo, contagem, apoio, acoes, nivel: Nome = 'h2', className, children, ...resto }) {
  const id = useId()
  return (
    <section className={[css.secao, className].filter(Boolean).join(' ')} aria-labelledby={id} {...resto}>
      <header className={css.topo}>
        <div className={css.nomes}>
          <Nome id={id}>{titulo}</Nome>
          {contagem != null && <span>{contagem}</span>}
          {apoio && <p>{apoio}</p>}
        </div>
        {acoes && <div className={css.acoes}>{acoes}</div>}
      </header>
      {children}
    </section>
  )
}
