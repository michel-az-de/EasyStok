// Configurações › Aparelhos (#3717, só no modo API, Gerente ou acima): o estado de sincronismo de cada aparelho.
// Só leitura: nenhuma ação sobre o aparelho. Os números vêm do que o app mandou na última abertura e no último envio.
import { Botao } from '../../../componentes/Botao'
import { EsqueletoDeLista } from '../../../componentes/Esqueleto'
import { Vazio } from '../../../componentes/Vazio'
import { useAparelhosDaGestao } from '../../../aplicacao/aparelhosDaGestao'
import css from './aparelhos.module.css'

export function CorpoDosAparelhos({ carregando, erro, aparelhos, tentarDeNovo }) {
  return (
    <div className={css.aba}>
      <p className={css.descricao}>
        O que cada aparelho contou ao EasyStok. "Fila na abertura" é o número de quando o app abriu, não é em tempo real.
      </p>
      {erro && (
        <p className={css.erro} role="alert">
          Os aparelhos não carregaram: {erro}{' '}
          <Botao variante="texto" onClick={tentarDeNovo}>Tentar de novo</Botao>
        </p>
      )}
      {carregando && <EsqueletoDeLista linhas={3}>Carregando os aparelhos…</EsqueletoDeLista>}
      {!carregando && !erro && aparelhos.length === 0 && (
        <Vazio titulo="Nenhum aparelho conectado">Quando um aparelho se conectar, o estado dele aparece aqui.</Vazio>
      )}
      {aparelhos.length > 0 && (
        <ul className={css.lista}>
          {aparelhos.map((aparelho) => (
            <li key={aparelho.id} className={css.aparelho}>
              <h3 className={css.nome}>{aparelho.nome}</h3>
              <dl className={css.campos}>
                {aparelho.campos.map((campo) => (
                  <div key={campo.rotulo} className={css.campo}>
                    <dt>{campo.rotulo}</dt>
                    <dd className={campo.semDado ? css.semDado : undefined}>{campo.valor}</dd>
                  </div>
                ))}
              </dl>
            </li>
          ))}
        </ul>
      )}
    </div>
  )
}

export function AbaAparelhos() {
  return <CorpoDosAparelhos {...useAparelhosDaGestao()} />
}
