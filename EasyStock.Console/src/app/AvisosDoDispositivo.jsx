import { useId, useRef, useState } from 'react'
import { useAtendimento } from '../aplicacao/contextos'
import { avisosDoDispositivo, resumoDoAviso } from '../dominio/avisoDoDispositivo'
import { destravarAudio } from '../infra/som'
import { Botao } from '../componentes/Botao'
import { BotaoIcone } from '../componentes/BotaoIcone'
import { Icone } from '../componentes/Icone'
import { RotuloCurto } from '../componentes/RotuloCurto'
import css from './faixaDeFalha.module.css'

export function AvisosDoDispositivo({ children, visitaSoNaMemoria = false }) {
  const { audioBloqueado, rascunhosSoNaMemoria, tentarGuardarRascunhos } = useAtendimento()
  // #3005: o som se resolve no primeiro toque, então a dispensa vale só nesta visita, em memória. #4069: a notificação negada mora no painel do sino.
  const [somDispensado, dispensarSom] = useState(false)
  const [passoAberto, abrirPasso] = useState(false)
  const idDoPasso = useId()
  const conteudo = useRef(null)
  const botaoDoPasso = useRef(null)
  const avisos = avisosDoDispositivo({ audioBloqueado }).filter(() => !somDispensado)
  const resumo = resumoDoAviso(avisos)
  // #3043: o passo a passo abre sob demanda (toque e teclado); Esc fecha e devolve o foco ao botão.
  const fecharPasso = () => { abrirPasso(false); botaoDoPasso.current?.focus() }
  const dispensarAviso = () => {
    abrirPasso(false)
    dispensarSom(true)
    conteudo.current?.focus()
  }
  return (
    <div className={css.quadro}>
      <div className={css.conteudo} ref={conteudo} tabIndex={-1}>{children}</div>
      {(visitaSoNaMemoria || rascunhosSoNaMemoria) && <div className={`${css.faixa} ${css.empilhada}`}>
        {rascunhosSoNaMemoria && <><span role="alert">Não foi possível guardar o texto das conversas neste navegador. Ele continua nesta sessão e pode ser perdido ao recarregar ou fechar a aba.</span><Botao variante="texto" onClick={tentarGuardarRascunhos}>Tentar guardar o texto</Botao></>}
        {visitaSoNaMemoria && <span role="alert">Não foi possível guardar os pedidos neste navegador. Elas continuam nesta página e podem ser perdidas ao recarregar ou fechar a aba.</span>}
      </div>}
      {resumo && <>
        <div className={css.aparelho}>
          <Icone nome={resumo.icone} tamanho={20} />
          <span role="status" className={css.aparelhoTexto}>
            <button type="button" ref={botaoDoPasso} className={css.aparelhoPasso} aria-expanded={passoAberto} aria-controls={passoAberto ? idDoPasso : undefined}
              onClick={() => abrirPasso(aberto => !aberto)} onKeyDown={event => { if (event.key === 'Escape' && passoAberto) { event.stopPropagation(); fecharPasso() } }}>
              <span className={css.aparelhoRotulo}><RotuloCurto curto={resumo.curto}>{resumo.texto}</RotuloCurto></span>
              <Icone nome={passoAberto ? 'chevron-up' : 'chevron-down'} tamanho={16} />
            </button>
          </span>
          {resumo.acao && <Botao variante="secundario" className={css.aparelhoBotao} onClick={destravarAudio}>{resumo.rotuloDaAcao}</Botao>}
          <BotaoIcone rotulo="Dispensar avisos do aparelho" icone="x" onClick={dispensarAviso} />
        </div>
        {passoAberto && <p id={idDoPasso} className={css.aparelhoPassoTexto}>{resumo.detalhe}</p>}
      </>}
    </div>
  )
}
