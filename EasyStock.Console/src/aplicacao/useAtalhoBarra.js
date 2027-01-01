import { useCallback, useMemo, useRef, useState } from 'react'
import { useCatalogo } from './contextos'
import { faixaDoPedido, faixaParaCliente } from '../dominio/entrega'
import { moverDestaque, normalizarBusca, resolverVariaveis, respostasDoSeletor, termoDaBarra } from '../dominio/respostas'
import { perguntasQueFaltam } from '../dominio/perguntasSugeridas'
import { juntarAoRascunho } from '../dominio/rascunho'

// Seletor rápido de respostas do compositor (#1441, homologação de 07/10, comparando
// com o Lumina: "uma resposta rápida e já bem direta do que tem que ser feito").
// Abre de dois jeitos: "/" no começo do campo (o resto do token é a busca, o foco
// fica no campo) ou o botão Respostas (busca própria no topo da lista). Setas
// escolhem, Enter insere no campo, Esc fecha. Nunca envia direto: a atendente vê
// o texto antes. Gestão (criar, editar, arquivar) fica na Gestão, fora daqui.
//
// Mora em aplicacao/ porque precisa dos contextos e feature nenhuma importa outra
// feature (ferramentas/verificar-camadas.mjs).
export function useAtalhoBarra({ rascunho, conversa, aoInserir }) {
  const { respostasProntas, janelas } = useCatalogo()
  const termoBarra = termoDaBarra(rascunho)
  const pelaBarra = termoBarra !== null
  // A busca aberta pelo botão vale só para a conversa em que abriu; o destaque, só
  // para o termo em que foi escolhido (termo novo volta ao primeiro da lista).
  const [aberturaPeloBotao, setAberturaPeloBotao] = useState(null)
  // Formulário do painel com algo digitado (#3208): `travar(true, voltar)` faz `fechar` recusar (devolve false) e pedir o
  // "Descartar?" ao formulário (`pedidoDescarte`). Ref, não estado: o valor vale já no gesto seguinte (o Esc chega antes de o
  // Popover reassinar o `fechar` novo). Trocar de conversa remonta o Composer (key), então o rascunho do form não sobrevive a isso.
  // #4166: `voltar` leva o foco ao campo em edição, e só vem com o formulário na tela. O estado segura o painel: com o formulário na
  // tela ele fica, mesmo que o campo da mensagem deixe de ser uma busca. null: fora da tela; senão, se há algo por salvar.
  const travada = useRef(null)
  const [formulario, setFormulario] = useState(null)
  const travar = useCallback((alterado, voltar = null) => { travada.current = alterado ? voltar : null; setFormulario(voltar && alterado) }, [])
  const [pedidoDescarte, setPedidoDescarte] = useState(0)
  const busca = aberturaPeloBotao?.conversaId === conversa?.id ? aberturaPeloBotao.texto : null
  const setBusca = (texto) => setAberturaPeloBotao(texto === null ? null : { conversaId: conversa?.id, texto })

  // #4163: com a nota por cima, a lista da "/" sai da tela e o texto fica. Ela volta com o foco no campo, no Enviar ou em
  // "Mensagens": a "/" nunca sai como mensagem.
  const [recolhida, setRecolhida] = useState(false)
  const mostrar = () => setRecolhida(false)
  const aberto = (pelaBarra && !recolhida) || busca !== null || formulario !== null
  const termo = termoBarra ?? busca ?? ''
  const [escolha, setEscolha] = useState({ termo: '', indice: 0 })
  const destaque = escolha.termo === termo ? escolha.indice : 0
  const setDestaque = (proximo) => setEscolha({ termo, indice: typeof proximo === 'function' ? proximo(destaque) : proximo })

  const salvas = useMemo(
    () => (aberto ? respostasDoSeletor({ respostasProntas, termo }) : []),
    [aberto, termo, respostasProntas],
  )
  // #4070: pelo botão, "Perguntar" vem antes das salvas. O atalho "/" continua só das salvas.
  const procurado = normalizarBusca(termo)
  const perguntas = !aberto || pelaBarra ? []
    : perguntasQueFaltam(conversa).filter((p) => normalizarBusca(`${p.titulo} ${p.texto}`).includes(procurado)).map((p) => ({ ...p, pergunta: true }))
  const itens = [...perguntas, ...salvas]
  const temRespostas = useMemo(() => (respostasProntas ?? []).some((r) => !r.arquivada), [respostasProntas])

  function fechar() {
    if (travada.current) { setPedidoDescarte((n) => n + 1); return false }
    setFormulario(null)
    setBusca(null)
    if (pelaBarra) aoInserir('')
    return true
  }

  function recolher() {
    if (!pelaBarra || travada.current) return fechar()
    setFormulario(null)
    setBusca(null) // aberta por "Mensagens" com a "/" no campo, a lista também sai (#4166)
    setRecolhida(true)
    return true
  }

  // Pela barra, o texto substitui o "/termo"; pelo botão, entra depois do que já estava escrito.
  // #1587: `aoInserido` é de quem desenha a lista. Pelo botão o foco estava na busca, que some
  // com a lista; sem devolver o foco ao campo de texto, o Enter seguinte não envia.
  function inserir(item, aoInserido) {
    // #2734 (T3): {faixa} sai da janela do pedido da conversa. Sem janela
    // ela fica escrita, e o aviso do campo (avisoDeVariaveisNaoResolvidas) trava o envio.
    const faixa = faixaDoPedido(janelas ?? [], conversa?.pedido)
    const extras = faixa ? { faixa: faixaParaCliente(faixa, Date.now()) } : {}
    const texto = resolverVariaveis(item.texto, conversa, extras).texto
    aoInserir(juntarAoRascunho(rascunho, texto))
    setBusca(null)
    aoInserido?.()
  }

  function aoTeclar(evento, aoInserido) {
    // Com o formulário na tela a lista não está, e a tecla é do campo.
    if (!aberto || formulario !== null || evento.isComposing || evento.nativeEvent?.isComposing || evento.keyCode === 229
      || evento.altKey || evento.ctrlKey || evento.metaKey || evento.shiftKey) return false
    if (evento.key === 'ArrowDown' || evento.key === 'ArrowUp') {
      evento.preventDefault()
      setDestaque((i) => moverDestaque(i, evento.key === 'ArrowDown' ? 1 : -1, itens.length))
      return true
    }
    if (evento.key === 'Enter' && !evento.shiftKey) {
      evento.preventDefault()
      if (itens[destaque]) inserir(itens[destaque], aoInserido)
      return true
    }
    if (evento.key === 'Escape') {
      evento.preventDefault()
      fechar()
      return true
    }
    return false
  }

  return {
    aberto,
    pelaBarra,
    busca: busca ?? '',
    mudarBusca: setBusca,
    itens,
    temRespostas,
    destaque,
    destacar: setDestaque,
    abrir: () => (pelaBarra ? mostrar() : setBusca('')),
    fechar,
    recolher,
    mostrar,
    travar,
    porSalvar: formulario === true,
    voltarAoFormulario: () => { travada.current?.(); return Boolean(travada.current) },
    pedidoDescarte,
    inserir,
    aoTeclar,
  }
}
