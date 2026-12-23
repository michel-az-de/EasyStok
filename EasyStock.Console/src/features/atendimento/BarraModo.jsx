import { useEffect, useRef, useState } from 'react'
import { atalhoLivre } from '../../aplicacao/atalhoDeTecla'
import { Botao } from '../../componentes/Botao'
import { Icone } from '../../componentes/Icone'
import { Modal } from '../../componentes/Modal'
import { Pilula } from '../../componentes/Pilula'
import { Tooltip } from '../../componentes/Tooltip'
import { apresentacaoDoModo, partesDoAvisoDeRestricao } from '../../dominio/resumoDoModo'
import { useAssumirSemRepetir } from './useAssumirSemRepetir'
import css from './atendimento.module.css'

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
export function BarraModo({ conversa, pausado, bloqueada = false, podeReabrir = true, agora = null, motivo, acoes, aoAssumir, assumirSemRepetir, noCabecalho = false }) {
  const [confirmando, setConfirmando] = useState(null)
  const proprio = useAssumirSemRepetir()
  const { assumindo, assumir: assumirUmaVez } = assumirSemRepetir ?? proprio
  const { resumo, faixa, linha, mostrarLinha } = apresentacaoDoModo(conversa, pausado, bloqueada, { podeReabrir, agora, motivo })
  // #3374 (C10): `A` assume pelo mesmo botão (o clique cobre o "Assumir?" de conversa de colega). Só com o foco fora de campo,
  // menu e janela, sem modificador: no campo de mensagem o A continua sendo letra. A dica vai no botão.
  const botaoAssumir = useRef(null)
  const podeAssumir = Boolean(acoes.assumir)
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

  return (
    <section className={`${css.modo} ${noCabecalho ? css.modoNoCabecalho : ''}`} data-controle-conversa aria-label="Quem responde esta conversa">
      <div className={css.modoLinha}>
        {/* #2420: título em negrito e motivo embaixo; o " · " fica para o leitor de tela ler a frase inteira. */}
        {faixa ? (
          // #4003: igual ao motivo à vista, a dica só abre com o texto cortado; diferente dele, a frase da passagem traz a hora: com hora a dica abre sempre; sem hora, só com o texto cortado (#4026).
          <Tooltip texto={faixa.longo} soSeCortado={!faixa.hora}>
            <p className={css.faixaTransferencia}>
              <Icone nome="hand" className={css.faixaIcone} />
              <span className={css.faixaTexto}>
                <strong>{faixa.titulo}</strong><span className="sr"> · </span><span className={css.faixaMotivo}>{faixa.motivo}</span>
              </span>
            </p>
          </Tooltip>
        ) : (
          <Tooltip texto={resumo.detalhe}><span className={css.modoEstado}><Pilula tom={resumo.tom} fina ponto>{resumo.rotulo}</Pilula></span></Tooltip>
        )}
        {/* #3384 (r4 P1-3): a restrição alimentar é o que não pode escapar; a frase ganha o tom de aviso, não só a pílula. */}
        {!faixa && (
          <Tooltip texto={(linha === resumo.linha && resumo.detalhe) || linha}>
            <p className={!mostrarLinha ? 'sr' : resumo.motivo === 'restricao' ? `${css.modoTexto} ${css.modoTextoAviso}${resumo.tom === 'perigo' ? ` ${css.modoTextoRisco}` : ''}` : css.modoTexto}>
              {mostrarLinha && resumo.motivo === 'restricao'
                ? <><span className={css.modoEssencial}><Icone nome="alerta" className={css.modoTextoIcone} />{partesDoAvisoDeRestricao(linha).essencial}</span>{partesDoAvisoDeRestricao(linha).resto && <span className={css.modoResto}>{partesDoAvisoDeRestricao(linha).resto}</span>}</>
                : linha}
            </p>
          </Tooltip>
        )}
        {acoes.assumir && (
          <Botao
            ref={botaoAssumir} aria-keyshortcuts="A"
            variante="primario" className={css.modoAssumir} disabled={assumindo.has(conversa.id)}
            aria-haspopup={acoes.confirmarAoAssumir ? 'dialog' : undefined}
            onClick={acoes.confirmarAoAssumir ? () => setConfirmando({ conversaId: conversa.id }) : assumir}
          >
            Assumir conversa <kbd className={css.teclaNoBotao} aria-hidden="true">A</kbd>
          </Botao>
        )}
      </div>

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
