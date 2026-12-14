import * as acao from '../acoes'
import {
  arquivarRespostaPronta, criarRespostaPronta, editarRespostaPronta, listarRespostasProntas,
} from '../../infra/api/respostasApi'
import { corpoDaResposta, respostaDaApi } from '../../infra/api/traducaoRespostas'

// Respostas prontas no modo API (#1441, S42). A lista vem do
// EasyStok ao entrar e é relida depois de cada gravação: a tela mostra o que ficou
// salvo, não o que o navegador supôs. Cada ação devolve `true` quando gravou, para a
// tela de configuração fechar o formulário só nesse caso.
export function criarAcoesRespostasApi({ despachar, estadoRef }) {
  const avisar = (mensagem) => despachar({ tipo: acao.AVISO_API, mensagem })

  async function recarregarRespostas() {
    const respostas = await listarRespostasProntas()
    despachar({ tipo: acao.RESPOSTAS_DA_API, respostas: (respostas ?? []).map(respostaDaApi) })
  }

  const gravar = (rotulo, chamada) => chamada()
    .then(() => recarregarRespostas().catch(() => {}))
    .then(() => true)
    .catch((erro) => {
      avisar(`${rotulo}: ${erro.message}`)
      return false
    })

  const respostaDe = (id) => (estadoRef.current.catalogo?.respostasProntas ?? []).find((r) => r.id === id) ?? null

  return {
    recarregarRespostas: () => recarregarRespostas().catch((erro) => {
      avisar(`Respostas prontas: ${erro.message}`)
    }),

    incluirRespostaPronta: (dados) => gravar('Resposta pronta', () => criarRespostaPronta(corpoDaResposta(dados))),
    editarRespostaPronta: (id, dados) => {
      const atual = respostaDe(id) ?? {}
      return gravar('Resposta pronta', () => editarRespostaPronta(id, corpoDaResposta({ ...atual, ...dados })))
    },
    // Nunca apaga: arquivar some do seletor e a mesma ação restaura.
    alternarArquivamentoRespostaPronta: (id) =>
      gravar('Resposta pronta', () => arquivarRespostaPronta(id, !respostaDe(id)?.arquivada)),
  }
}
