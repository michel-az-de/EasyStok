import { useLayoutEffect, useRef, useState } from 'react'
import { Tooltip } from './Tooltip'
import css from './NomeDoContato.module.css'

// #2258 (auditoria de UX, T4 e T5): o nome do contato com a cápsula que explica o que falta nele
// ("Completar nome", "Sem nome", "#6"). Recebe o que `apresentacaoDoNome` (dominio/nomeDoContato.js)
// devolve. Com largura, mostra o nome inteiro; sem ela, a forma curta ("Thais R."), nunca o corte
// no meio da palavra. O nome inteiro segue na dica (Tooltip) e no texto do leitor de tela.
//
// A largura não se decide só com CSS: o nome inteiro é medido (`scrollWidth` contra `clientWidth`)
// no layout e de novo quando o contêiner muda de tamanho, e o resultado vai direto para o
// `data-abreviado` do elemento, sem renderizar de novo.

function useAbreviacao(ativo, completo, curto, fixo) {
  const raiz = useRef(null)
  const [abreviado, setAbreviado] = useState(false)
  useLayoutEffect(() => {
    const elemento = raiz.current
    if (!elemento) return undefined
    // #2258 (banca a11y): sem forma curta não há o que abreviar; o atributo de outra conversa não fica.
    if (fixo) return undefined
    if (!ativo) { elemento.removeAttribute('data-abreviado'); return undefined }
    const medir = () => {
      const inteiro = elemento.firstElementChild
      elemento.setAttribute('data-abreviado', 'false')
      const corta = Boolean(inteiro && inteiro.scrollWidth > inteiro.clientWidth)
      if (corta) elemento.setAttribute('data-abreviado', 'true')
      setAbreviado(corta)
    }
    medir()
    if (typeof ResizeObserver === 'undefined') return undefined
    const observador = new ResizeObserver(medir)
    observador.observe(elemento.parentElement ?? elemento)
    return () => observador.disconnect()
  }, [ativo, completo, curto, fixo])
  return [raiz, ativo && (fixo || abreviado)]
}

// #3386 (r6, H4): `forma="curta"` é a regra única da fila: a forma curta em toda largura, sem medir. O nome inteiro segue
// na dica e no texto do leitor de tela. O padrão (`auto`) é o de sempre.
export function NomeDoContato({ completo, curto, capsula, titulo, complemento = null, aoCompletar, forma = 'auto' }) {
  const temCurto = Boolean(curto) && curto !== completo
  const fixo = temCurto && forma === 'curta'
  const [raiz, abreviado] = useAbreviacao(temCurto, completo, curto, fixo)
  const comAcao = capsula?.acao === 'completar-nome' && typeof aoCompletar === 'function'
  const classeDaCapsula = capsula ? `${css.capsula} ${css[`capsula_${capsula.tom}`] ?? css.capsula_neutro}` : ''
  // #4003: o nome inteiro vai na dica (Tooltip) só quando a forma curta está na tela; inteiro, o texto já aparece.
  // O Tooltip fica sempre no lugar (sem `texto` ele não faz nada), para o elemento medido não remontar.
  const nome = (
    <span ref={raiz} className={css.nome} data-abreviado={fixo ? 'true' : undefined}>
      <span className={css.completo}>{completo}</span>
      {temCurto && <span className={css.curto} aria-hidden="true">{curto}</span>}
      {complemento && <span className={css.complemento}>{complemento}</span>}
      {capsula && (comAcao
        ? <button type="button" className={classeDaCapsula} onClick={aoCompletar}>{capsula.texto}</button>
        : <span className={classeDaCapsula}>{capsula.texto}</span>)}
    </span>
  )
  return <Tooltip texto={abreviado ? (titulo ?? completo) : undefined}>{nome}</Tooltip>
}
