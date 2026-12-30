import { registrarPagamentoManual } from '../infra/api/comandaApi'
import { criarRegistroDePagamento, envioSemConfirmacao } from './pagamentoDoPedido'

// #4136: o pagamento da conversa. A chave de cada envio fica guardada, sem prazo, até quem chama dizer que a pessoa viu
// (`visto`): o formulário que ficou aberto não muda quando o pagamento entra, e repetir nele com chave nova gravaria o
// mesmo dinheiro duas vezes. Quem sabe se entrou é a API, que devolve a resposta guardada da chave; `jaRegistrado` diz que
// a pessoa repetiu o que já estava lá, e quem chama avisa, porque pode ser outro pagamento igual. As duas listas são do
// módulo: ir à Cozinha e voltar desmonta a conversa, com o envio no ar ou não, e a dúvida continua.
const ESPERA_DO_REENVIO_MS = 2000
const PRAZO_DO_REENVIO_MS = 10_000
const naoVistos = new Map() // pedido, valor e forma → chave do envio
let recados = [] // { conversaId, texto, visto }: o resultado que chegou sem ninguém na frente dele

export const guardarRecado = (recado) => { recados.push(recado) }

// O recado mais antigo da conversa, que com isso fica dito.
export function proximoRecado(conversaId) {
  const recado = recados.find((r) => r.conversaId === conversaId)
  recados = recados.filter((r) => r !== recado)
  recado?.visto?.()
  return recado?.texto
}

export async function registrarPagamentoDaConversa({ pedidoId, pedido, valor, metodo }) {
  const qual = JSON.stringify([pedidoId, valor, metodo])
  const deAntes = naoVistos.get(qual)
  const chave = deAntes ?? crypto.randomUUID()
  let repetido = false
  const enviar = (opcoes) => {
    naoVistos.set(qual, chave)
    return registrarPagamentoManual(pedidoId, valor, metodo, chave, { ...opcoes, aoRepetir: () => { repetido = true } })
  }
  // Um reenvio, com a mesma chave, tira a dúvida na hora quando só a resposta se perdeu. Se ele também falhar, por
  // qualquer motivo, vale o primeiro erro: "não registrado" seria mentira, porque o primeiro envio pode ter entrado.
  const registrar = () => enviar().catch(async (erro) => {
    if (!envioSemConfirmacao(erro)) {
      if (!deAntes) naoVistos.delete(qual) // recusado de vez: não entrou, e a próxima tentativa é a primeira
      throw erro
    }
    await new Promise((seguir) => setTimeout(seguir, ESPERA_DO_REENVIO_MS))
    return enviar({ prazoMs: PRAZO_DO_REENVIO_MS }).catch(() => { throw erro })
  })
  const chaves = { para: () => chave, confirmar: () => {} }
  const resultado = await criarRegistroDePagamento({ registrar, chaves })({ pedidoId, pedido, valor, metodo })
  return { ...resultado, jaRegistrado: Boolean(resultado.ok && deAntes && repetido), visto: () => naoVistos.delete(qual) }
}
