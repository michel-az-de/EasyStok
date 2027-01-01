import { useEffect, useId, useLayoutEffect, useRef, useState } from 'react'
import { Botao } from './Botao'
import { BotaoIcone } from './BotaoIcone'
import css from './Modal.module.css'

// Camada sobreposta. Usa <dialog>.showModal(), que entrega trap de foco e
// fundo inerte pelo próprio navegador, em vez de imitar isso na mão.
// `largura` é opcional e vale um destes nomes (#2185, R14): `sm` (560, a padrão), `md` (760), `lg` (880) e
// `xl` (1120, só a ficha do cliente, #3387, que tem cartão e leitura lado a lado),
// definidos em `estilos/tokens.css`. Sem ela, o CSS padrão de `Modal.module.css` continua valendo. Um
// valor CSS qualquer ainda é aceito para as telas fora do Atendimento que ainda não migraram.
//
// `aoFechar` fica numa ref (rodada 8, defeito 65 "fora do escopo"): o efeito
// que chama showModal() só roda no mount, nunca de novo quando o pai
// re-renderiza e recria a função (ex.: `fechar` inline em App.jsx a cada
// tecla digitada). Antes, `[aoFechar]` nas deps fechava e chamava
// showModal() de novo a cada identidade nova, e showModal() sobe o dialog
// para o topo da pilha nativa (top layer, não CSS/z-index). Com um modal
// aberto de dentro deste (galeria → forma da peça, histórico → resumo do
// encerramento), o de fora reassumia o topo e escondia o de dentro, que
// seguia aberto e funcional, só invisível. Chamando showModal() uma vez só,
// o de fora nunca mais disputa o topo depois que o de dentro abre: o de
// dentro fica por cima, sai com o foco que showModal() já dá de graça, e Esc
// fecha só ele. A pilha de close-watcher nativa do navegador segue a mesma
// ordem do top layer.
//
// #2078 (B11/E4), dois ajustes opt-in para os modais de dinheiro, sem mudar os outros:
//   `focarCampo`: o foco vai para o campo marcado com `data-foco-inicial` (ou o primeiro campo), não
//     para o X, que o showModal() escolhe por ser o primeiro botão. Sem rolar a página.
//   `segurarFechamento`: com valor digitado, Esc e clique no fundo não fecham (perdiam o que ela
//     contou). O X e o Cancelar do rodapé continuam fechando: são gestos de propósito.
//
// #2258 (auditoria F4, T17): `confirmarDescarte` é o "Descartar alterações?" do sistema inteiro. Com
//   dado digitado, Esc, clique no fundo e o X não fecham calados nem descartam calados: o modal pergunta
//   ali mesmo, no rodapé (#4071), e o foco vai para "Continuar". O segundo Esc sai.
//   `segurarFechamento` segue para o caso em que nem descartar pode (envio em andamento).
export const LARGURAS_DO_MODAL = Object.freeze({ sm: 'var(--modal-sm)', md: 'var(--modal-md)', lg: 'var(--modal-lg)', xl: 'var(--modal-xl)' })

// #4071: o "Fechar"/"Cancelar" de um rodapé passa pelo mesmo caminho do Esc, do X e do clique fora.
export const pedirFechamento = (evento) => evento.currentTarget.closest('dialog')?.dispatchEvent(new Event('cancel', { cancelable: true }))
const CAMPO = 'input, textarea, select, [contenteditable="true"]'

// A pergunta que ocupa o lugar dos botões: "Sair sem salvar?" (#4071) e a ação sem volta que pede um segundo sim (#4133).
// O duplo clique que abriu a pergunta não a responde: o "sim" nasce no lugar do botão que acabou de ser clicado.
export function PerguntaNoRodape({ titulo, detalhe, className, voltar, confirmar, aoVoltar, aoConfirmar, varianteDoSim = 'perigo' }) {
  return (
    <div className={[css.pergunta, className].filter(Boolean).join(' ')} role="alert">
      <p className={detalhe ? css.perguntaLonga : undefined}>{titulo}{detalhe && <span>{detalhe}</span>}</p>
      {/* eslint-disable-next-line jsx-a11y/no-autofocus -- o foco vai para a opção que não perde nada */}
      <Botao variante="secundario" autoFocus onClick={aoVoltar}>{voltar}</Botao>
      <Botao variante={varianteDoSim} onClick={(evento) => { if (evento.detail <= 1) aoConfirmar() }}>{confirmar}</Botao>
    </div>
  )
}

// #3556: `voltarFecha` (a `ligarVoltarDaJanela`, passada por quem usa: componente não importa de aplicacao) dá à janela uma entrada no histórico, e o Voltar do navegador faz o que o Esc faz. Com outra
//   janela por cima, fecha só a de cima. A janela que fica liga de novo no mesmo popstate (a ligação anterior se gastou).
//
// #3518: janelas abertas, na ordem da pilha do navegador (cada uma entra ao chamar showModal()). Depois
// de uma reabertura um único Esc pode chegar a várias: só a do topo reage, e as de cima voltam para cima.
const abertas = []
// A janela rebaixada (a Ficha escondida atrás da página do Novo pedido) segue em `abertas` e não está por cima de nada.
export const janelaPorCima = (elemento) => {
  const topo = abertas.findLast((janela) => janela.matches(':modal'))
  return Boolean(topo) && !topo.contains(elemento)
}
// #4136: o elemento está na tela, sem outra janela por cima?
export const estaNaFrente = (elemento) => elemento?.getClientRects().length > 0 && !janelaPorCima(elemento)
// #3537 F11: o último foco dentro de cada janela, para quem a esconde e reabre (a página do Novo pedido sobre a Ficha).
export const ultimoFocoDoModal = new WeakMap()

export function Modal({
  titulo, descricao, aoFechar, rodape, largura, className, focarCampo = false, segurarFechamento = false, confirmarDescarte = false, children,
  // #3537: `telaCheia` ocupa a janela inteira; `focoDeVolta` é para quem remonta a janela e quer o foco na origem.
  telaCheia = false, focoDeVolta, voltarFecha,
}) {
  const id = useId()
  const dialogoRef = useRef(null)
  // Capture antes do commit: um campo com autoFocus já terá foco quando o efeito rodar.
  const focoAnterior = useRef(focoDeVolta ?? (typeof document === 'undefined' ? null : document.activeElement))
  const aoFecharRef = useRef(aoFechar)
  const segurarRef = useRef(segurarFechamento)
  const descarteRef = useRef(confirmarDescarte)
  const voltarRef = useRef(voltarFecha)
  const [perguntando, setPerguntando] = useState(false)
  const perguntandoRef = useRef(false)
  // #2258 (banca a11y): a pergunta guarda o campo que estava em edição; "Continuar editando" e Esc
  //   devolvem o foco a ele, em vez de deixá-lo cair no body quando a pergunta some.
  const campoAntesDaPergunta = useRef(null)
  const abrirPergunta = () => {
    const ativo = typeof document === 'undefined' ? null : document.activeElement
    // #4071: quem fecha pelo X ou pelo rodapé já tirou o foco do campo; vale o último que o teve.
    if (ativo?.matches?.(CAMPO)) campoAntesDaPergunta.current = ativo
    setPerguntando(true)
  }
  const voltarAEdicao = () => {
    setPerguntando(false)
    const dialogo = dialogoRef.current
    const campo = campoAntesDaPergunta.current?.isConnected ? campoAntesDaPergunta.current
      : dialogo?.querySelector('[data-foco-inicial]:not(:disabled), input:not(:disabled), select:not(:disabled), textarea:not(:disabled)')
    campo?.focus({ preventScroll: true })
  }
  // Só vale na abertura, como o foco que o showModal() dá.
  const focarCampoRef = useRef(focarCampo)
  // Grava a versão mais nova fora do corpo de render (linter: nada de ref
  // escrita durante o render), mas ainda síncrono, antes de qualquer clique.
  useLayoutEffect(() => {
    aoFecharRef.current = aoFechar; segurarRef.current = segurarFechamento; descarteRef.current = confirmarDescarte
    perguntandoRef.current = perguntando
  })
  // Sem nada digitado, a pergunta não tem mais objeto.
  const perguntaValida = perguntando && confirmarDescarte && !segurarFechamento

  useEffect(() => {
    const dialogo = dialogoRef.current
    const dialogoPai = dialogo.parentElement?.closest('dialog[open]')
    if (!dialogo.open) dialogo.showModal()
    abertas.push(dialogo)
    const focarNaAbertura = () => {
      // #2857 (V16): sem campo pedido, o foco inicial do showModal() cai no X e abre o tooltip "Fechar (Esc)"; vai para o título.
      if (!focarCampoRef.current && document.activeElement?.matches?.('[data-fechar-canto]')) {
        dialogo.querySelector('[data-titulo-do-dialogo]')?.focus({ preventScroll: true })
      }
      if (focarCampoRef.current) {
        const campo = dialogo.querySelector('[data-foco-inicial]:not(:disabled)')
          ?? dialogo.querySelector('input:not(:disabled), select:not(:disabled), textarea:not(:disabled)')
        campo?.focus({ preventScroll: true })
      }
    }
    focarNaAbertura()
    // Onde o foco estava dentro desta janela, para voltar para lá se ela precisar reabrir.
    let ultimoFoco = null
    const aoFocar = ({ target }) => {
      if (target.closest('dialog') !== dialogo) return
      ultimoFoco = target; ultimoFocoDoModal.set(dialogo, target)
      if (target.matches(CAMPO)) campoAntesDaPergunta.current = target
    }
    const reabrir = () => {
      const antes = ultimoFoco
      dialogo.showModal()
      focarNaAbertura()
      if (antes?.isConnected && !antes.matches('[data-fechar-canto]')) antes.focus({ preventScroll: true })
    }
    const janelasPorCima = () => abertas.slice(abertas.indexOf(dialogo) + 1)
    const aoSubir = () => { dialogo.close(); reabrir() }

    const fecharSeLivre = () => {
      if (segurarRef.current || !aoFecharRef.current) return
      if (descarteRef.current && !perguntandoRef.current) { abrirPergunta(); return }
      aoFecharRef.current()
    }
    // Sem ativação o Chromium não deixa cancelar e fecha em seguida: quem decide é o `close`, para um gesto
    // só nunca valer por dois.
    const aoCancelar = (evento) => { evento.preventDefault(); if (evento.cancelable !== false && janelasPorCima().length === 0) fecharSeLivre() }
    // Clique no ::backdrop chega no próprio <dialog>, nunca no conteúdo.
    // O duplo clique é um gesto só: o segundo não responde a pergunta que o primeiro abriu.
    const aoClicar = (evento) => { if (evento.target === dialogo && !(evento.detail > 1)) fecharSeLivre() }
    // #2078 (revisão R2): o Chromium só deixa cancelar o `cancel` com ativação do usuário desde o
    // último; o 2º Esc seguido fecha o dialog sozinho e o React seguia achando que estava aberto (folha
    // sumida, valor perdido).
    // #3518: o pai pode recusar o fechamento por conta própria (pergunta de saída, gravação em curso).
    // Por isso a janela volta a ser modal ANTES de o pai ser avisado; se ele desmontar, a limpeza a
    // fecha e devolve o foco, como no Esc.
    const aoFecharNativo = () => {
      // O close anterior pode chegar depois da reabertura (inclusive no StrictMode).
      if (dialogo.open) return
      const segura = segurarRef.current || descarteRef.current || !aoFecharRef.current
      if (dialogo.isConnected) reabrir()
      const porCima = janelasPorCima()
      if (porCima.length > 0) porCima.forEach((janela) => janela.dispatchEvent(new Event('janela:subir')))
      else if (!segura) aoFecharRef.current()
      else if (descarteRef.current && !segurarRef.current) {
        if (perguntandoRef.current) aoFecharRef.current?.()
        else abrirPergunta()
      }
    }
    dialogo.addEventListener('focusin', aoFocar)
    dialogo.addEventListener('janela:subir', aoSubir)
    dialogo.addEventListener('cancel', aoCancelar)
    dialogo.addEventListener('click', aoClicar)
    dialogo.addEventListener('close', aoFecharNativo)

    let desligarVoltar = null
    const ligarVoltar = () => { desligarVoltar = voltarRef.current(window, aoVoltar) }
    function aoVoltar() {
      const topo = janelasPorCima().at(-1)
      if (topo || segurarRef.current || !aoFecharRef.current || perguntandoRef.current || descarteRef.current) ligarVoltar()
      if (topo) topo.dispatchEvent(new Event('cancel', { cancelable: true }))
      else fecharSeLivre()
    }
    if (voltarRef.current) ligarVoltar()

    return () => {
      desligarVoltar?.()
      abertas.splice(abertas.indexOf(dialogo), 1)
      // Antes do close() abaixo: fechar ao desmontar não é o navegador fechando sozinho.
      dialogo.removeEventListener('close', aoFecharNativo)
      dialogo.removeEventListener('focusin', aoFocar)
      dialogo.removeEventListener('janela:subir', aoSubir)
      dialogo.removeEventListener('cancel', aoCancelar)
      dialogo.removeEventListener('click', aoClicar)
      if (dialogo.open) dialogo.close()
      // O nó que abriu pode ter desmontado. Sem isto o foco cairia no body.
      const anterior = focoAnterior.current
      const paiAberto = dialogoPai?.isConnected && dialogoPai.open ? dialogoPai : null
      if (anterior?.isConnected && anterior !== document.body && anterior !== document.documentElement
        && (!paiAberto || paiAberto.contains(anterior))) anterior.focus()
      else if (paiAberto) {
        const destino = paiAberto.querySelector('[data-foco-reserva]')
          ?? paiAberto.querySelector('button:not(:disabled), a[href], input:not(:disabled), select:not(:disabled), textarea:not(:disabled), [tabindex="0"]')
          ?? paiAberto
        destino.focus()
      } else document.querySelector('[data-foco-reserva]')?.focus()
    }
  }, [])

  return (
    <dialog
      ref={dialogoRef}
      className={[css.caixa, telaCheia && css.telaCheia, className].filter(Boolean).join(' ')}
      style={largura ? { width: LARGURAS_DO_MODAL[largura] ?? largura } : undefined}
      aria-labelledby={`${id}-titulo`}
      aria-describedby={descricao ? `${id}-descricao` : undefined}
      aria-modal="true"
    >
      {/* Distingue fechar a janela de sair da sessão e do botão do rodapé. */}
      <BotaoIcone rotulo="Fechar janela" dica="Fechar (Esc)" icone="x" className={css.fecharCanto} data-fechar-canto disabled={!aoFechar}
        onClick={() => { if (confirmarDescarte && !segurarFechamento && !perguntaValida) abrirPergunta(); else aoFechar?.() }} />
      {/* Integração: título e rodapé fora da rolagem. Folha comprida (resumo
          do Encerrar, canhoto) rolava o título para fora e escondia o botão de
          ação lá embaixo; agora só o miolo rola. */}
      <h2 id={`${id}-titulo`} className={css.titulo} tabIndex={-1} data-titulo-do-dialogo>{titulo}</h2>
      <div className={css.conteudo}>
        {descricao && <p id={`${id}-descricao`} className={css.sub}>{descricao}</p>}
        {children}
      </div>
      {/* #4071: a pergunta ocupa o lugar dos botões. Eles seguem montados (escondidos) e seguram a altura:
          nada no miolo se mexe. */}
      {(rodape || perguntaValida) && (
        <div className={css.pe}>
          {rodape && <div className={`${css.rodape} ${perguntaValida ? css.encoberto : ''}`}>{rodape}</div>}
          {perguntaValida && (
            <PerguntaNoRodape titulo="Sair sem salvar?" voltar="Continuar" aoVoltar={voltarAEdicao}
              confirmar="Sair" aoConfirmar={() => { setPerguntando(false); aoFechar?.() }} />
          )}
        </div>
      )}
    </dialog>
  )
}
