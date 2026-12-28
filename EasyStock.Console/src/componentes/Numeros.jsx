import css from './Numeros.module.css'

// Os números de uma tela, lado a lado e sem caixa: rótulo pequeno, valor e, se preciso, uma linha de apoio.
// `tom` (perigo, atencao, sucesso) pinta só o valor; o que fazer com ele vai escrito no apoio.
export function Numeros({ className, children, ...resto }) {
  return <dl className={[css.numeros, className].filter(Boolean).join(' ')} {...resto}>{children}</dl>
}

export function Numero({ rotulo, valor, apoio, tom, className, children, ...resto }) {
  return (
    <div className={[css.numero, className].filter(Boolean).join(' ')} {...resto}>
      <dt>{rotulo}</dt>
      <dd><strong className={tom && css[tom]}>{valor}</strong>{apoio && <small>{apoio}</small>}{children}</dd>
    </div>
  )
}
