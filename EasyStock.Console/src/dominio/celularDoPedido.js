// #2930: o celular que a equipe digita no Novo pedido de cliente sem telefone. A API confere de novo e grava no cadastro;
// aqui só se evita a ida e volta com o número que nunca passaria (fixo, sem DDD).
import { partesDoTelefone, semZeroNemDdi } from './cadastros.js'
import { mascaraTelefone } from './formato.js'
import { CELULAR_BR } from './validacaoDoCadastro.js'

const nacional = (texto) => semZeroNemDdi(String(texto ?? '').replace(/\D/g, ''))
// #4133: segue para a API sem o zero antes do DDD; ela o aceita, mas gravaria o número como veio.
export const celularParaEnviar = (texto) => mascaraTelefone(nacional(texto))

export function erroDoCelular(texto) {
  const digitos = nacional(texto)
  if (!digitos) return 'Digite o celular com DDD.'
  // #4133: sem o "+", o DDI de outro país passaria por DDD, e o pedido abriria com um desconhecido.
  if (partesDoTelefone(texto).deFora) return 'Este número não é do Brasil. Digite um celular do Brasil com DDD.'
  if (digitos.length < 10) return 'Falta o DDD: digite o celular com DDD, como (11) 98888-7777.'
  // #3155: a mesma regra da API (`NormalizadorTelefone.EhCelularBr`): DDD de 1 a 9, 9 e depois 6 a 9 (Anatel).
  if (!CELULAR_BR.test(digitos)) return 'Este número não é de celular. O pedido segue pelo WhatsApp: digite um celular com DDD.'
  return null
}
