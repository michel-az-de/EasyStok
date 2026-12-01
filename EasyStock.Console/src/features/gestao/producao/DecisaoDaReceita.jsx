import { useState } from 'react'
import { CampoTexto } from '../../../componentes/Campo'
import { precoPelaMargem } from '../../../dominio/decisaoDaReceita'
import { moeda } from '../../../dominio/formato'
import { CELULAR, useTamanhoTela } from '../../../hooks/useTamanhoTela'
import css from '../cardapio/abaCardapio.module.css'
import tabela from './tabelaProducao.module.css'

// #3556: o pé da janela, com os números da decisão e as ações. A margem desejada é só uma conta: não é regra nem é gravada.
// No telefone só os números, Cancelar e Salvar ficam presos; o resto fecha o corpo rolável.
const dinheiro = (valor) => (valor == null ? '-' : moeda(valor))
const porcentagem = (valor) => (valor == null ? '-' : `${valor.toLocaleString('pt-BR', { maximumFractionDigits: 1 })}%`)

export function DecisaoDaReceita({ decisao, rateada, aviso, cancelar, proxima, salvar }) {
  const celular = useTamanhoTela() === CELULAR
  const [desejada, setDesejada] = useState('')
  const { custo, preco, variosTamanhos, margem, margemPct, cmvPct, motivo } = decisao
  const alvo = precoPelaMargem(custo, desejada)
  const notas = (motivo || rateada) && (
    <div className={css.notasDaDecisao}>
      {motivo && <p>{custo == null ? 'Sem custo e margem' : 'Sem margem'}: {motivo}.</p>}
      {rateada && <p>A embalagem sai rateada pelo {rateada}.</p>}
    </div>
  )
  const margemDesejada = (
    <div className={css.margemDesejada}>
      {/* Enter aqui não grava a receita. */}
      <CampoTexto rotulo="Margem desejada (%)" inputMode="decimal" value={desejada} onChange={(e) => setDesejada(e.target.value)}
        onKeyDown={(e) => { if (e.key === 'Enter') e.preventDefault() }} />
      {desejada.trim() !== '' && <p>{alvo.erro ?? `Preço para essa margem: ${alvo.preco == null ? '- (sem custo)' : moeda(alvo.preco)}`}</p>}
    </div>
  )
  return (
    <>
      {celular && <div className={css.fimDaReceita} aria-live="polite">{notas}{margemDesejada}{proxima}</div>}
      <div className={css.rodapeDaReceita}>
        <div role="group" aria-label="Decisão da receita" aria-live="polite" className={css.decisao}>
          <dl>
            <div><dt>Custo da unidade vendida</dt><dd>{dinheiro(custo)}</dd></div>
            <div><dt>{variosTamanhos ? 'Menor preço no cardápio' : 'Venda no cardápio'}</dt><dd>{dinheiro(preco)}</dd></div>
            <div><dt>Margem (só insumos)</dt><dd className={margem < 0 ? tabela.tomPerigo : undefined}>{margem == null ? '-' : `${moeda(margem)} · ${porcentagem(margemPct)}`}</dd></div>
            <div><dt title="Custo dos insumos dividido pelo preço de venda">CMV</dt><dd>{porcentagem(cmvPct)}</dd></div>
          </dl>
          {!celular && <>{margemDesejada}{notas}</>}
        </div>
        {aviso}
        <div className={css.acoesDoRodape}>{cancelar}{!celular && proxima}{salvar}</div>
      </div>
    </>
  )
}
