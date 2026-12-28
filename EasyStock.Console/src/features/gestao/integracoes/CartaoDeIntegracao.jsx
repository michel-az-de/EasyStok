import { Icone } from '../../../componentes/Icone'
import css from './AbaIntegracoes.module.css'

// D-10 (#3959): a casca que os cartões da aba repetiam (a máquina do formulário está em useFormularioDoCartao.js). O iFood migrou primeiro; o Pix
// direto e o CartaoIntegracao entram em PR própria (a revisão pede essa ordem).
export function CartaoDeIntegracao({ nome, icone, pilula, children }) {
  return (
    <li className={css.cartao}>
      {icone && <Icone nome={icone} tamanho={20} className={css.iconeDaLinha} />}
      <div className={css.cabecalho}>
        <strong className={css.nomeProvedor}>{nome}</strong>
        {pilula}
      </div>
      {children}
    </li>
  )
}

// Erro do cartão (D-8): na cor de erro e com ícone, para não parecer o texto de apoio. A cor não informa sozinha.
export function ErroDoCartao({ children }) {
  return <p className={css.erroDoCartao} role="alert"><Icone nome="alerta" tamanho={16} /> {children}</p>
}
