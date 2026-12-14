import css from './selosDeVariaveis.module.css'

export function SelosDeVariaveis({ variaveis }) {
  return (
    <ul className={css.variaveis} aria-label="Variáveis que o texto aceita">
      {variaveis.map((v) => (
        <li key={v.chave}><span className={css.selo}>{`{${v.chave}}`}</span> {v.descricao}</li>
      ))}
    </ul>
  )
}

