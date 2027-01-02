import { useEffect, useMemo, useRef, useState } from 'react'
import { atalhoLivre } from '../../aplicacao/atalhoDeTecla'
import { Botao } from '../../componentes/Botao'
import { Icone } from '../../componentes/Icone'
import { Modal } from '../../componentes/Modal'
import { Tooltip } from '../../componentes/Tooltip'
import { lerRestricoes, linhasDeRestricao } from '../../dominio/restricaoDita'
import { apresentacaoDoModo, quemAtende } from '../../dominio/resumoDoModo'
import { useAssumirSemRepetir } from './useAssumirSemRepetir'
import css from './atendimento.module.css'

// #4026: sem informação além da frase à vista, a dica só abre com o texto cortado.
function LinhaDeAviso({ frase, dica, restricao = false }) {
  return (
    <Tooltip texto={dica || frase} soSeCortado={!dica}>
      <p className={restricao ? `${css.avisoDaConversa} ${css.avisoDeRisco}` : css.avisoDaConversa} data-aviso-conversa>
        {restricao && <Icone nome="alerta" tamanho={16} />} {frase}
      </p>
    </Tooltip>
  )
}

// #4219: lê todas as falas da pessoa, então só refaz a conta quando elas mudam, e não a cada tecla.
function RestricaoDita({ conversa, anteriores, motivo, agora }) {
  const leitura = useMemo(() => lerRestricoes(conversa, anteriores), [conversa, anteriores])
  return linhasDeRestricao(leitura, motivo, agora ?? undefined).map(({ texto, detalhe }) => <LinhaDeAviso key={texto} frase={texto} dica={detalhe} restricao />)
}

// Quem responde esta conversa: o estado e, quando cabe, o Assumir. Uma linha, um lugar só, no topo
// da conversa (RN-04, D4). O que cada estado oferece vem de `acoesDaConversa`; Devolver e Concluir
// moram no menu ⋮ do cabeçalho (#2185: a faixa tinha um segundo menu para a mesma conversa).
//
// #2232 (A2): quando a conversa passa para a equipe, a faixa diz quem passou, por quê e quando, em
// vez da pílula "Passou para você". #2232 (A4): o Assumir é "Assumir conversa".
// O motivo da passagem fica à vista: "Passou para você" sem dizer "alergia a camarão" obrigava a
// procurar o porquê. A frase dos outros estados repetia a pílula e fica para o leitor de tela e a
// dica (#1442, #1870). Cadastro bloqueado é explicado junto do campo de mensagem.
//
// #3234 (C5): `noCabecalho` é o selo no cabeçalho (desktop, só a pílula e o Assumir). O Assumir em andamento
// vem do painel (`assumirSemRepetir`), porque a barra remonta ao mudar de lugar.
export function BarraModo({ conversa, anteriores, vencida = false, pausado, bloqueada = false, podeReabrir = true, agora = null, motivo, outroMotivo = null, acoes, aoAssumir, assumirSemRepetir, parte = 'controle' }) {
  const [confirmando, setConfirmando] = useState(null)
  const proprio = useAssumirSemRepetir()
  const { assumindo, assumir: assumirUmaVez } = assumirSemRepetir ?? proprio
  // #4219: a restrição tem a própria linha na faixa; embaixo dela vai o que a conversa pede além disso. A espera o cabeçalho já diz.
  const restricao = motivo?.chave === 'restricao'
  const alemDaRestricao = outroMotivo?.chave === 'esperando' ? null : outroMotivo
  const motivoDaLinha = restricao && parte === 'aviso' ? alemDaRestricao : motivo
  const { resumo, faixa, linha, mostrarLinha } = apresentacaoDoModo(conversa, pausado, bloqueada, { podeReabrir, agora, motivo: motivoDaLinha })
  // #3374 (C10): `A` assume pelo mesmo botão (o clique cobre o "Assumir?" de conversa de colega). Só com o foco fora de campo,
  // menu e janela, sem modificador: no campo de mensagem o A continua sendo letra. A dica vai no botão.
  const botaoAssumir = useRef(null)
  const podeAssumir = parte === 'controle' && Boolean(acoes.assumir)
  useEffect(() => {
    if (!podeAssumir) return undefined
    const ouvir = (e) => {
      if (e.key?.toLowerCase() !== 'a' || !atalhoLivre(e)) return
      const botao = botaoAssumir.current
      if (!botao || botao.disabled || botao.offsetParent === null) return
      e.preventDefault()
      botao.click()
    }
    document.addEventListener('keydown', ouvir)
    return () => document.removeEventListener('keydown', ouvir)
  }, [podeAssumir])

  function assumir() {
    setConfirmando(null)
    return assumirUmaVez(conversa.id, aoAssumir)
  }

  // #4070: a faixa saiu. No cabeçalho ficam quem está atendendo e o Assumir; embaixo, só o que precisa de atenção
  // (a restrição alimentar é segurança) sem passagem, que agora é uma linha dentro da conversa.
  if (parte === 'aviso') {
    // Na fila humana há passagem e a restrição ainda assim aparece: vem de `motivo`, que o resumo não usa nesse modo.
    return (
      <>
        <RestricaoDita conversa={conversa} anteriores={anteriores} agora={agora} motivo={motivo} />
        {!faixa && mostrarLinha && resumo.precisa && (
          <LinhaDeAviso frase={linha} dica={linha === resumo.linha && resumo.detalhe} />
        )}
      </>
    )
  }

  return (
    <section className={css.controle} data-controle-conversa aria-label="Quem responde esta conversa">
      <Tooltip texto={resumo.detalhe}><span className={css.quemAtende}>{quemAtende(resumo, vencida)}</span></Tooltip>
      {acoes.assumir && (
        <Botao
          ref={botaoAssumir} aria-keyshortcuts="A"
          variante="secundario" className={css.assumir} disabled={assumindo.has(conversa.id)}
          aria-haspopup={acoes.confirmarAoAssumir ? 'dialog' : undefined}
          onClick={acoes.confirmarAoAssumir ? () => setConfirmando({ conversaId: conversa.id }) : assumir}
        >
          Assumir <kbd className={css.teclaNoBotao} aria-hidden="true">A</kbd>
        </Botao>
      )}

      {confirmando?.conversaId === conversa.id && acoes.confirmarAoAssumir && (
        <Modal
          titulo="Assumir esta conversa?"
          descricao={`Ela está com ${conversa.responsavel ?? 'outro atendente'}. As próximas respostas passam a ser suas.`}
          aoFechar={() => setConfirmando(null)}
          rodape={(
            <>
              <Botao onClick={() => setConfirmando(null)}>Cancelar</Botao>
              <Botao variante="primario" onClick={assumir}>Assumir conversa</Botao>
            </>
          )}
        />
      )}
    </section>
  )
}
