import { Botao } from '../../../componentes/Botao'
import { falhaDeLeitura, saidaDaFalha } from '../../../dominio/falha'
import css from './cadastros.module.css'

// #4168: sem conexão a ficha empilhava uma faixa por leitura. Cada uma relata aqui e a faixa é uma só.
const PARTES = { compras: ['compras', 'As compras'], sugestoes: ['sugestões', 'As sugestões'], pedidos: ['pedidos', 'Os pedidos'] }
const EM_LISTA = new Intl.ListFormat('pt-BR')

export function FalhasDaFicha({ falhas, aoRepetir }) {
  const partes = Object.keys(PARTES).filter((parte) => falhas[parte])
  if (partes.length === 0) return null
  const oQue = partes.length === 1 ? `${PARTES[partes[0]][1]} não carregaram.`
    : `Parte da ficha não carregou: ${EM_LISTA.format(partes.map((parte) => PARTES[parte][0]))}.`
  return <div tabIndex={-1} className={`${css.erro} ${css.avisoDoEditor} ${css.erroComBotao}`} role="alert">
    <p>{falhaDeLeitura(oQue, falhas[partes[0]].erro)}</p>
    {partes.some((parte) => saidaDaFalha(falhas[parte].erro) === 'repetir')
      && <Botao disabled={partes.some((parte) => falhas[parte].tentando)} onClick={(evento) => { evento.currentTarget.parentElement.focus(); aoRepetir() }}>Tentar de novo</Botao>}
  </div>
}
