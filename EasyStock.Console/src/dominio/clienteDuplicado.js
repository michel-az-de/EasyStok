// #2495 (S5, B6): aviso de cliente duplicado. A busca da API acha por "contém"; aqui só conta quem tem os
// mesmos dígitos, sem o código do Brasil nem o zero antes do DDD.
import { semZeroNemDdi } from './cadastros.js'

const MINIMO = { telefone: 8, documento: 11 }

export function digitosParaComparar(campo, valor) {
  const digitos = String(valor ?? '').replace(/\D/g, '')
  return campo === 'telefone' ? semZeroNemDdi(digitos) : digitos
}

export function termoDeDuplicado(campo, valor) {
  const digitos = digitosParaComparar(campo, valor)
  return MINIMO[campo] && digitos.length >= MINIMO[campo] ? digitos : null
}

export function duplicadosDoCliente(campo, valor, itens, idProprio) {
  const alvo = termoDeDuplicado(campo, valor)
  if (!alvo) return []
  return (itens ?? []).filter(c => c.id !== idProprio && digitosParaComparar(campo, c[campo]) === alvo)
}

export const avisoDeDuplicado = (campo, cliente) => `Já existe ${cliente?.nome?.trim() || 'um cadastro sem nome'} com este ${campo}.`
// #4133: na edição a API recusa o telefone repetido só com a frase (400, código genérico de validação), sem dizer de quem é.
export const recusaDeTelefoneRepetido = (erro) => erro?.status === 400 && /outro cliente com este telefone/i.test(erro.message ?? '')
