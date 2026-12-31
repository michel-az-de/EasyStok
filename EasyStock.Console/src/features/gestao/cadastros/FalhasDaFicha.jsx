import { falhaDeLeitura, saidaDaFalha } from '../../../dominio/falha'
import { AvisoQueRepete } from '../../../componentes/AvisoQueRepete'

// #4168: sem conexão a ficha empilhava uma faixa por leitura. Cada uma relata aqui e a faixa é uma só.
const PARTES = { compras: ['compras', 'As compras'], sugestoes: ['sugestões', 'As sugestões'], pedidos: ['pedidos', 'Os pedidos'] }
const EM_LISTA = new Intl.ListFormat('pt-BR')

export function FalhasDaFicha({ falhas, aoRepetir }) {
  const partes = Object.keys(PARTES).filter((parte) => falhas[parte])
  if (partes.length === 0) return null
  const oQue = partes.length === 1 ? `${PARTES[partes[0]][1]} não carregaram.`
    : `Parte da ficha não carregou: ${EM_LISTA.format(partes.map((parte) => PARTES[parte][0]))}.`
  // O motivo só entra quando vale para todas as partes citadas.
  const frases = new Set(partes.map((parte) => falhaDeLeitura(oQue, falhas[parte].erro)))
  return <AvisoQueRepete texto={frases.size === 1 ? [...frases][0] : oQue} ocupado={partes.some((parte) => falhas[parte].tentando)}
    aoRepetir={partes.some((parte) => saidaDaFalha(falhas[parte].erro) === 'repetir') ? aoRepetir : undefined} />
}
