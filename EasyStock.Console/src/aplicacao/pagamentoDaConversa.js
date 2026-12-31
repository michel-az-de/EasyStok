import { registrarPagamentoManual } from '../infra/api/comandaApi'
import { criarRegistroDePagamento, envioSemConfirmacao, saldoMudou } from './pagamentoDoPedido'

// #4136: o pagamento da conversa. A chave de cada envio fica guardada, sem prazo, até quem chama dizer que a pessoa viu
// ou que o pedido quitou (`visto`): o formulário que ficou aberto não muda quando o pagamento entra, e repetir nele com
// chave nova gravaria o mesmo dinheiro duas vezes. Quem sabe se entrou é a API, que devolve a resposta guardada da chave;
// `jaRegistrado` diz que a pessoa repetiu o que já estava lá, e quem chama avisa, porque pode ser outro pagamento igual. As
// três listas são do módulo: ir à Cozinha e voltar desmonta a conversa, com o envio no ar ou não, e a dúvida continua.
const ESPERA_DO_REENVIO_MS = 2000
const PRAZO_DO_REENVIO_MS = 10_000
const naoVistos = new Map() // pedido, valor e forma → { pedidoId, chave, entrou }: `entrou` é a frase do que já foi registrado
const recados = new Map() // conversa → { texto, visto }: o resultado que chegou sem ninguém na frente dele
const noAr = new Set() // conversas com um pagamento que saiu e ainda não teve o resultado dito

const qualE = ({ pedidoId, valor, metodo }) => JSON.stringify([pedidoId, valor, metodo])

export const pagamentoNoAr = (conversaId) => noAr.has(conversaId)
export function segurarConversa(conversaId, promessa) {
  noAr.add(conversaId)
  return promessa.finally(() => noAr.delete(conversaId))
}

// Um por conversa basta: enquanto ele não é dito, nenhum outro pagamento dela sai.
export const guardarRecado = (conversaId, recado) => { recados.set(conversaId, recado) }

// O que a pessoa precisa ouvir antes de este pagamento sair, e que com isso fica dito: o recado da conversa ou o que entrou neste
// pedido com outro valor ou forma. O igual ao que entrou não precisa: sai com a mesma chave, e a API responde por ele.
export function proximoRecado(conversaId, pagamento) {
  const recado = recados.get(conversaId)
  if (recado) {
    recados.delete(conversaId)
    recado.visto?.()
    return recado.texto
  }
  const igual = qualE(pagamento)
  const outro = [...naoVistos].find(([qual, { pedidoId, entrou }]) => entrou && pedidoId === pagamento.pedidoId && qual !== igual)
  naoVistos.delete(outro?.[0])
  return outro?.[1].entrou
}

// Quem desfez um pagamento do pedido viu o que tinha entrado nele: registrar o certo não pede mais um toque.
export function esquecerOsQueEntraram(pedidoId) {
  for (const [qual, envio] of naoVistos) if (envio.entrou && envio.pedidoId === pedidoId) naoVistos.delete(qual)
}

// `comoEstava` (#4169) é o pedido que a pessoa via. Fica com a chave, porque a mesma chave leva sempre o mesmo corpo: a repetição
// manda o que faltava receber no primeiro envio, e é com ele que se diz o que mudou.
export async function registrarPagamentoDaConversa({ pedidoId, pedido, valor, metodo, comoEstava }) {
  const qual = qualE({ pedidoId, valor, metodo })
  const deAntes = naoVistos.get(qual)
  const este = deAntes ?? { pedidoId, chave: crypto.randomUUID(), comoEstava }
  let repetido = false
  const enviar = (opcoes) => {
    naoVistos.set(qual, este)
    return registrarPagamentoManual(pedidoId, valor, metodo, este.chave,
      { ...opcoes, aReceberVisto: este.comoEstava.aReceberApi, aoRepetir: () => { repetido = true } })
      .catch((erro) => {
        if (saldoMudou(erro.codigo)) naoVistos.delete(qual) // com esta chave nada entrou, nem antes: o próximo toque é outro envio
        throw erro
      })
  }
  // Um reenvio, com a mesma chave, tira a dúvida na hora quando só a resposta se perdeu. Se ele também falhar, vale o primeiro
  // erro: "não registrado" seria mentira, porque o primeiro envio pode ter entrado. Só a recusa pelo saldo prova que não entrou.
  const registrar = () => enviar().catch(async (erro) => {
    if (!envioSemConfirmacao(erro)) {
      if (!deAntes) naoVistos.delete(qual) // recusado de vez: não entrou, e a próxima tentativa é a primeira
      throw erro
    }
    await new Promise((seguir) => setTimeout(seguir, ESPERA_DO_REENVIO_MS))
    return enviar({ prazoMs: PRAZO_DO_REENVIO_MS }).catch((doReenvio) => { throw saldoMudou(doReenvio.codigo) ? doReenvio : erro })
  })
  const chaves = { para: () => este.chave, confirmar: () => {} }
  const resultado = await criarRegistroDePagamento({ registrar, chaves })({ pedidoId, pedido, valor, metodo })
  return {
    ...resultado, jaRegistrado: Boolean(resultado.ok && deAntes && repetido), comoEstava: este.comoEstava,
    visto: () => naoVistos.delete(qual), lembrar: (entrou) => { este.entrou = entrou },
  }
}
