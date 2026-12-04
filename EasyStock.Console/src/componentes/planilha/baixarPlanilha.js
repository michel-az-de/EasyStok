import { recusarArquivoNoApp } from '../aplicativo'
import { TIPO_XLSX, gerarXlsx } from './xlsx'

// #3627: baixa a planilha descrita em `spec` (ver xlsx.js) como `spec.nome`.
export function baixarPlanilha(spec) {
  recusarArquivoNoApp()
  const url = URL.createObjectURL(new Blob([gerarXlsx(spec)], { type: TIPO_XLSX }))
  const link = document.createElement('a')
  link.href = url; link.download = spec.nome ?? 'planilha.xlsx'; link.click()
  setTimeout(() => URL.revokeObjectURL(url), 1000)
}
