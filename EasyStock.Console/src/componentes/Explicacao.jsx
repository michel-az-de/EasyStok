import { useContext, useState } from 'react'
import { BotaoIcone } from './BotaoIcone'
import { Popover } from './Popover'
import { NoMenuDoTopo } from './MenuDeAcoes'
import css from './Explicacao.module.css'

// A explicação de um número ou de uma regra, guardada atrás do "?": abre por clique, toque ou teclado.
// `rotulo` diz o que ela explica ("Como contamos"). Aviso que pede ação não é explicação: fica escrito na tela.
export function Explicacao({ rotulo, alinhamento = 'direita', children }) {
  const [aberta, abrir] = useState(false)
  const noMenu = useContext(NoMenuDoTopo)
  if (noMenu) return (
    <div>
      <BotaoIcone rotulo={rotulo} icone="ajuda" aria-expanded={aberta} onClick={() => abrir(!aberta)} />
      {aberta && <div className={css.texto}>{children}</div>}
    </div>
  )
  return (
    <span className={css.ancora}>
      <BotaoIcone rotulo={rotulo} icone="ajuda" aria-expanded={aberta} aria-haspopup="dialog" onClick={() => abrir(!aberta)} />
      {aberta && <Popover rotulo={rotulo} papel="dialog" portal posicao="abaixo" alinhamento={alinhamento} largura={340} aoFechar={() => abrir(false)}>
        <div className={css.texto}>{children}</div>
      </Popover>}
    </span>
  )
}
