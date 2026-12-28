import { Botao } from '../../../componentes/Botao'
import { falhaDeLeitura, saidaDaFalha } from '../../../dominio/falha'
import css from './cadastros.module.css'

// #4124: leitura que falha. `aoAtualizar` só onde há uma lista para reler quando o que se pediu sumiu (404);
// `aoFechar`, onde o aviso sem permissão pode sair da tela.
export function AvisoDeFalha({ oQue, erro, aoRepetir, aoAtualizar, aoFechar }) {
  const saida = saidaDaFalha(erro)
  const atualiza = saida === 'atualizar' && aoAtualizar
  return <div className={css.erro} role="alert"><p>{falhaDeLeitura(oQue, erro)}</p>
    {saida ? <Botao onClick={atualiza ? aoAtualizar : aoRepetir}>{atualiza ? 'Atualizar a lista' : 'Tentar de novo'}</Botao>
      : aoFechar && <Botao onClick={aoFechar}>Entendi</Botao>}</div>
}
