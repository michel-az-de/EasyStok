import { Botao } from '../../componentes/Botao'
import { quandoFoiEscrito, tituloDoRascunho } from '../../dominio/rascunhoDaAssistente'
import css from './atendimento.module.css'

// #3900: o que a assistente escreveu para esta conversa, acima do campo. Três saídas, todas desfazíveis ou
// revisáveis: Enviar (1 clique), Editar (vai para o campo) e Descartar (com Desfazer). Sem rascunho não há cartão.
export function CartaoRascunhoDaAssistente({ rascunho, agora, aoEnviar, aoEditar, aoDescartar }) {
  const titulo = tituloDoRascunho(rascunho.persona)
  const quando = quandoFoiEscrito(rascunho.em, agora)
  return (
    <section className={css.rascunhoAssistente} aria-label={titulo} data-rascunho-assistente>
      <p className={css.rascunhoCabecalho}>
        <strong>{titulo}</strong>
        {quando && <span className={css.rascunhoQuando}>{quando}</span>}
      </p>
      <p className={css.rascunhoTexto}>{rascunho.texto}</p>
      <div className={css.rascunhoAcoes}>
        <Botao variante="primario" onClick={aoEnviar}>Enviar rascunho</Botao>
        <Botao onClick={aoEditar}>Editar no campo</Botao>
        <Botao variante="texto" onClick={aoDescartar}>Descartar rascunho</Botao>
      </div>
    </section>
  )
}
