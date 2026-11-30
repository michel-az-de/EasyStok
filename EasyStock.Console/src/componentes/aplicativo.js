// #3470: dentro do app (WebView do APK) `print()` volta na hora sem abrir diálogo e o download não grava
// arquivo (medido no 0.8.16). A ponte `EasyStokSession` só existe lá dentro: é a mesma que
// `infra/sessaoNativa.js` lê, e componentes não importam infra.
export const estaNoApp = () => typeof globalThis.window?.EasyStokSession?.postMessage === 'function'

export const AVISO_APP_NAO_IMPRIME = 'O app ainda não imprime. Abra o EasyStok no navegador para imprimir.'
export const AVISO_APP_NAO_BAIXA = 'O app ainda não salva arquivos. Abra o EasyStok no navegador para baixar.'

// A guarda mora na ação, não só no `disabled` do botão: um chamador novo não reabre o falso "imprimiu".
export function imprimirTela() {
  if (!estaNoApp()) window.print()
}

export function recusarArquivoNoApp() {
  if (estaNoApp()) throw new Error(AVISO_APP_NAO_BAIXA)
}
