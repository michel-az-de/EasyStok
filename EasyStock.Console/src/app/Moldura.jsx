import { useCallback, useEffect, useLayoutEffect, useRef, useState } from 'react'
import { createPortal } from 'react-dom'
import { AlcaLargura } from '../componentes/AlcaLargura'
import { MenuDaConta } from '../componentes/MenuDaConta'
import { Marca } from '../componentes/Marca'
import { trocarTema, useTema } from '../hooks/useTema'
import { balcaoComCardapio, fichaComCardapio, MAXIMO } from '../hooks/larguras'
import { BarraDeAbas } from '../componentes/BarraDeAbas'
import { Botao } from '../componentes/Botao'
import { BotaoIcone } from '../componentes/BotaoIcone'
import { observarAreaDosPaineis } from '../hooks/areaDosPaineis'
import { Icone } from '../componentes/Icone'
import { Modal } from '../componentes/Modal'
import { useAcoes, useAtendimento, useCatalogo } from '../aplicacao/contextos'
import { useAcessoModulos } from '../aplicacao/acessoModulos'
import { contarPrecisaDeVoce } from '../dominio/atencao'
import { Sininho } from '../features/lembretes/Sininho'
import { apresentacaoDoNome, nomeDaConversa } from '../dominio/nomeDoContato'
import { CELULAR, DESKTOP, TABLET, useTamanhoTela, useTopoCompacto } from '../hooks/useTamanhoTela'
import { useAoAbrirConversa } from '../aplicacao/aberturaDeConversa'
import { PainelConversas } from '../features/caixa-de-entrada/PainelConversas'
import { PainelAtendimento } from '../features/atendimento/PainelAtendimento'
import { CompartilharComanda } from '../features/atendimento/CompartilharComanda'
import { ChamarClientes } from '../features/atendimento/ChamarClientes'
import { PainelFicha } from '../features/ficha-cliente/PainelFicha'
import { MesaDeNotas } from '../features/ficha-cliente/MesaDeNotas'
import { TrilhoDoConsole } from '../features/hall/TrilhoDoConsole'
import { MenuDoTrilho } from '../features/hall/MenuDoTrilho'
import { ResumoEntregas } from '../features/entregas/ResumoEntregas'
import { MenuDeAcoes } from '../componentes/MenuDeAcoes'
import { Popover } from '../componentes/Popover'
import { FONTE_API } from '../infra/fonteDados'
import { HASH_HALL, HASH_MODULO_COZINHA } from '../dominio/rota'
import { NOME_INICIO, NOME_RESPOSTAS, hashDoModulo, moduloPorId } from '../dominio/modulos'
import { IconeDoModulo } from '../componentes/IconeDoModulo'
import { JANELA_COZINHA } from '../dominio/janelaAvulsa'
import { AvisoDaAcaoApi } from './FaixaApi'
import { CHAVES_DO_MENU, gruposDoMenuMais } from './menuMais'
import {
  abasDoCelular, fechamentoPedeConfirmacao,
} from './rotulosDoTopo'
import css from './moldura.module.css'
import cssBotao from '../componentes/Botao.module.css'
import { LimiteDeErro } from '../componentes/LimiteDeErro'

// Título de coluna sem ícone: quando todo título tem ícone, ícone nenhum marca.
// O ícone ficou para navegação, mídia e alerta.
const ICONE_DA_COLUNA = { entrada: 'inbox', ficha: 'ficha' }

// #1868: `semTitulo` no desktop de três colunas. O trilho já marca o Balcão como ativo e o cartão
// do Resumo se identifica pelo h3; o cabeçalho de 64 px custava 1 cartão e meio da lista em 1280.
// O nome da coluna continua no `aria-label` da seção.
// #3392: acha a âncora visível (fora de `[hidden]`) e acompanha quando o cabeçalho da conversa monta ou desmonta.
function useAncora(seletor, ativo) {
  const [ancora, setAncora] = useState(null)
  useEffect(() => {
    if (!ativo) { setAncora(null); return undefined }
    const achar = () => [...document.querySelectorAll(seletor)].find((n) => !n.closest('[hidden]')) ?? null
    setAncora(achar())
    const observador = new MutationObserver(() => { const nova = achar(); setAncora((atual) => (atual === nova ? atual : nova)) })
    observador.observe(document.body, { childList: true, subtree: true, attributes: true, attributeFilter: ['hidden'] })
    return () => observador.disconnect()
  }, [seletor, ativo])
  return ancora
}

function Coluna({ variante, titulo, contagem, semTitulo = false, children }) {
  return (
    <section className={`${css.coluna} ${css[variante]}`} aria-label={titulo}>
      {!semTitulo && <header className={css.tituloColuna}>
        {ICONE_DA_COLUNA[variante] && <Icone nome={ICONE_DA_COLUNA[variante]} tamanho={20} />}
        {titulo}
        {contagem != null && <span className={css.contagem}>{contagem}</span>}
      </header>}
      {children}
    </section>
  )
}

// Abaixo de 1024 px o topo não comporta todos os controles: fica Respostas prontas, que é o trabalho do
// dia, e o resto desce para este menu. Um gatilho, uma camada, nenhuma barra quebrada em três linhas.
// Rodada 5 (seção 1, passo zero): "Canais" saiu daqui (e do topo largo) — o canal vira chip dentro
// do próprio Balcão, e "Dois lugares para a mesma pergunta" era exatamente o problema que a direção
// resolveu.
// #2232 (M1 a M4): navegação primeiro (Módulos, Entregas, Cozinha, Gestão, Ajuda), tema com a opção
// ativa marcada, sem o resumo "Hoje" (o Início mostra) e, no celular, como folha inferior sem rolagem.
// Os grupos moram em `menuMais.js` (puro, provado em `prova-2232-topo.mjs`).
function MenuMais({
  refBotao, aoAbrirEntregas, aoAbrirGestao, aoAbrirAjuda, atendente = null, celular = false,
  lojaAberta = null, aoAlternarLoja,
}) {
  const { permite, aoSair, sessaoPersistente, conta } = useAcessoModulos()
  const [tema] = useTema()

  const grupos = gruposDoMenuMais({ tema, permite, aoSair, sessaoPersistente, atendente, casa: conta?.casa, celular, lojaAberta })

  function escolher(item) {
    if ([CHAVES_DO_MENU.entregas, CHAVES_DO_MENU.gestao, CHAVES_DO_MENU.ajuda].includes(item.chave)) refBotao.current?.focus()
    if (item.chave === CHAVES_DO_MENU.modulos) window.location.hash = HASH_HALL
    if (item.chave === CHAVES_DO_MENU.entregas) aoAbrirEntregas()
    if (item.chave === CHAVES_DO_MENU.cozinha) abrirCozinha()
    // Regressão da rodada 13 (achado da validação independente): "Gestão" tinha ganhado botão próprio
    // no topo compacto e a 390 px isso empurrava "Mais" para fora da tela. O caminho para Gestão no
    // celular/tablet estreito passa só por aqui.
    if (item.chave === CHAVES_DO_MENU.gestao) aoAbrirGestao()
    if (item.chave === CHAVES_DO_MENU.ajuda) aoAbrirAjuda()
    if (item.chave === CHAVES_DO_MENU.claro) trocarTema('light')
    if (item.chave === CHAVES_DO_MENU.escuro) trocarTema('dark')
    if (item.chave === CHAVES_DO_MENU.sair) aoSair?.()
    if (item.chave === CHAVES_DO_MENU.loja) aoAlternarLoja?.()
  }

  // `portal` (rodada 9, achado 1 da banca estética) vem do MenuDeAcoes: `.topo` tem backdrop-filter,
  // que vira containing block de position:fixed e fazia o menu nascer fora da tela no celular.
  return <MenuDeAcoes refGatilho={refBotao} rotulo="Mais opções" tom="secundario" grupos={grupos} aoEscolherGrupo={escolher} />
}

// Mantém o atendimento aberto. O KDS da API continua usando a rota protegida do módulo.
function abrirCozinha() {
  const destino = FONTE_API ? HASH_MODULO_COZINHA : '#/cozinha'
  const janela = window.open(destino, JANELA_COZINHA, 'width=1280,height=900')
  // Issue #40 (rodada 13, achado da varredura): popup bloqueado devolve
  // `null` e nada acontece. Cai para a mesma aba: `App.jsx` agora reage à
  // troca de hash (useHash), então a Cozinha aparece de qualquer jeito.
  if (!janela) window.location.hash = destino
}

// Estado da loja (pedido do dono, 24/09/2026): um toque, sempre visível no topo. Mostra o efetivo
// (horário configurado combinado com o estado manual, dominio/funcionamento.js), não só o que ela
// tocou por último, porque "Estado visível sempre" é sobre o que vale agora.
//
// #2232 (L1): "Aberta" sozinho não dizia de quê. O texto é "Loja aberta"/"Loja fechada" em qualquer
// largura (no celular quebra em duas linhas curtas), com o ponto de estado; a cor nunca informa
// sozinha. Fechar pede confirmação em `ConteudoMoldura`; abrir não.
function ControleLoja({ aberta, aoAlternar }) {
  const nome = aberta ? 'Loja aberta' : 'Loja fechada'
  return (
    <button
      type="button"
      className={`${css.controleLoja} ${aberta ? css.topoAberta : css.topoFechada}`}
      aria-pressed={aberta}
      title={aberta ? 'Fechar a loja (pede confirmação)' : 'Abrir a loja'}
      onClick={aoAlternar}
    >
      <span className={css.lojaPonto} aria-hidden="true" />
      <span className={css.lojaTexto}>{nome}</span>
    </button>
  )
}

const MODULO_ATENDIMENTO = moduloPorId('atendimento')
const MODULO_COZINHA = moduloPorId('cozinha')

// #3419: Cozinha e Respostas prontas do topo navegam, como no trilho (link com cara de botão).
const HASH_COZINHA = hashDoModulo('cozinha')
const HASH_RESPOSTAS = hashDoModulo('atendimento', 'respostas')
const classeDeBotao = (variante, extra = '') => [cssBotao.botao, cssBotao[variante], extra].filter(Boolean).join(' ')

// `noTrilho` (#3419): no desktop o trilho mostra os lugares (marca, Cozinha, Respostas, Ajuda e conta moram nele); o
// topo fica só com os comandos do Atendimento, o nome do lugar à vista e a Disposição.
function Cabecalho({
  aberta, aoAlternarLoja, aoAbrirGestao, aoAbrirEntregas, aoAbrirAjuda, atendente = null,
  noTrilho = false, disposicao = null,
}) {
  const { permite, notificacoes, busca, aoSair, sessaoPersistente, conta } = useAcessoModulos()
  const compacto = useTopoCompacto()
  const tamanho = useTamanhoTela()
  const celular = tamanho === CELULAR
  const botaoMaisRef = useRef(null)

  return (
    <header className={css.topo}>
      {/* #1582: entre 1024 e 1179 px não há menu Mais nem trilho; a marca é o caminho ao hall,
          como no trilho do desktop. */}
      {/* #3417: no tablet o trilho não aparece; o Menu abre o trilho num modal, no lugar da marca (o Início está nele). */}
      {noTrilho ? null : tamanho === TABLET ? <MenuDoTrilho onde="balcao" fonteApi={FONTE_API} aoAbrirAjuda={aoAbrirAjuda} /> : (
        <a className={css.marca} href={HASH_HALL} aria-label={`Ir para o ${NOME_INICIO}`} title={NOME_INICIO}>
          <Marca compacta />
        </a>
      )}
      <h1 className={noTrilho ? css.nomeDoLugar : 'sr'}>{MODULO_ATENDIMENTO.nome}</h1>
      {!celular && <ControleLoja aberta={aberta} aoAlternar={aoAlternarLoja} />}
      <div className={css.controles}>
        {/* O Sininho é o primeiro do grupo (seção 8 da direção visual). */}
        <Sininho comRotulo={!compacto} />
        {busca}
        {notificacoes}
        {/* #2232 (L2): no celular a Cozinha era um ícone solto; ela passa a item com nome no Mais. */}
        {!celular && !noTrilho && permite('cozinha') && <a className={classeDeBotao('texto')} href={HASH_COZINHA}>
          <IconeDoModulo modulo={MODULO_COZINHA} tamanho={20} />Cozinha
        </a>}
        {/* #3282: no celular as respostas prontas ficam em Ajustes. */}
        {!celular && !noTrilho && <a className={classeDeBotao('secundario', css.respostas)} href={HASH_RESPOSTAS} aria-label={NOME_RESPOSTAS}>
          <span className={css.respostaTexto}>
            <IconeDoModulo modulo={MODULO_ATENDIMENTO} telaId="respostas" tamanho={20} />
            <span className={css.rotuloLongo}>{NOME_RESPOSTAS}</span>
            <span className={css.rotuloCurto} aria-hidden="true">Respostas</span>
          </span>
        </a>}
        {/* Casca da rodada 13 (issue das 5 frentes): mesmo lugar de
            Respostas prontas, ao lado dela. Rodada 13, achado da validação
            independente: no topo COMPACTO este botão empurrava "Mais" para
            fora da tela a 390 px (issue de regressão). Só sobrevive aqui no
            topo largo (tablet 1024-1179 px, sem MenuMais); no compacto,
            Gestão mudou para dentro do Mais logo abaixo. */}
        {!compacto && (
          <Botao icone="painel" onClick={aoAbrirGestao} aria-label="Gestão" aria-haspopup="dialog">
            <span className={css.rotuloLongo}>Gestão</span>
            <span className={css.rotuloCurto} aria-hidden="true">Gestão</span>
          </Botao>
        )}
        {compacto ? (
          <MenuMais
            refBotao={botaoMaisRef}
            aoAbrirEntregas={aoAbrirEntregas}
            aoAbrirGestao={aoAbrirGestao}
            aoAbrirAjuda={aoAbrirAjuda}
            atendente={atendente}
            celular={celular}
            lojaAberta={aberta}
            aoAlternarLoja={aoAlternarLoja}
          />
        ) : noTrilho ? (
          <>{permite('entregas') && <ResumoEntregas aoAbrir={aoAbrirEntregas} />}{disposicao}</>
        ) : (
          // Rodada 2: a ocupação das janelas mora no topo, porque capacidade
          // estourada é a coisa que ela mais teme e não pode custar dois cliques.
          <>{permite('entregas') && <ResumoEntregas aoAbrir={aoAbrirEntregas} />}
            <Botao variante="texto" icone="ajuda" aria-haspopup="dialog" onClick={aoAbrirAjuda}>Ajuda</Botao>
            {/* #1242 (D1): no tablet largo o Sair mora no avatar, como no trilho do desktop. */}
            <MenuDaConta nome={atendente} detalhe={conta?.casa} aoSair={aoSair} lado="abaixo"
              rotuloSair={sessaoPersistente ? 'Sair deste aparelho' : 'Sair'}/></>
        )}
      </div>
    </header>
  )
}

// Disposição das colunas (desktop). #2762: ícone próprio (Gestão já usa `painel`) e camada de 300 px medida pelo
// Popover (`abaixo`). #3419: mora no topo do Atendimento, no fim dos comandos; a camada se prende à borda direita.
function DisposicaoConversas({ larguras, aoRedimensionar }) {
  const [aberto, setAberto] = useState(false)
  return <span className={css.disposicao}>
    <Botao variante="texto" icone="modelo" aria-expanded={aberto} aria-haspopup="dialog" onClick={() => setAberto(!aberto)}>Disposição</Botao>
    {aberto && <Popover rotulo="Disposição das conversas" papel="dialog" portal posicao="abaixo" alinhamento="direita" largura={300} aoFechar={() => setAberto(false)}>
      <div className={css.ajusteDisposicao}>
        <strong>Seu espaço de trabalho</strong>
        <label>Conversas <output>{larguras.balcao} px</output>
          <input aria-label="Largura de Conversas" type="range" min="244" max={MAXIMO.balcao} step="1" value={larguras.balcao} onChange={e => aoRedimensionar('balcao', Number(e.target.value))} />
        </label>
        <label>Ficha <output>{larguras.ficha} px</output>
          <input aria-label="Largura da ficha" type="range" min="292" max={MAXIMO.ficha} step="1" value={larguras.ficha} onChange={e => aoRedimensionar('ficha', Number(e.target.value))} />
        </label>
        {/* #3265: restaurar desfaz a escolha; a coluna volta a acompanhar a tela (o padrão muda com ela). */}
        <Botao variante="texto" onClick={() => { aoRedimensionar('balcao', null); aoRedimensionar('ficha', null) }}>Restaurar disposição</Botao>
        <small>Guardado neste aparelho. Você também pode arrastar as divisórias.</small>
      </div>
    </Popover>}
  </span>
}

function Gaveta({ titulo, aoFechar, children }) {
  const painel = useRef(null)
  // Crítica r5 (P1): a ficha é a gaveta inteira do palco, não um painel entre o cabeçalho da conversa e o campo
  // (lá ela ficava com 291 px a 768 e 72 px de rolagem). Altura do palco, encostada à direita.
  const medir = () => {
    const palco = document.getElementById('conteudo-principal')?.getBoundingClientRect()
    const largura = Math.min(480, window.innerWidth - 16)
    const y = Math.max(8, (palco?.top ?? 72) + 8)
    const fundo = Math.min(window.innerHeight, palco?.bottom ?? window.innerHeight) - 8
    return { x: window.innerWidth - largura - 8, y, largura, altura: Math.max(240, fundo - y) }
  }
  const [posicao, setPosicao] = useState(medir)
  useLayoutEffect(() => {
    const ajustar = () => setPosicao(antes => {
      const p = medir()
      return ['x', 'y', 'largura', 'altura'].every(c => p[c] === antes[c]) ? antes : p
    })
    ajustar()
    return observarAreaDosPaineis(ajustar, painel.current)
  }, [])
  useEffect(() => { painel.current?.querySelector('[data-fechar-ficha]')?.focus({ preventScroll: true }) }, [])
  return (
    <dialog ref={painel} open aria-modal="false" aria-label={titulo} className={css.gaveta}
      style={{ left: posicao.x, top: posicao.y, width: posicao.largura, height: posicao.altura }}
      onKeyDown={e => { if (e.key === 'Escape' && !e.defaultPrevented && e.target.closest('dialog') === e.currentTarget) {
        e.preventDefault(); e.stopPropagation(); aoFechar()
      } }}>
      <div className={css.conteudoGaveta}>{children}</div>
      <AvisoDaAcaoApi />
    </dialog>
  )
}

// Três arranjos para o mesmo conteúdo. Os painéis não sabem em qual estão.
export function Moldura(props) {
  const { selecionada } = useAtendimento()
  const selecionadaId = selecionada?.id ?? null
  const solicitacaoPainel = props.solicitacaoPainel ?? null
  const [aba, setAba] = useState('balcao')
  const [selecaoDaAba, setSelecaoDaAba] = useState(selecionadaId)
  const [pedidoDaAba, setPedidoDaAba] = useState(solicitacaoPainel)
  if (selecionadaId !== selecaoDaAba) {
    setSelecaoDaAba(selecionadaId)
    if (selecionadaId?.startsWith('sim-')) setAba('atendimento')
  }
  if (solicitacaoPainel !== pedidoDaAba) {
    setPedidoDaAba(solicitacaoPainel)
    if (solicitacaoPainel) setAba(solicitacaoPainel.aba)
  }
  return <MesaDeNotas visivel={props.tamanho !== CELULAR || aba !== 'balcao'}>
    <ConteudoMoldura {...props} aba={aba} setAba={setAba} />
  </MesaDeNotas>
}

function ConteudoMoldura({
  tamanho, aba, setAba, aoAbrirNota, aoAbrirGaleria, aoAbrirBiblioteca, aoAbrirCardapio, aoAbrirGestao,
  aoAbrirEntregas, aoAbrirAjuda, aoRascunho, larguras, largurasPadrao = larguras, aoRedimensionar, cardapioAberto = null,
  slotEditorNota, editorNotaVisivel = false, notaEmRascunho = false, solicitacaoPainel = null,
}) {
  const {
    selecionada, conversas, agora, aberta, fonteApi, sessao, marcarPainelDaConversa,
    funcionamento, assumidas, horarioDaLoja,
  } = useAtendimento()
  const { janelas } = useCatalogo()
  const atendente = fonteApi ? (sessao?.usuario?.nome ?? null) : 'Thatiane'
  const { alternarLoja } = useAcoes()
  // #2232 (L1): fechar a loja pede confirmação; abrir não. No modo API, dentro do horário, o gesto de
  // fechar já é um diálogo com justificativa (aplicacao/api/expediente.js) e não se pergunta duas vezes.
  const [confirmandoFechar, setConfirmandoFechar] = useState(false)
  const alternarComConfirmacao = () => {
    if (fechamentoPedeConfirmacao({ aberta, fonteApi, agora, funcionamento })) setConfirmandoFechar(true)
    else alternarLoja(agora)
  }
  const confirmarFechamento = () => {
    setConfirmandoFechar(false)
    alternarLoja(agora)
  }
  const confirmacaoDeFechar = confirmandoFechar && (
    <Modal
      titulo="Fechar a loja?"
      descricao="Os clientes passam a receber a mensagem de loja fechada até você abrir de novo."
      aoFechar={() => setConfirmandoFechar(false)}
      rodape={(
        <>
          <Botao variante="texto" onClick={() => setConfirmandoFechar(false)}>Cancelar</Botao>
          <Botao variante="perigo" onClick={confirmarFechamento}>Fechar loja</Botao>
        </>
      )}
    />
  )
  // L11: a aba Conversas conta só o que pede ação, o mesmo critério de "Precisa de você" do Balcão.
  const precisamDeVoce = contarPrecisaDeVoce(conversas, agora, assumidas, aberta, janelas, horarioDaLoja)
  const [pedidoPainelVisto, setPedidoPainelVisto] = useState(solicitacaoPainel)
  const [fichaSolicitada, setFichaSolicitada] = useState(null)
  const [gavetaAberta, setGavetaAberta] = useState(false)
  const botaoFichaRef = useRef(null)
  const ancoraFicha = useAncora('[data-ancora-ficha]', tamanho === TABLET)

  const irParaAtendimento = useCallback(() => setAba('atendimento'), [setAba])
  // #3282: a seta da conversa do celular volta à lista e devolve o foco ao cartão da conversa aberta.
  const voltarParaAsConversas = useCallback(() => {
    setAba('balcao')
    requestAnimationFrame(() => document.querySelector('button[aria-current="true"]')?.focus())
  }, [setAba])
  // #2185 (F8): sino, aviso na tela e "Não entregues" abrem a conversa por fora da lista; no celular a tela
  // da conversa é uma aba, e sem este passo a atendente seguia na lista com a conversa só marcada.
  useAoAbrirConversa(() => { if (tamanho === CELULAR) setAba('atendimento') })
  // #2185 (F24): pagamento só conta como visto com o painel da conversa na tela.
  const painelDaConversaNaTela = tamanho !== CELULAR || aba === 'atendimento'
  useEffect(() => {
    marcarPainelDaConversa?.(painelDaConversaNaTela)
    return () => marcarPainelDaConversa?.(false)
  }, [painelDaConversaNaTela, marcarPainelDaConversa])

  const selecionadaId = selecionada?.id ?? null
  const acaoCompartilhar = selecionada && <CompartilharComanda key={'compartilhar-' + selecionada.id} conversa={selecionada} />
  const [selecaoVista, setSelecaoVista] = useState(selecionadaId)
  if (selecionadaId !== selecaoVista) {
    setSelecaoVista(selecionadaId)
    setFichaSolicitada(null)
  }
  if (solicitacaoPainel !== pedidoPainelVisto) {
    setPedidoPainelVisto(solicitacaoPainel)
    if (solicitacaoPainel) {
      setFichaSolicitada(solicitacaoPainel.aba === 'ficha' ? solicitacaoPainel : null)
      if (solicitacaoPainel.aba === 'ficha' && tamanho === TABLET) setGavetaAberta(true)
    }
  }
  const solicitacaoDaFicha = { solicitacaoFicha: fichaSolicitada, aoConsumirSolicitacaoFicha: () => setFichaSolicitada(null) }

  const fecharGaveta = useCallback(() => {
    setGavetaAberta(false)
    botaoFichaRef.current?.focus()
  }, [])

  // Frente C da #1889: cada coluna do Balcão dentro do seu limite de erro (LimiteDeErro).
  const atendimento = (
    <LimiteDeErro parte="Conversa">
      <PainelAtendimento
        aoAbrirNota={aoAbrirNota}
        aoAbrirGaleria={aoAbrirGaleria}
        aoAbrirBiblioteca={aoAbrirBiblioteca}
        slotEditorNota={slotEditorNota}
        editorNotaVisivel={editorNotaVisivel}
        notaEmRascunho={notaEmRascunho}
        visivel={tamanho === DESKTOP || tamanho === TABLET || aba === 'atendimento'}
        focarAoTrocar={tamanho !== DESKTOP && tamanho !== TABLET}
        aoVoltar={tamanho === CELULAR ? voltarParaAsConversas : null}
      />
    </LimiteDeErro>
  )
  const cabecalho = (
    <Cabecalho
      aberta={aberta}
      aoAlternarLoja={alternarComConfirmacao}
      aoAbrirGestao={aoAbrirGestao}
      aoAbrirEntregas={aoAbrirEntregas}
      aoAbrirAjuda={aoAbrirAjuda}
      atendente={atendente}
    />
  )

  if (tamanho === DESKTOP) {
    // Largura de Balcão e Ficha por variável CSS própria da moldura (seção 9):
    // só aqui elas saem do padrão de 320 px do tokens.css. Alça só existe no
    // layout de três colunas; na gaveta e no celular a largura não se aplica.
    const estiloLarguras = {
      '--largura-balcao': `${cardapioAberto === 'esquerda' ? balcaoComCardapio(larguras) : larguras.balcao}px`,
      '--largura-ficha': `${cardapioAberto === 'direita' ? fichaComCardapio(larguras) : larguras.ficha}px`,
    }
    return (
      <div className={`${css.app} ${css.appTrilho}`} style={estiloLarguras}>
        {/* #3004, #3419: o trilho é o `TrilhoDoConsole`, o mesmo do Início e dos módulos, só com lugares. Os comandos do
            Atendimento ficam no topo da coluna do palco. */}
        <TrilhoDoConsole onde="balcao" fonteApi={FONTE_API} rotuloNav="Navegação" atendente={atendente} aoAbrirAjuda={aoAbrirAjuda} />
        <div className={css.colunaDoPalco}>
        <Cabecalho
          aberta={aberta}
          aoAlternarLoja={alternarComConfirmacao}
          aoAbrirGestao={aoAbrirGestao}
          aoAbrirEntregas={aoAbrirEntregas}
          aoAbrirAjuda={aoAbrirAjuda}
          atendente={atendente}
          noTrilho
          disposicao={<DisposicaoConversas larguras={larguras} aoRedimensionar={aoRedimensionar} />}
        />
        <main className={`${css.palco} ${css.palcoTres}`} tabIndex={-1} data-inicio-tela data-palco-atendimento="" id="conteudo-principal" aria-label="Atendimento">
          {/* Sem contagem ao lado do título (seção 1, corte #11): a aba
              "Precisa de você"/"Todas" já conta, duas vezes é ruído. */}
          <Coluna variante="entrada" titulo="Conversas" semTitulo>
            <LimiteDeErro parte="Lista de conversas"><PainelConversas buscaDeClientes={ChamarClientes} /></LimiteDeErro>
          </Coluna>
          <AlcaLargura
            rotulo="Redimensionar Conversas"
            valor={larguras.balcao}
            min={244}
            max={MAXIMO.balcao}
            padrao={largurasPadrao.balcao}
            aoMudar={(valor) => aoRedimensionar('balcao', valor)}
            aoRestaurar={() => aoRedimensionar('balcao', null)}
          />
          <section className={`${css.coluna} ${css.centro}`} aria-label="Conversa">{atendimento}</section>
          <AlcaLargura
            rotulo="Redimensionar ficha"
            valor={larguras.ficha}
            min={292}
            max={MAXIMO.ficha}
            padrao={largurasPadrao.ficha}
            invertida
            aoMudar={(valor) => aoRedimensionar('ficha', valor)}
            aoRestaurar={() => aoRedimensionar('ficha', null)}
          />
          <Coluna variante="ficha" titulo="Ficha" semTitulo>
            <div className={css.painelFicha}><LimiteDeErro parte="Resumo"><PainelFicha aoAbrirCardapio={aoAbrirCardapio} aoAbrirNota={aoAbrirNota} aoRascunho={aoRascunho} acaoCompartilhar={acaoCompartilhar} {...solicitacaoDaFicha} /></LimiteDeErro></div>
            {/* #1474: lugar da fila de canhotos (FilaCanhotos), no pé da Ficha e no fluxo da
                coluna: a pílula não cobre mais o título nem o topo da coluna. Vazio, não ocupa. */}
            <div className={css.slotFila} data-fila-canhotos="" />
          </Coluna>
        </main>
        </div>
        {confirmacaoDeFechar}
      </div>
    )
  }

  if (tamanho === TABLET) {
    return (
      <div className={css.app}>
        {cabecalho}
        <main className={css.palco} tabIndex={-1} data-inicio-tela data-palco-tablet="" id="conteudo-principal" aria-label="Atendimento">
          <Coluna variante="entrada" titulo="Conversas" semTitulo>
            <LimiteDeErro parte="Lista de conversas"><PainelConversas buscaDeClientes={ChamarClientes} /></LimiteDeErro>
            {/* #3392 (r10, H8): sem rodapé de largura inteira, a pílula mora no pé da fila e a conversa ganha a altura dele. */}
          </Coluna>
          <section className={`${css.coluna} ${css.centro}`} aria-label="Conversa">{atendimento}</section>
          {gavetaAberta && (
            <Gaveta titulo="Ficha" aoFechar={fecharGaveta}>
              <LimiteDeErro parte="Resumo"><PainelFicha aoAbrirCardapio={() => { fecharGaveta(); aoAbrirCardapio() }} aoAbrirNota={aoAbrirNota} aoRascunho={aoRascunho} acaoCompartilhar={acaoCompartilhar}
                {...solicitacaoDaFicha} acoesCabecalho={<BotaoIcone icone="fechar" rotulo="Fechar Ficha" data-fechar-ficha onClick={fecharGaveta} />} /></LimiteDeErro>
            </Gaveta>
          )}
        </main>
        <div className={css.slotFila} data-fila-canhotos="" />
        {/* #3392 (r10, H8): o rodapé de 56 px saiu. A Ficha da conversa aberta mora no cabeçalho dela,
            e a conversa fica com a altura toda. O nome segue no nome acessível ("Ficha de X"). */}
        {ancoraFicha && selecionada && createPortal(
          <Botao ref={botaoFichaRef} variante="secundario" icone="ficha" aria-haspopup="dialog" onClick={() => setGavetaAberta(true)}
            aria-label={`Ficha de ${apresentacaoDoNome(nomeDaConversa(selecionada), { comanda: selecionada.numeroComanda }).rotulo}`}>
            Ficha
          </Botao>,
          ancoraFicha,
        )}
        {confirmacaoDeFechar}
      </div>
    )
  }

  const painelDaAba = {
    balcao: <LimiteDeErro parte="Lista de conversas"><PainelConversas aoAbrir={irParaAtendimento} buscaDeClientes={ChamarClientes} /></LimiteDeErro>,
    atendimento,
    ficha: <LimiteDeErro parte="Resumo"><PainelFicha aoAbrirCardapio={aoAbrirCardapio} aoAbrirNota={aoAbrirNota} aoRascunho={aoRascunho} acaoCompartilhar={acaoCompartilhar}
      visivel={aba === 'ficha'} comandaVisivel={aba === 'ficha' || aba === 'atendimento'} {...solicitacaoDaFicha} /></LimiteDeErro>,
  }

  return (
    <div className={css.app}>
      {aba === 'balcao' && cabecalho}
      {/* Sem rolagem nesta seção: cada painel tem a área rolável dele por
          dentro, e é isso que mantém o composer preso no pé do celular. */}
      <main className={css.palco} tabIndex={-1} data-inicio-tela id="conteudo-principal" aria-label="Atendimento">
        <section
          className={`${css.coluna} ${css.centro}`}
          role="tabpanel"
          id="painel-da-aba"
          aria-labelledby={`aba-${aba}`}
          tabIndex={0}
        >
          {Object.entries(painelDaAba).map(([id, painel]) => (
            <div key={id} hidden={aba !== id} data-painel-mobile={id}
              style={aba === id ? { display: 'contents' } : undefined}>{painel}</div>
          ))}
        </section>
      </main>
      <div className={css.slotFila} data-fila-canhotos="" />
      <BarraDeAbas
        ativa={aba}
        aoTrocar={setAba}
        abas={abasDoCelular(precisamDeVoce)}
      />
      {confirmacaoDeFechar}
    </div>
  )
}
