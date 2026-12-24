import { Botao } from '../../componentes/Botao'
import { BotaoIcone } from '../../componentes/BotaoIcone'
import { Icone } from '../../componentes/Icone'
import css from './sugestaoDaClaude.module.css'

// #4070: a sugestão colada no topo do campo. "Usar" só escreve no campo; quem envia é a atendente.
export function CartaoSugestaoDaClaude({ sugestao, campoVazio, aoUsar }) {
  const { texto, pensando, outra, dispensar } = sugestao
  if (!texto) {
    return <p className={`${css.cartao} ${css.pensando}`} role="status" data-sugestao><Icone nome="sparkles" className={css.marca} /> Pensando numa resposta</p>
  }
  return (
    <section className={css.cartao} aria-label="Sugestão da Claude" data-sugestao aria-busy={pensando}>
      <Icone nome="sparkles" className={css.marca} />
      <div className={css.corpo}>
        <p className={css.titulo}>{pensando ? 'Pensando numa resposta' : 'Sugestão da Claude'}</p>
        <p className={css.texto}>{texto}</p>
      </div>
      <div className={css.acoes}>
        <Botao variante="primario" className={css.usar} disabled={pensando} onClick={aoUsar} aria-keyshortcuts={campoVazio ? 'Tab' : undefined}>
          Usar{campoVazio && <kbd className={css.tecla} aria-hidden="true">Tab</kbd>}
        </Botao>
        <Botao variante="texto" disabled={pensando} onClick={outra}>Outra</Botao>
        <BotaoIcone rotulo="Descartar sugestão" dica="Descartar" atalho={campoVazio ? 'Esc' : undefined} icone="x" onClick={dispensar} />
      </div>
    </section>
  )
}
