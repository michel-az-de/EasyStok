import { useEffect, useRef } from 'react'
import { Botao } from './Botao'
import css from './ConfirmarDescarte.module.css'

// #1769: fechar com X ou Esc o modal de lançamento do caixa, o de nova conta ou o editor da receita
// perdia o que foi digitado sem pergunta. A pergunta aparece dentro do próprio modal, como a do
// editor do prato ("Descartar as alterações deste prato?"), e recebe o foco.
export function ConfirmarDescarte({ aoContinuar, aoDescartar }) {
  const caixa = useRef(null)
  useEffect(() => { caixa.current?.focus() }, [])
  return (
    <div className={css.caixa} role="alert" ref={caixa} tabIndex={-1}>
      <strong>Descartar o que você digitou?</strong>
      <p>O que ainda não foi salvo será perdido.</p>
      <div className={css.acoes}>
        <Botao onClick={aoContinuar}>Continuar editando</Botao>
        <Botao variante="texto" onClick={aoDescartar}>Descartar</Botao>
      </div>
    </div>
  )
}
