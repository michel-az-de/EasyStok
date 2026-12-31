// #4174: a nota leva uma chave por texto, guardada com o rascunho. A de `criarChaveDeEnvio` vence em 2 min, e "não vai
// duplicar" viraria mentira: esta só sai com a confirmação, outro texto, outra pessoa ou o prazo do servidor.
import { semConfirmacao } from '../dominio/falha'
import { ENVIO_VENCIDO, mensagemDaFicha } from '../dominio/fichaCliente'

// O servidor esquece a chave em 24 h (IdempotencyMiddleware); a hora de folga é do relógio do aparelho.
const PRAZO_DA_CHAVE_MS = 23 * 3600000

// O `clienteId` é o da primeira tentativa: a chave vale por endereço, e a conversa pode ganhar cadastro no meio. De um
// cadastro para outro, a nota é da pessoa nova. `undefined`: a conversa saiu da lista, ninguém mudou.
export function envioDaNota(anterior, texto, clienteId, gerar = () => crypto.randomUUID()) {
  const outraPessoa = clienteId !== undefined && Boolean(anterior?.clienteId) && anterior.clienteId !== clienteId
  if (anterior?.texto === texto && !outraPessoa) return anterior
  return { texto, clienteId: clienteId ?? null, chave: gerar(), em: Date.now() }
}

// Vencida, a mesma chave gravaria outra nota: nada sai, e a tela manda conferir.
export function exigirChaveNoPrazo(envio) {
  if (envio && Date.now() - envio.em >= PRAZO_DA_CHAVE_MS) throw Object.assign(new Error('A chave da nota venceu.'), { status: 0, codigo: ENVIO_VENCIDO })
}

// A mesma frase nos três lugares; `fora` é a de quem a lê longe da nota, onde "aqui" seria outro lugar. Em andamento
// também pode repetir: a resposta guardada vem depois.
export const falhaDaNota = (erro) => ({ texto: mensagemDaFicha('nota', erro),
  fora: mensagemDaFicha('nota', erro, 'O que você digitou continua na nota.'),
  repetir: erro?.codigo !== ENVIO_VENCIDO && (semConfirmacao(erro) || erro?.codigo === 'IDEMPOTENCY_IN_FLIGHT') })

// A conversa saiu da lista e nada saiu agora. Se este envio já tinha saído antes, a nota pode ter entrado: conferir.
export const falhaSemConversa = (jaTinhaSaido) => falhaDaNota(jaTinhaSaido ? { status: 0, codigo: ENVIO_VENCIDO } : null)

// Chave vencida ou recusada por outro conteúdo não serve mais: a próxima tentativa leva outra.
export const envioQueSobra = (envio, erro) => ([ENVIO_VENCIDO, 'IDEMPOTENCY_PAYLOAD_MISMATCH'].includes(erro?.codigo) ? null : envio)
