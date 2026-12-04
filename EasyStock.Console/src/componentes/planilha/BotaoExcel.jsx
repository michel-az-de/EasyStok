import { useState } from 'react'
import { Botao } from '../Botao'
import css from './BotaoExcel.module.css'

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
// A tela estreita pode esconder o texto por `[data-rotulo-excel]` e ficar só com a marca: o nome acessível é o `rotulo`.
export function BotaoExcel({ planilha, rotulo = 'Exportar para Excel', children = 'Excel', disabled, motivo, className }) {
  const [gerando, setGerando] = useState(false)
  const [erro, setErro] = useState(null)
  const exportar = async () => {
    setGerando(true); setErro(null)
    try {
      const { baixarPlanilha } = await import('./baixarPlanilha')
      baixarPlanilha(await planilha())
    } catch (e) {
      setErro(e?.message || 'Não foi possível gerar a planilha.')
    } finally {
      setGerando(false)
    }
  }
  return (
    <span className={[css.exportar, className].filter(Boolean).join(' ')}>
      <Botao onClick={exportar} disabled={disabled || gerando} motivo={gerando ? undefined : motivo} aria-label={gerando ? 'Gerando a planilha…' : rotulo} title={rotulo} data-exportar-excel>
        <IconeExcel /><span data-rotulo-excel>{gerando ? 'Gerando…' : children}</span>
      </Botao>
      {erro && <span className={css.erro} role="alert">{erro}</span>}
    </span>
  )
}
