import { Icone } from './Icone'
import { Pilula } from './Pilula'
import css from './CaminhoDaPessoa.module.css'

// #3972: desenha a origem (Instagram, Google, anúncio, site direto) e o caminho até a conversa, na ordem em que a pessoa chegou
// (chat do site 12:20 → WhatsApp 12:21). As conversas não se unem: cada canal segue a sua linha na fila. A segunda linha do
// cabeçalho (`emLinha`) e o bloco "De onde veio" da Ficha desenham o mesmo caminho.
// #4003: a seta mora DENTRO da etapa, antes do texto: quando a linha quebra, ela vai junto com o passo que anuncia e nunca
// termina uma linha. `conversaAtual` (id da conversa aberta) põe em negrito o passo dela; sem ele, `canalAtual` põe o passo do canal.
// Leitor de tela: texto só para ele devolve "Veio de" (em linha) e o ", depois " antes de cada seta.
export function CaminhoDaPessoa({ origem, passos, emLinha = false, canalAtual, conversaAtual }) {
  const etapa = emLinha ? `${css.etapa} ${css.emLinha}` : css.etapa
  return (
    <>
      {emLinha && <span className="sr">Veio de </span>}
      {origem && (emLinha
        ? <span className={etapa}><Icone nome={origem.icone} tamanho={16} /> {origem.texto}</span>
        : <span className={etapa}><Pilula tamanho="inline" tom="neutro" icone={origem.icone}>{origem.texto}</Pilula></span>)}
      {passos.map((passo, i) => {
        const atual = conversaAtual === undefined ? passo.canal && passo.canal === canalAtual : passo.chave === conversaAtual
        const Texto = atual ? 'strong' : 'span'
        return (
          <span key={passo.chave ?? passo.texto} className={etapa}>
            {(origem || i > 0) && <><span className="sr">, depois </span><Icone nome="arrow-right" tamanho={16} className={css.seta} /></>}
            <Texto className={css.passo}>{passo.texto}</Texto>
          </span>
        )
      })}
    </>
  )
}
