import { Icone } from './Icone'
import css from './Linhas.module.css'

// Lista de linhas do Console: ícone, nome, apoio e ações à direita, com divisor de 1 px e sem caixa em volta.
// `colunas` reparte as linhas em colunas quando a tela é larga, para a lista curta usar a largura (#3491).
export function Linhas({ colunas = false, className, children, ...resto }) {
  return <ul className={[css.linhas, colunas ? css.colunas : '', className].filter(Boolean).join(' ')} {...resto}>{children}</ul>
}

// `nivel` é a tag do nome; dentro de uma seção com título próprio, 'h3'. `children` é o que mora dentro da linha, embaixo do nome.
export function Linha({ icone, titulo, apoio, acoes, nivel: Nome = 'h2', className, children, ...resto }) {
  return (
    <li className={[css.linha, className].filter(Boolean).join(' ')} {...resto}>
      {icone && <Icone nome={icone} tamanho={20} className={css.icone} />}
      <div className={css.nomes}><Nome>{titulo}</Nome>{apoio && <span>{apoio}</span>}</div>
      {acoes && <div className={css.acoes}>{acoes}</div>}
      {children && <div className={css.dentro}>{children}</div>}
    </li>
  )
}
