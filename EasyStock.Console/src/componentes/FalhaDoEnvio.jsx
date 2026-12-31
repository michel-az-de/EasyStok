import { AvisoQueRepete } from './AvisoQueRepete'

// #4174: a falha ao lado do campo. A promessa de não duplicar vale para o texto enviado; com outro, a faixa sai.
export function FalhaDoEnvio({ falha, enviado, digitado, classeDoTexto, ref, ...faixa }) {
  if (!falha.repetir) return <p ref={ref} className={classeDoTexto} role="alert">{falha.texto}</p>
  return enviado === digitado.trim() ? <AvisoQueRepete ref={ref} texto={falha.texto} {...faixa} /> : null
}
