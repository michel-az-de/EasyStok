import { useEffect, useRef, useState } from 'react'
import { novaAbertura } from './aberturaDoPedido'
import { useAcoes, useAtendimento, useCatalogoOpcional } from './contextos'
import { lerSessao } from '../infra/api/sessao'
import { temRascunhoDoPedido } from '../infra/api/rascunhosDoPedido'
import { useAcessoModulos } from './acessoModulos'
import { motivoDoNovoPedido, novoPedidoDisponivel, rotuloDoNovoPedido } from './janelaDoPedido'
import { falhaDeLeitura, semConfirmacao } from '../dominio/falha.js'

// #2871, #2921: "Novo pedido" na lista e na Ficha de Clientes, em Pedidos e na busca do Balcão. O cliente pediu pelo
// WhatsApp pessoal da dona; a equipe registra pelo Console. A API abre (ou reaproveita) a conversa do WhatsApp da loja com
// ele e a montagem abre numa janela SOBRE a tela de origem: nada de trocar de tela, hash ou seleção. O resumo do pedido é
// o primeiro contato com o cliente.
// Só no modo API e para quem atende conversas: sem a ação `abrirConversaDoCliente` (demonstração) o botão não aparece, e
// sem a permissão de atender (`acoes.atenderConversas`, a regra da rota `do-cliente`) a API responderia 403.
// #3537 F11: `daMontagem` é só do combo do formulário: é a escolha que recebe a montagem feita sem cliente. Quem abre pela
// linha, pela Ficha ou pelo Atendimento não passa a opção e nunca a recebe.
export function useNovoPedidoDoCliente({ aoAbrir, daMontagem = false } = {}) {
  const { abrirConversaDoCliente, abrirJanelaDoPedido, abrirJanelaSemCliente } = useAcoes()
  const { permite, acoes } = useAcessoModulos()
  // Ler a janela refaz o render ao abrir e ao fechar (Registrar e Descartar também fecham): o rótulo acompanha o rascunho.
  useAtendimento()
  const disponivel = Boolean(abrirJanelaDoPedido) && novoPedidoDisponivel({ abrirConversaDoCliente, permite, acoes })
  // #3154: loja online desligada; quem mostra o botão pode desligá-lo com este motivo. O catálogo é opcional: telas montadas
  // só com estado e ações (provas de Cadastros) seguem sem motivo.
  const motivo = motivoDoNovoPedido(useCatalogoOpcional())
  const [abrindo, marcarAbrindo] = useState(null)
  // #4124: `erro` é a frase da API, para o Atendimento; `falha` diz o que não abriu e `repetir` tenta de novo com o mesmo
  // cliente (abrir reaproveita a conversa). Recusa da API não se resolve repetindo: fica sem `repetir`.
  const [falhou, falhar] = useState(null)
  const emVoo = useRef(false)
  // #3537 F11: sair da tela ou abrir outro cliente descarta a abertura no ar.
  const aberturaRef = useRef(null)
  useEffect(() => () => aberturaRef.current?.cancelar(), [])
  // #3155: o botão desligado durante o "Abrindo…" perde o foco; a recusa (celular que não é celular, 400 da API) recebe o
  // foco para quem usa teclado ou leitor de tela não ficar sem saber. Quem mostra a falha liga `refDoErro` e `tabIndex={-1}`.
  // Quem deu Enter no campo do celular fica nele: é o campo que precisa corrigir.
  const refDoErro = useRef(null)
  useEffect(() => {
    if (!falhou || document.activeElement?.matches?.('input:enabled, textarea:enabled, select:enabled')) return
    refDoErro.current?.focus()
  }, [falhou])
  // #2930: `celular` vem do campo da escolha do cliente quando o cadastro está sem telefone.
  const iniciar = async (clienteId, { celular, nome } = {}) => {
    if (!disponivel || motivo || !clienteId || emVoo.current) return false
    emVoo.current = true
    marcarAbrindo(clienteId); falhar(null)
    const abertura = novaAbertura()
    aberturaRef.current = abertura
    const sair = () => abertura.cancelar()
    window.addEventListener('hashchange', sair)
    try {
      const resumo = await abrirConversaDoCliente(clienteId, celular)
      if (!abertura.vale()) return false
      abrirJanelaDoPedido(resumo, { clienteId, nome, daMontagem })
      aoAbrir?.(resumo.id)
      return true
    } catch (e) {
      if (abertura.vale()) falhar({
        erro: e.message || 'Não consegui abrir o pedido deste cliente. Tente de novo.',
        falha: falhaDeLeitura(nome ? `O pedido de ${nome} não abriu.` : 'O pedido deste cliente não abriu.', e),
        repetir: semConfirmacao(e) ? () => iniciar(clienteId, { celular, nome }) : null,
      })
      return false
    } finally {
      window.removeEventListener('hashchange', sair)
      abertura.cancelar()
      // #3537 F12: uma abertura cancelada por fora já liberou a vez; a atrasada não zera a que veio depois.
      if (aberturaRef.current === abertura) { aberturaRef.current = null; emVoo.current = false; marcarAbrindo(null) }
    }
  }
  // #3537 F12: quem começa o Registrar cancela a abertura no ar; a busca volta a valer na hora.
  const cancelar = () => {
    if (!aberturaRef.current) return
    aberturaRef.current.cancelar(); aberturaRef.current = null; emVoo.current = false; marcarAbrindo(null)
  }
  const rotulo = (clienteId) => rotuloDoNovoPedido(lerSessao(), clienteId)
  const comecado = (clienteId) => temRascunhoDoPedido(lerSessao(), clienteId)
  // #3537: abre a janela de tela cheia sem cliente; a escolha no combo segue por `iniciar`.
  const abrirSemCliente = () => { if (!disponivel || motivo) return; falhar(null); abrirJanelaSemCliente?.() }
  return { disponivel, motivo, abrindo, erro: falhou?.erro ?? null, falha: falhou?.falha ?? null, repetir: falhou?.repetir ?? null, refDoErro, iniciar, cancelar, rotulo, comecado, abrirSemCliente, limparErro: () => falhar(null) }
}
