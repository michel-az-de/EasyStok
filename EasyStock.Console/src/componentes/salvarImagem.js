import { recusarArquivoNoApp } from './aplicativo'

const EXTENSOES = { 'image/png': 'png', 'image/webp': 'webp' }

// Grava no aparelho a imagem original do banco, com o título como nome do arquivo.
export function salvarImagem(blob, nome) {
  recusarArquivoNoApp()
  const url = URL.createObjectURL(blob)
  const link = document.createElement('a')
  link.href = url
  link.download = `${nome.replace(/[^a-z0-9-]/gi, '_')}.${EXTENSOES[blob.type] ?? 'jpg'}`
  link.click()
  setTimeout(() => URL.revokeObjectURL(url), 1000)
}
