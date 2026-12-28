import { Botao } from '../../../componentes/Botao'
import { falhaDeLeitura, saidaDaFalha } from '../../../dominio/falha'
import css from './cadastros.module.css'

// #4124: leitura que falha. `aoAtualizar` só onde há uma lista para reler quando o que se pediu sumiu (404).
export function AvisoDeFalha({ oQue, erro, aoRepetir, aoAtualizar }) {
  const saida = saidaDaFalha(erro)
  const atualiza = saida === 'atualizar' && aoAtualizar
  return <div className={css.erro} role="alert"><p>{falhaDeLeitura(oQue, erro)}</p>
    {saida && <Botao onClick={atualiza ? aoAtualizar : aoRepetir}>{atualiza ? 'Atualizar a lista' : 'Tentar de novo'}</Botao>}</div>
}
