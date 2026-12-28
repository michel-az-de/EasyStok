import { useContext, useEffect, useId, useRef, useState } from 'react'
import { Botao } from '../Botao'
import { BotaoIcone } from '../BotaoIcone'
import { NoMenuDoTopo } from '../MenuDeAcoes'
import { Tooltip } from '../Tooltip'
import css from './BotaoExcel.module.css'
import botaoIcone from '../BotaoIcone.module.css'

// #3627: marca do Excel (folha verde com o X), nas cores do aplicativo para quem procura por ela na barra.
export const IconeExcel = ({ tamanho = 20 }) => (
  <svg className={css.icone} width={tamanho} height={tamanho} viewBox="0 0 24 24" aria-hidden="true" focusable="false">
    <rect x="7" y="2.5" width="14.5" height="19" rx="2" fill="var(--excel-claro)" />
    <path d="M7 8.8H21.5M7 15.2H21.5M14.25 2.5V21.5" stroke="var(--branco)" strokeOpacity=".45" strokeWidth="1" />
    <rect x="2.5" y="6.5" width="11" height="11" rx="1.6" fill="var(--excel)" />
    <path d="M5.6 9.4 10.4 14.6M10.4 9.4 5.6 14.6" stroke="var(--branco)" strokeWidth="1.8" strokeLinecap="round" />
  </svg>
)

// Botão de exportar para Excel de qualquer lista. `planilha` é uma função que devolve a spec do
// gerador (componentes/planilha/xlsx.js), ou uma promessa dela (lista paginada que busca as outras páginas),
// chamada só no clique: a lista não monta a planilha a cada render.
// O gerador carrega sob demanda, fora do pacote inicial da tela.
// `motivo` só quando a lista está vazia: o Botao mostra o motivo em todo estado desligado (carregando também).
// É o botão da barra do topo: só a marca, com o rótulo (ou o motivo de estar desligado) na dica. No menu do celular,
// onde a dica não abre no toque, o motivo e o erro ficam escritos na linha.
export function BotaoExcel({ planilha, rotulo = 'Exportar para Excel', disabled, motivo, className }) {
  const [gerandoAqui, marcarAqui] = useState(false)
  const [erro, setErro] = useState(null)
  const menu = useContext(NoMenuDoTopo)
  // No menu a espera é dele: fechado no meio, esta linha some e o ⋮ segue dizendo que trabalha.
  const gerando = menu ? menu.gerando : gerandoAqui
  const setGerando = menu ? menu.marcarGerando : marcarAqui
  const idMotivo = useId()
  const motivoNoMenu = menu && !gerando ? motivo : undefined
  // Fechar o menu foca o ⋮: se a pessoa já o fechou enquanto o arquivo era gerado, o foco fica onde ela está, e a
  // falha aparece sob o ⋮, porque esta linha não existe mais.
  const naTela = useRef(false)
  const botao = useRef(null)
  useEffect(() => { naTela.current = true; return () => { naTela.current = false } }, [])
  const exportar = async () => {
    setGerando(true); setErro(null)
    try {
      const { baixarPlanilha } = await import('./baixarPlanilha')
      baixarPlanilha(await planilha())
      if (naTela.current) menu?.fechar()
    } catch (e) {
      // TypeError é falha técnica (o gerador não baixou): a mensagem dele não diz nada a quem usa.
      const falha = e instanceof TypeError || !e?.message ? 'Não foi possível gerar a planilha. Recarregue a página e tente de novo.' : e.message
      if (naTela.current) setErro(falha); else menu?.avisar(falha)
    } finally {
      setGerando(false)
    }
  }
  return (
    <span className={[css.exportar, menu ? '' : css.naBarra, className].filter(Boolean).join(' ')}>
      <Tooltip texto={(!gerando && !menu && motivo) || rotulo}>
        <Botao ref={botao} variante="texto" className={botaoIcone.botaoIcone} data-botao-icone data-exportar-excel onClick={exportar} disabled={disabled || gerando}
          aria-label={gerando ? 'Gerando a planilha…' : rotulo} aria-busy={gerando || undefined} aria-describedby={motivoNoMenu ? idMotivo : undefined}><IconeExcel /></Botao>
      </Tooltip>
      {motivoNoMenu && <span id={idMotivo} className={css.motivo}>{motivoNoMenu}</span>}
      {erro && <span className={css.erro} role="alert">{erro}{!menu && <BotaoIcone rotulo="Fechar aviso" icone="x" onClick={() => { botao.current?.focus(); setErro(null) }} />}</span>}
    </span>
  )
}
