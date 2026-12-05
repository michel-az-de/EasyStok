import { AVISO_APP_NAO_IMPRIME, estaNoApp } from './aplicativo'
import { Botao } from './Botao'
import { baixarPdf, imprimirPdf } from './pdfNoNavegador'

// "Baixar PDF" e "Imprimir" (rodada 11, issue #9), para qualquer documento que
// sai em papel. Quem chama entrega `gerar`, que devolve `{ bytes, nomeArquivo }`
// já montados (dominio/impressao.js); este arquivo só sabe falar com o
// navegador. Gera na hora do clique, nunca no render: o PDF sai sempre do
// estado de agora.
// `soBaixar` (#1802): onde a ação "Imprimir" dos impressos da API está ao lado, o PDF fica só para baixar.
export function AcoesPdf({ gerar, aoImprimir, planoB, varianteImprimir = 'primario', soBaixar = false }) {
  const noApp = estaNoApp()
  const imprimir = () => {
    if (imprimirPdf(gerar(), { planoB })) aoImprimir?.()
  }
  return (
    <>
      {noApp && <p role="note">{AVISO_APP_NAO_IMPRIME} Baixar também não funciona aqui.</p>}
      <Botao icone="download" disabled={noApp} onClick={() => baixarPdf(gerar())}>Baixar PDF</Botao>
      {!soBaixar && <Botao variante={varianteImprimir} icone="printer" disabled={noApp} onClick={imprimir}>Imprimir</Botao>}
    </>
  )
}
