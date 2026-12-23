import { Fragment } from 'react'
import { Icone } from './Icone'
import { Pilula } from './Pilula'
import css from './CaminhoDaPessoa.module.css'

// #3972: desenha a origem (Instagram, Google, anúncio, site direto) e o caminho até a conversa, na ordem em que a pessoa chegou
// (chat do site 12:20 → WhatsApp 12:21). As conversas não se unem: cada canal segue a sua linha na fila. O cabeçalho da conversa
// (`emLinha`, texto corrido) e o bloco "De onde veio" da Ficha desenham a mesma coisa. A seta anda junto do passo que ela
// introduz, num trecho que não quebra: a linha nunca termina numa seta pendurada.
export function CaminhoDaPessoa({ origem, passos, emLinha = false }) {
  const trechos = [
    ...(origem ? [{ chave: 'origem', conteudo: emLinha
      ? <span className={css.passo}>{origem.texto}</span>
      : <Pilula tamanho="inline" tom="neutro" icone={origem.icone}>{origem.texto}</Pilula> }] : []),
    ...passos.map((passo) => ({ chave: passo.chave ?? passo.texto, conteudo: <span className={css.passo}>{passo.texto}</span> })),
  ]
  return trechos.map(({ chave, conteudo }, i) => (
    <Fragment key={chave}>
      {i > 0 ? ' ' : null}
      <span className={css.trecho}>{i > 0 && <Icone nome="arrow-right" tamanho={16} className={css.seta} />}{conteudo}</span>
    </Fragment>
  ))
}
