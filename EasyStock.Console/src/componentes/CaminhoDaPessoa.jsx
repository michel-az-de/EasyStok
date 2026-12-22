import { Fragment } from 'react'
import { Icone } from './Icone'
import { Pilula } from './Pilula'
import css from './CaminhoDaPessoa.module.css'

// #3972: desenha a origem (Instagram, Google, anúncio, site direto) e o caminho até a conversa, na ordem em que a pessoa chegou
// (chat do site 12:20 → WhatsApp 12:21). As conversas não se unem: cada canal segue a sua linha na fila. A faixa "Veio de"
// do cabeçalho e o bloco "De onde veio" da Ficha desenham a mesma coisa.
export function CaminhoDaPessoa({ origem, passos }) {
  return (
    <>
      {origem && (
        <>
          <Pilula tamanho="inline" tom="neutro" icone={origem.icone}>{origem.texto}</Pilula>
          <Icone nome="arrow-right" tamanho={16} className={css.seta} />
        </>
      )}
      {passos.map((passo, i) => (
        <Fragment key={passo.chave ?? passo.texto}>
          {i > 0 && <Icone nome="arrow-right" tamanho={16} className={css.seta} />}
          <span className={css.passo}>{passo.texto}</span>
        </Fragment>
      ))}
    </>
  )
}
