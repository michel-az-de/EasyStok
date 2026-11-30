// #3470: no app não há diálogo de impressão, então o botão da folha nasce travado e diz por quê.
import { Botao } from '../../componentes/Botao'
import { estaNoApp, imprimirTela } from '../../componentes/aplicativo'

export function ExportarFolha() {
  const noApp = estaNoApp()
  return (
    <Botao variante="secundario" icone="printer" disabled={noApp} onClick={imprimirTela}>
      {noApp ? 'O app não exporta PDF' : 'Exportar PDF'}
    </Botao>
  )
}
