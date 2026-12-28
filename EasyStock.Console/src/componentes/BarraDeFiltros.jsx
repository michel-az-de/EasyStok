import css from './BarraDeFiltros.module.css'

// A linha de busca e filtros de uma lista. Os campos (CampoTexto, CampoSelecao, Combobox) reconhecem `data-filtros` e
// ficam compactos, com o rótulo dentro; a busca (`data-lupa`) ganha a lupa e estica. O contrato deles não muda.
export function BarraDeFiltros({ className, children, ...resto }) {
  return <div className={[css.barra, className].filter(Boolean).join(' ')} data-filtros {...resto}>{children}</div>
}
