import { falhaDeLeitura } from '../dominio/falha.js'
import { DOCUMENTOS, PAPEIS, PERFIS_IMPRESSAO, orientacaoDoPapel } from '../dominio/impressos'
import { confirmarDocumentoImpresso, enviarLogoDaLoja, historicoDoPedido, obterOriginalImpresso, obterLojaDaEmpresa, prepararImpresso, previaDoImpresso, resumoDoAtendimentoImpresso } from '../infra/api/impressosApi'
import { confirmarImpressao, listarCanhotosPendentesDoPedido } from '../infra/api/kdsApi'
import { gravarPreferenciasImpressao, lerPreferenciasImpressao } from '../infra/preferenciasImpressao'

// Impressos em HTML da API (#1632) para as telas: preferências do aparelho, o logo da loja e
// o que a ação "Imprimir" de um pedido precisa. As preferências são lidas na hora do clique,
// então a troca feita em Configurações › Impressão vale na próxima impressão.
export { enviarLogoDaLoja, gravarPreferenciasImpressao, lerPreferenciasImpressao, obterLojaDaEmpresa }

const semPrevia = (erro) => { throw new Error(falhaDeLeitura('A prévia do papel não carregou.', erro)) }

// Propriedades de `componentes/ImprimirPedido` para um pedido que existe no EasyStok.
export const impressaoDoPedido = (pedidoId, canhotoId = null, clienteNome = null) => ({
  contexto: pedidoId ? `#${pedidoId.replaceAll('-', '').slice(0, 8).toUpperCase()}` : null,
  clienteNome,
  documentos: DOCUMENTOS,
  papeis: PAPEIS,
  papelPadrao: (documento) => lerPreferenciasImpressao().papeis[documento],
  perfis: PERFIS_IMPRESSAO,
  perfilPadrao: (documento) => lerPreferenciasImpressao().perfis[documento],
  orientacao: orientacaoDoPapel,
  preparar: async (opcoes, sinal) => {
    const registro = await prepararImpresso(pedidoId, { ...opcoes, logoTermica: lerPreferenciasImpressao().logoTermica }, sinal)
    sinal.throwIfAborted()
    const html = await obterOriginalImpresso(pedidoId, registro.id, sinal)
    return { ...registro, html }
  },
  obterPrevia: (opcoes, sinal) => previaDoImpresso(pedidoId, { ...opcoes, logoTermica: lerPreferenciasImpressao().logoTermica }, sinal).catch(semPrevia),
  historico: (pagina, sinal) => historicoDoPedido(pedidoId, pagina, sinal),
  confirmar: (registro) => confirmarDocumentoImpresso(registro.id, saiuOCanhoto(registro) ? canhotoId : null),
})

// Reimpressão de original e os outros documentos não são o canhoto da fila.
const saiuOCanhoto = (registro) => !registro.originalId && registro.documento === 'cozinha'

// #3473: a gaveta do Balcão só conhece o pedido, então o canhoto da fila é lido na hora de confirmar.
// O mais antigo vai junto do documento e os repetidos do mesmo pedido são baixados em seguida; se algo
// falhar, "Registrar novamente" repete sem duplicar. O filtro vale também aqui: a API anterior ignora o parâmetro.
export const impressaoDaGaveta = (pedidoId) => ({
  ...impressaoDoPedido(pedidoId),
  confirmar: async (registro) => {
    const daFila = saiuOCanhoto(registro)
      ? (await listarCanhotosPendentesDoPedido(pedidoId)).filter((canhoto) => canhoto.pedidoId === pedidoId)
      : []
    const [primeiro, ...repetidos] = daFila
    await confirmarDocumentoImpresso(registro.id, primeiro?.id ?? null)
    for (const canhoto of repetidos) await confirmarImpressao(canhoto.id)
  },
})

// #1839: o resumo do atendimento pelo mesmo modal, papel e prévia dos impressos do pedido.
// Não é de um pedido: sem histórico nem conferência de saída.
const DOCUMENTO_RESUMO = [{ valor: 'resumo', rotulo: 'Resumo do atendimento' }]
export const impressaoDoResumo = (corpo) => ({
  documentos: DOCUMENTO_RESUMO,
  papeis: PAPEIS,
  papelPadrao: () => 'a4',
  orientacao: orientacaoDoPapel,
  semHistorico: true,
  semCodigo: true,
  titulo: 'Imprimir resumo do atendimento',
  obterPrevia: ({ modelo }, sinal) => resumoDoAtendimentoImpresso(modelo, corpo, sinal).catch(semPrevia),
  preparar: async () => null,
  historico: async () => [],
  confirmar: async () => {},
})
