import { useEffect, useRef, useState } from 'react'
import { Avatar } from '../../componentes/Avatar'
import { useFotoCliente } from '../../aplicacao/useFotoCliente'
import { Botao } from '../../componentes/Botao'
import { BotaoIcone } from '../../componentes/BotaoIcone'
import { Icone } from '../../componentes/Icone'
import { MenuDeAcoes } from '../../componentes/MenuDeAcoes'
import { Vazio } from '../../componentes/Vazio'
import { useAviso } from '../../componentes/Aviso'
import { ultimaMensagemEDoCliente } from '../../dominio/rascunhoDaAssistente'
import { useFalasAnteriores } from '../../aplicacao/useFalasAnteriores'
import { useRascunhoDaAssistente } from '../../aplicacao/useRascunhoDaAssistente'
import { CartaoRascunhoDaAssistente } from './CartaoRascunhoDaAssistente'
import { useAcoes, useAtendimento, useCatalogo } from '../../aplicacao/contextos'
import { useAcaoDisponivel } from '../../aplicacao/useAcaoDisponivel'
import { useAcessoModulos } from '../../aplicacao/acessoModulos'
import { esperaAtrasada, motivoDePrecisar } from '../../dominio/atencao'
import { acoesDaConversa } from '../../dominio/acoesDaConversa'
import { conversaEncerrada, fronteirasDoFio } from '../../dominio/conversa'
import { podeEnviarModelo as regraPodeEnviarModelo } from '../../dominio/mensagensPadrao'
import { MOTIVO_BLOQUEIO, esperaNoCabecalho, modelosAVista, permissaoDeEscrita, prazoFolgado, prazoNoCabecalho } from '../../dominio/janela'
import { canalDaConversa, fotoDoCliente } from '../../dominio/canal'
import { apresentacaoDoNome, nomeDaConversa } from '../../dominio/nomeDoContato'
import { cargaDaLista } from '../../dominio/cargaDaLista'
import { NomeDoContato } from '../../componentes/NomeDoContato'
import { AnfitriaoDeConfirmacao } from './AnfitriaoDeConfirmacao'
import { AGUARDANDO_EQUIPE } from '../../dominio/passagem'
import { apresentacaoDoModo, motivoDaBarra, quemAtende } from '../../dominio/resumoDoModo'
import { DESKTOP, useTamanhoTela } from '../../hooks/useTamanhoTela'
import { BarraModo } from './BarraModo'
import { useAssumirSemRepetir } from './useAssumirSemRepetir'
import { Composer } from './Composer'
import { ModalCompartilharComanda } from './CompartilharComanda'
import { ModalPassarConversa } from './PassarConversa'
import { caminhoParaMostrar, origemDoContato, clienteNovoEsperando, SELO_CLIENTE_NOVO } from '../../dominio/clienteNovo'
import { GRUPOS, grupoDaFila } from '../../dominio/grupoDaFila'
import { Tooltip } from '../../componentes/Tooltip'
import { CaminhoDaPessoa } from '../../componentes/CaminhoDaPessoa'
import { Thread } from './Thread'
import { devolverFocoAoCampoDepoisDeFechar } from './focoDoComposer'
import css from './atendimento.module.css'

// #3374 (C8): selo no cabeçalho medido e recusado. Com a flag ligada, na comanda aberta (prova-1738, 1280x720) o
// cabeçalho foi a 79 px em 1280 e 1440 (64 em 1920) e a comanda cobriu o "Total dos itens". Regra da banca: só liga se
// couber em uma linha nas três larguras; senão a faixa (BarraModo) fica abaixo do cabeçalho, em uma linha só.

const textoDoCaminho = (c) => [c.origem?.texto, ...c.passos.map((p) => p.texto)].filter(Boolean).join(' → ')

// #3037: o anfitrião da confirmação de "conversa de outra" vale para todo o Painel, com ou sem conversa aberta.
export function PainelAtendimento(props) {
  return (
    <>
      <AnfitriaoDeConfirmacao />
      <PainelDaConversa {...props} />
    </>
  )
}

function PainelDaConversa({
  aoAbrirNota, aoAbrirGaleria, aoAbrirBiblioteca,
  focarAoTrocar = false, aoVoltar = null,
  slotEditorNota, editorNotaVisivel = false, notaEmRascunho = false, visivel = true,
}) {
  const {
    selecionada, visiveis, conversas, agora, assumidas, rascunho, escritaDeFora, fonteApi, sincronizacao,
    aberta, horarioDaLoja, proximaDaFila,
  } = useAtendimento()
  const {
    enviar, reabrir, assumirAtendimento,
    selecionar, abrirEncerramento, reenviar, carregarMensagensAnteriores, transferirConversa, reagir, apagar,
  } = useAcoes()
  const { canais, janelas } = useCatalogo()
  const fotoCadastrada = useFotoCliente(selecionada?.cliente?.fotoUrl)
  const { acoes: capacidades } = useAcessoModulos()
  const reabrirLigado = useAcaoDisponivel()('reabrir')
  const podeReabrir = reabrirLigado && (!fonteApi || capacidades.reabrirConversa === true)
  const cabecalhoRef = useRef(null)
  const compositorPublicoRef = useRef(null)
  // #3363 (S3): o envio pode terminar depois de a atendente trocar de conversa (assumir leva um tempo); o avanço lê a conversa
  // aberta e a fila de AGORA, não as do render em que ela apertou a tecla.
  const aoVivoRef = useRef(null)
  useEffect(() => { aoVivoRef.current = { id: selecionada?.id, proximaDaFila } })
  const contextoDaNota = useRef({ id: selecionada?.id, visivel: editorNotaVisivel })
  // #2185 (F22): "Reabrindo…" e "Abrindo…" são da conversa que pediu; o Painel não remonta por conversa, e
  // o botão da outra nascia desabilitado até a primeira terminar.
  const reabrindoIds = useRef(new Set())
  const [reabrindoDe, setReabrindoDe] = useState(() => new Set())
  // #1761: "Modelos aprovados" abre do compositor e da bolha recusada fora da janela de 24 h.
  // Guardado pelo id da conversa: trocar de conversa fecha.
  const [modelosDe, setModelosDe] = useState(null)
  // Modal aberto pelo menu ⋮, guardado pelo id da conversa: trocar de conversa fecha.
  const [modalDoMenu, setModalDoMenu] = useState(null)
  // #3234 (C5): no desktop o modo vira selo no cabeçalho; a barra muda de lugar, o Assumir em andamento fica aqui.
  const desktop = useTamanhoTela() === DESKTOP
  const assumirSemRepetir = useAssumirSemRepetir()
  // #3900: o rascunho da assistente é da conversa aberta; trocar de conversa troca o cartão junto.
  const aviso = useAviso()
  const { rascunho: rascunhoDaAssistente, loja: lojaDoRascunho } = useRascunhoDaAssistente({
    conversaId: selecionada?.id, ultimaMensagemId: selecionada?.mensagens?.at(-1)?.id,
    ultimaDoCliente: ultimaMensagemEDoCliente(selecionada?.mensagens), ativo: fonteApi && visivel,
  })
  const falasAnteriores = useFalasAnteriores(selecionada, conversas, fonteApi && visivel)

  // #2005 (console-09): só o modo API tem a ação; na demonstração o fio já é inteiro.
  const anterioresIds = useRef(new Set())
  const [anterioresDe, setAnterioresDe] = useState(() => new Set())
  async function aoVerAnteriores() {
    if (!selecionada || anterioresIds.current.has(selecionada.id)) return
    const id = selecionada.id
    anterioresIds.current.add(id)
    setAnterioresDe(new Set(anterioresIds.current))
    try { await carregarMensagensAnteriores(id) }
    finally { anterioresIds.current.delete(id); setAnterioresDe(new Set(anterioresIds.current)) }
  }

  async function aoReabrir() {
    if (!selecionada || reabrindoIds.current.has(selecionada.id)) return
    const id = selecionada.id
    reabrindoIds.current.add(id)
    setReabrindoDe(new Set(reabrindoIds.current))
    try { await reabrir(id) }
    finally { reabrindoIds.current.delete(id); setReabrindoDe(new Set(reabrindoIds.current)) }
  }

  useEffect(() => {
    if (focarAoTrocar && visivel) cabecalhoRef.current?.focus()
  }, [focarAoTrocar, selecionada?.id, visivel])

  // #3317 (F06): o Assumir some da barra quando a conversa passa a ser dela, e o foco ia junto, para o body: a
  // digitação seguinte se perdia. No desktop o foco volta ao campo de mensagem, depois que a tela já mudou. Só
  // volta se o foco se perdeu (body, barra ou a reserva do título); no toque o teclado não abre sem ela pedir.
  const [pedidosDeFoco, setPedidosDeFoco] = useState(0)
  const idAtual = useRef(selecionada?.id)
  useEffect(() => { idAtual.current = selecionada?.id }, [selecionada?.id])
  useEffect(() => {
    // Tablet e qualquer toque ficam de fora, como no #2135: `focarAoTrocar` só vale no celular por largura.
    if (pedidosDeFoco === 0 || focarAoTrocar || !window.matchMedia?.('(pointer: fine)').matches) return
    const atual = document.activeElement
    const perdido = !atual || atual === document.body || atual === document.documentElement
      || atual.matches('[data-foco-reserva]') || atual.closest('[data-controle-conversa]')
    if (perdido) compositorPublicoRef.current?.querySelector('textarea:not(:disabled)')?.focus({ preventScroll: true })
  }, [pedidosDeFoco, focarAoTrocar])
  async function aoAssumirDaBarra() {
    const id = selecionada.id
    const resultado = await assumirAtendimento(id)
    // Trocou de conversa durante o Assumir: o campo que está na tela já não é o dela.
    if (resultado !== false && idAtual.current === id) setPedidosDeFoco((n) => n + 1)
    return resultado
  }

  useEffect(() => {
    const anterior = contextoDaNota.current
    contextoDaNota.current = { id: selecionada?.id, visivel: editorNotaVisivel }
    if (!anterior.visivel || editorNotaVisivel || !visivel || !focarAoTrocar || anterior.id !== selecionada?.id) return
    // O wrapper público já foi desocultado neste commit. Não remonta nem altera o rascunho.
    const focoAtual = document.activeElement
    if (focoAtual && focoAtual !== document.body && focoAtual !== document.documentElement && focoAtual.getClientRects().length) return
    const campo = compositorPublicoRef.current?.querySelector('textarea:not(:disabled)')
    if (!campo?.getClientRects().length) {
      const ferramenta = [...(compositorPublicoRef.current?.querySelectorAll('button:not(:disabled)') ?? [])]
        .find(no => no.getClientRects().length > 0)
      ferramenta?.focus({ preventScroll: true })
      return
    }
    const { selectionStart: inicio, selectionEnd: fim, selectionDirection: direcao, scrollTop: rolagem } = campo
    campo.focus({ preventScroll: true })
    campo.setSelectionRange(inicio, fim, direcao)
    campo.scrollTop = rolagem
  }, [editorNotaVisivel, visivel, focarAoTrocar, selecionada?.id])

  if (!selecionada) {
    const primeira = visiveis[0]
    // #2258 (auditoria T2): no modo API a lista começa vazia até a primeira leitura. Nesse intervalo o
    // painel mostra o esqueleto (ou o erro), nunca "Nenhuma conversa para exibir".
    const carga = cargaDaLista({ fonteApi, estado: sincronizacao?.estado, total: conversas?.length ?? 0 })
    if (carga === 'carregando') {
      return (
        <div className={css.esqueletoConversa} role="status" aria-busy="true" aria-label="Carregando a conversa">
          <span className={`${css.esqueleto} ${css.esqueletoCabecalho}`} aria-hidden="true" />
          <span className={`${css.esqueleto} ${css.esqueletoBalao}`} aria-hidden="true" />
          <span className={`${css.esqueleto} ${css.esqueletoBalao} ${css.esqueletoBalaoSaida}`} aria-hidden="true" />
          <span className={`${css.esqueleto} ${css.esqueletoBalao}`} aria-hidden="true" />
        </div>
      )
    }
    if (carga === 'erro') {
      return <Vazio centro icone="conversa" titulo="Não consegui carregar as conversas">Tento de novo em instantes.</Vazio>
    }
    return (
      <Vazio
        centro icone="conversa"
        titulo={primeira ? 'Escolha uma conversa' : 'Nenhuma conversa para exibir'}
        acao={primeira && (
          <Botao variante="primario" onClick={() => selecionar(primeira.id)}>
            Abrir {apresentacaoDoNome(nomeDaConversa(primeira), { comanda: primeira.numeroComanda }).rotulo}
          </Botao>
        )}
      >
        {primeira
          ? 'A conversa que você escolher na lista abre aqui.'
          : 'Altere a busca ou os filtros para encontrar uma conversa.'}
      </Vazio>
    )
  }

  const reabrindo = reabrindoDe.has(selecionada.id)
  const abrindoAnteriores = anterioresDe.has(selecionada.id)
  const canal = canalDaConversa(canais, selecionada)
  // #2833: reagir e apagar só existem no WhatsApp; em outro canal a API responde 409 e o menu não oferece.
  const noWhatsApp = selecionada.canal === 'WhatsApp'
  // #2258 (T4): o mesmo nome do cartão, do cabeçalho, da ficha e dos botões "Abrir".
  const apresentacao = apresentacaoDoNome(nomeDaConversa(selecionada), { comanda: selecionada.numeroComanda })
  const { pode, janela, motivo } = permissaoDeEscrita(selecionada, agora, canal)
  // Valor CRU, não booleano: a marca PAUSA_POR_ASSUMIR é o que separa "pausado
  // porque você escreveu" de "pausado porque você assumiu". O Boolean() de
  // antes apagava a diferença e a barra dizia a frase errada.
  const pausado = assumidas[selecionada.id] ?? false
  // #3318: a barra diz o mesmo motivo do cartão da lista, com os mesmos dados (CartaoConversa).
  const motivoDaFila = motivoDePrecisar(selecionada, agora, pausado, aberta, janelas, horarioDaLoja)
  const encerrada = conversaEncerrada(selecionada)
  // Uma conta só na tela: quem diz que a conversa está bloqueada é a mesma
  // permissao de escrita que decide o composer e o reducer.
  const bloqueada = motivo?.acao === MOTIVO_BLOQUEIO
  const acoesTela = acoesDaConversa({ conversa: selecionada, pausado, bloqueada, permitePassar: Boolean(transferirConversa) })
  // O envio do campo e o do rascunho são o mesmo: o `enviar` da tela (janela, conversa de outra, falha de canal, chave de envio).
  const enviarTexto = (texto) => enviar(selecionada.id, texto.trim())
  const enviarRascunho = async (texto) => {
    if (acoesTela.assumirAntesDeEnviar && (await assumirAtendimento(selecionada.id)) === false) return false
    return enviarTexto(texto)
  }
  // #3900: o cartão do rascunho; o Composer o planta acima do campo e entrega como ler e escrever nele.
  const cartaoDoRascunho = (campo) => (
    <CartaoRascunhoDaAssistente
      rascunho={rascunhoDaAssistente}
      agora={agora}
      aoEnviar={() => lojaDoRascunho.enviar(selecionada.id, enviarRascunho)}
      aoEditar={() => lojaDoRascunho.editar(selecionada.id, campo, aviso.mostrar)}
      aoDescartar={() => lojaDoRascunho.descartar(selecionada.id, aviso.mostrar)}
    />
  )
  const abrirModal = (tipo) => setModalDoMenu({ tipo, conversaId: selecionada.id })
  const fecharModal = () => setModalDoMenu(null)
  const modalAberto = modalDoMenu?.conversaId === selecionada.id ? modalDoMenu.tipo : null
  // #1551: modelo aprovado só existe com a API; na demonstração o botão só devolvia erro.
  // #3206: lead sem cadastro também envia; o servidor decide.
  const podeEnviarModelo = regraPodeEnviarModelo({ fonteApi, podeReabrir, aceitaModelo: canal.aceitaModelo, encerrada, bloqueada })
  // #4070: o prazo só aparece perto do fim (menos de 2 h) ou com a janela fechada.
  const prazo = prazoFolgado(janela) ? null : prazoNoCabecalho(janela, motivo)
  // #2134: quem responde e o Assumir ficam fora da área que rola. No modo nota a barra sai de cena.
  // Com o Assumir a faixa fica: na coluna de 750 px (1440 com o cliente aberto) selo e botão empurravam a linha
  // da janela para baixo. Sem ação nem frase, a faixa era só a pílula: essa sobe.
  const motivoDaBarraAtual = motivoDaBarra(motivoDaFila, motivo, pausado)
  const outroMotivo = motivoDaFila?.chave === 'restricao'
    ? motivoDaBarra(motivoDePrecisar(selecionada, agora, pausado, aberta, janelas, horarioDaLoja, true), motivo, pausado) : null
  const esperaDoCabecalho = esperaNoCabecalho(esperaAtrasada(selecionada, agora, pausado, horarioDaLoja)?.espera, motivoDaBarraAtual)
  const cardapioNoCabecalho = desktop && Boolean(acoesTela.enviarCardapio)
  // #4070: o número nunca aparece sozinho; a origem é dita por extenso, e o caminho só quando há mais de um canal.
  const caminho = caminhoParaMostrar(selecionada, conversas)
  const variosCanais = (caminho?.passos.length ?? 0) > 1
  const identificacao = selecionada.numeroComanda ? `Atendimento nº ${String(selecionada.numeroComanda).split('-').at(-1)}` : ''
  const origem = variosCanais ? null : (origemDoContato(selecionada)?.frase ?? canal.nome)
  const vencida = !encerrada && grupoDaFila(selecionada, agora, { assumidas, janelas, aberta, expediente: horarioDaLoja }) === GRUPOS.VENCIDOS
  const { faixa, resumo } = apresentacaoDoModo(selecionada, pausado, bloqueada, { podeReabrir, agora, motivo: motivoDaBarraAtual })
  // #3437: no cabeçalho estreito quem atende não cabe ao lado dos botões e desce para a linha da espera. "Aguardando equipe" o Assumir já diz.
  const quem = quemAtende(resumo, vencida)
  const quemNaLinha = quem === AGUARDANDO_EQUIPE ? null : quem
  const linhaCompleta = [identificacao, origem, quemNaLinha, esperaDoCabecalho, prazo, variosCanais && textoDoCaminho(caminho)].filter((x) => typeof x === 'string' && x).join(' · ')
  const capsula = apresentacao.capsula?.texto?.startsWith('#') ? null : apresentacao.capsula
  const passagem = faixa?.linha ?? null
  const clienteNovo = clienteNovoEsperando(selecionada, agora, pausado, aberta, janelas, horarioDaLoja)
  const barraModo = (parte) => (
    <div hidden={editorNotaVisivel} style={editorNotaVisivel ? undefined : { display: 'contents' }}>
      <BarraModo
        parte={parte}
        conversa={selecionada}
        anteriores={falasAnteriores}
        vencida={vencida}
        pausado={pausado}
        bloqueada={bloqueada}
        podeReabrir={podeReabrir}
        agora={agora}
        motivo={motivoDaBarraAtual}
        outroMotivo={outroMotivo}
        acoes={acoesTela}
        aoAssumir={aoAssumirDaBarra}
        assumirSemRepetir={assumirSemRepetir}
      />
    </div>
  )

  const itensDoMenu = [
    acoesTela.enviarCardapio && !cardapioNoCabecalho && { chave: 'cardapio', rotulo: 'Enviar cardápio', icone: 'cardapio', abreJanela: true, aoEscolher: () => abrirModal('cardapio') },
    acoesTela.passar && { chave: 'passar', rotulo: 'Passar conversa', icone: 'user-plus', abreJanela: true, aoEscolher: () => abrirModal('passar') },
    acoesTela.concluir && { chave: 'concluir', rotulo: 'Concluir conversa', icone: 'circle-check', abreJanela: true, aoEscolher: () => abrirEncerramento(selecionada.id) },
  ]

  return (
    <>
      <header className={css.cabecalho} data-cabecalho-conversa>
        {/* #3282: no celular a conversa é uma tela inteira; a seta leva de volta à lista. */}
        {aoVoltar && <BotaoIcone icone="arrow-left" rotulo="Voltar para as conversas" data-voltar-conversas onClick={aoVoltar} />}
        <span className={css.identidade}>
          <Avatar
            nome={selecionada.nome}
            foto={fotoCadastrada.url ?? fotoDoCliente(canal, selecionada.cliente)}
            tamanho="grande"
          />
          <h2 tabIndex={-1} ref={cabecalhoRef} data-foco-reserva>
            <span className={css.nomeCliente}>
              <NomeDoContato completo={apresentacao.completo} curto={apresentacao.completo} capsula={capsula} titulo={apresentacao.titulo} />
            </span>
            {clienteNovo && <span className={css.seloNovo}>{SELO_CLIENTE_NOVO.texto}</span>}
            <Tooltip texto={linhaCompleta} soSeCortado>
              <small data-linha-apoio>
                {/* #4026: na tela estreita quem leva as reticências é a identificação; espera e prazo ficam inteiros. */}
                <span className={css.apoioPrincipal}>
                  <span className={css.identificacaoDoCabecalho}>
                    {/* #4070: no celular só "nº 59", para a linha não quebrar. */}
                    {identificacao && <><span className={css.palavraDoAtendimento}>Atendimento </span>{identificacao.replace('Atendimento ', '')}</>}
                    {origem && `${identificacao ? ' · ' : ''}${origem}`}
                  </span>
                  {(quemNaLinha || esperaDoCabecalho || prazo) && (
                    <span className={css.apoioUrgente}>
                      {quemNaLinha && <Tooltip texto={resumo.detalhe}><span className={css.quemNaLinha} aria-hidden="true">{quemNaLinha}</span></Tooltip>}
                      {esperaDoCabecalho && <span><span className={css.pontoDoCabecalho}> · </span>{esperaDoCabecalho}</span>}
                      {prazo && <span><span className={css.pontoDoCabecalho}> · </span><Tooltip texto={canal.explicacao[0]}><span>{prazo}</span></Tooltip></span>}
                    </span>
                  )}
                </span>
                {variosCanais && (
                  <span className={css.caminhoNaLinha} data-veio-de>
                    <span className={css.separadorDoCaminho}> · </span><CaminhoDaPessoa {...caminho} emLinha canalAtual={selecionada.canal} conversaAtual={selecionada.id} />
                  </span>
                )}
                {!prazo && janela && !janela.textoLivre && <span className="sr"> · {janela.rotulo}</span>}
              </small>
            </Tooltip>
          </h2>
        </span>
        <div className={css.direita}>
          {barraModo('controle')}
          {cardapioNoCabecalho && <BotaoIcone icone="cardapio" rotulo="Enviar cardápio" aria-haspopup="dialog" onClick={() => abrirModal('cardapio')} />}
          {/* #3392: no tablet a Moldura planta aqui o botão da Ficha (gaveta); no desktop e no celular fica vazia. */}
          <span className={css.ancoraFicha} data-ancora-ficha />
          {/* #3386 (r7, H4): sem itens o menu não existe e, ao assumir, ele entrava e empurrava "Enviar cardápio" 48 px;
              a reserva do mesmo tamanho mantém os dois onde estavam (só no desktop, onde o cardápio está no cabeçalho). */}
          {itensDoMenu.some(Boolean)
            ? <MenuDeAcoes rotulo="Mais opções da conversa" itens={itensDoMenu} />
            : cardapioNoCabecalho && <span className={css.reservaDoMenu} aria-hidden="true" />}
        </div>
      </header>

      {/* #2134: quem responde a conversa e o Assumir ficam fixos entre o cabeçalho e a conversa.
          Dentro da área que rola, o aviso saía da tela (y=-228 px em 1280x720) e o campo seguia
          enviando como pessoa. #3234 (C5): no desktop, só com a pílula, sobe para o cabeçalho. */}
      {barraModo('aviso')}

      {/* Uma área rolável só: a conversa rola e o composer fica
          preso no pé da coluna em qualquer largura. */}
      {/* #3330 (F22): área que rola precisa de foco para quem só usa o teclado, e de nome para o leitor de tela. */}
      <section className={css.rolagemCentro} aria-label={`Conversa com ${selecionada.nome}`} tabIndex={0}>
        <Thread
          mensagens={selecionada.mensagens}
          passagem={passagem}
          chaveRolagem={selecionada.id}
          numeroComanda={selecionada.numeroComanda}
          fronteiras={fronteirasDoFio(selecionada.atendimentos)}
          agora={agora}
          aoReenviar={reenviar ? (mensagemId) => reenviar(selecionada.id, mensagemId) : undefined}
          aoReagir={reagir && noWhatsApp ? (mensagemId, emoji) => reagir(selecionada.id, mensagemId, emoji) : undefined}
          aoApagar={apagar && noWhatsApp && !encerrada ? (mensagemId) => apagar(selecionada.id, mensagemId) : undefined}
          aoAbrirModelos={podeEnviarModelo ? () => setModelosDe(selecionada.id) : undefined}
          visivel={visivel}
          notas={selecionada.cliente?.notas ?? []}
          temAnteriores={Boolean(selecionada.temAnteriores) && !selecionada.anterioresEsgotadas}
          abrindoAnteriores={abrindoAnteriores}
          aoVerAnteriores={carregarMensagensAnteriores ? aoVerAnteriores : undefined}
        />
      </section>

      {/* #1510: remonta por conversa; anexo em espera e gravação não passam para a próxima. */}
      <div data-area-envio style={{ flexShrink: 0 }}>
      <div ref={compositorPublicoRef} hidden={editorNotaVisivel} style={editorNotaVisivel ? undefined : { display: 'contents' }}>
      <Composer
        key={selecionada.id}
        conversa={selecionada}
        canal={canal}
        podeEscrever={pode}
        motivo={motivo}
        // #1577: o texto digitado mora no campo; daqui desce o rascunho global e o carimbo de quem
        // escreveu nele de fora (resposta pronta, limpar do envio).
        rascunho={rascunho}
        escritaDeFora={escritaDeFora}
        aoEnviar={enviarTexto}
        acima={rascunhoDaAssistente ? cartaoDoRascunho : null}
        // #3363 (S3): Ctrl+Enter envia e abre o topo de "Precisa de você"; sem outra na fila, fica nesta conversa.
        aoAvancar={() => {
          const aoVivo = aoVivoRef.current
          if (aoVivo?.id !== selecionada.id) return
          const proxima = aoVivo.proximaDaFila(selecionada.id)
          if (proxima) { selecionar(proxima); devolverFocoAoCampoDepoisDeFechar() }
        }}
        // #2134: responder é assumir, pelo mesmo caminho do botão Assumir.
        // #2185 (F12): a mesma conta do caminho do envio (`acoesDaConversa`).
        aoAssumirAntes={acoesTela.assumirAntesDeEnviar ? () => assumirAtendimento(selecionada.id) : null}
        podeEnviarModelo={podeEnviarModelo}
        modelosFixos={modelosAVista(janela)}
        modeloAberto={modelosDe === selecionada.id}
        aoAbrirModelos={() => setModelosDe(selecionada.id)}
        aoFecharModelos={() => setModelosDe(null)}
        aoAbrirNota={aoAbrirNota}
        notaEmRascunho={notaEmRascunho}
        visivel={visivel && !editorNotaVisivel}
        aoAbrirGaleria={aoAbrirGaleria}
        aoAbrirBiblioteca={aoAbrirBiblioteca}
        aoReabrir={podeReabrir ? aoReabrir : null}
        reabrindo={reabrindo}
      />
      </div>
      <div className={editorNotaVisivel ? css.modoNota : undefined} style={editorNotaVisivel ? undefined : { display: 'contents' }}>
        {editorNotaVisivel && <p className={css.avisoNota}><Icone nome="lock" tamanho={16} /> Só a equipe vê</p>}
        {slotEditorNota}
      </div>
      </div>

      {modalAberto === 'cardapio' && <ModalCompartilharComanda conversa={selecionada} aoFechar={fecharModal} />}
      {modalAberto === 'passar' && <ModalPassarConversa conversa={selecionada} aoFechar={fecharModal} />}
    </>
  )
}
