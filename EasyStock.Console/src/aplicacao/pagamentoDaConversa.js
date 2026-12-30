import { registrarPagamentoManual } from '../infra/api/comandaApi'
import { criarRegistroDePagamento, semConfirmacaoDaRede } from './pagamentoDoPedido'

// #4136: o pagamento da conversa. A chave de um envio sem resposta fica guardada até dar certo, sem prazo: o formulário
// que ficou aberto não muda quando o pagamento entra, e repetir nele com chave nova gravaria o mesmo dinheiro duas vezes.
// Quem sabe se entrou é a API, que devolve a resposta guardada da chave; `jaRegistrado` diz que a pessoa repetiu o que
// já estava lá, e quem chama avisa, porque pode ser outro pagamento igual. A lista é do módulo: ir à Cozinha e voltar
// desmonta a conversa, e a dúvida continua.
const ESPERA_DO_REENVIO_MS = 2000
const PRAZO_DO_REENVIO_MS = 10_000
const semResposta = new Map() // pedido, valor e forma → chave do envio
const semConfirmacao = (erro) => semConfirmacaoDaRede(erro) || erro.codigo === 'IDEMPOTENCY_IN_FLIGHT'

export async function registrarPagamentoDaConversa({ pedidoId, pedido, valor, metodo }) {
  const qual = JSON.stringify([pedidoId, valor, metodo])
  const deAntes = semResposta.get(qual)
  const chave = deAntes ?? crypto.randomUUID()
  let repetido = false
  const enviar = (opcoes) => registrarPagamentoManual(pedidoId, valor, metodo, chave, { ...opcoes, aoRepetir: () => { repetido = true } })
  // Um reenvio, com a mesma chave, tira a dúvida na hora quando só a resposta se perdeu. Se ele também falhar, por
  // qualquer motivo, vale o primeiro erro: "não registrado" seria mentira, porque o primeiro envio pode ter entrado.
  const registrar = () => enviar().catch(async (erro) => {
    if (!semConfirmacao(erro)) throw erro
    semResposta.set(qual, chave)
    await new Promise((seguir) => setTimeout(seguir, ESPERA_DO_REENVIO_MS))
    return enviar({ prazoMs: PRAZO_DO_REENVIO_MS }).catch(() => { throw erro })
  })
  const chaves = { para: () => chave, confirmar: () => semResposta.delete(qual) }
  const resultado = await criarRegistroDePagamento({ registrar, chaves })({ pedidoId, pedido, valor, metodo })
  return { ...resultado, jaRegistrado: Boolean(resultado.ok && deAntes && repetido) }
}
