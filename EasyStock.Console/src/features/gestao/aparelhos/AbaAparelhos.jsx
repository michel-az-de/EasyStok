// Configurações › Aparelhos (#3717, só no modo API, Gerente ou acima): a situação de cada aparelho.
// Só leitura: nenhuma ação sobre o aparelho. Os números vêm do que o app mandou na última abertura e no último envio.
import { useSyncExternalStore } from 'react'
import { Botao } from '../../../componentes/Botao'
import { Chip } from '../../../componentes/Chip'
import { EsqueletoDeLista } from '../../../componentes/Esqueleto'
import { Explicacao } from '../../../componentes/Explicacao'
import { Icone } from '../../../componentes/Icone'
import { TopoDaTela } from '../../../componentes/TopoDaTela'
import { Vazio } from '../../../componentes/Vazio'
import { useAparelhosDaGestao } from '../../../aplicacao/aparelhosDaGestao'
import css from './aparelhos.module.css'

// No celular os detalhes ficam recolhidos; daí para cima ficam abertos e o "Ver detalhes" some (CSS).
const CELULAR = '(max-width: 480px)'
const assinar = (aviso) => {
  const lista = window.matchMedia?.(CELULAR)
  lista?.addEventListener('change', aviso)
  return () => lista?.removeEventListener('change', aviso)
}
const noCelular = () => window.matchMedia?.(CELULAR).matches === true
const useNoCelular = () => useSyncExternalStore(assinar, noCelular, () => false)

// O nível sempre sai por texto e ícone; a cor só reforça.
const SELO = {
  atencao: { texto: 'Atenção', icone: 'alerta', classe: css.seloAtencao },
  emDia: { texto: 'Em dia', icone: 'circle-check', classe: undefined },
  semDado: { texto: 'Sem dado', icone: 'ajuda', classe: undefined },
}

function Campo({ campo }) {
  return (
    <div className={css.campo}>
      <dt>{campo.rotulo}</dt>
      <dd className={campo.semDado ? css.semDado : undefined}>{campo.valor}</dd>
    </div>
  )
}

function Aparelho({ aparelho, celular }) {
  const selo = SELO[aparelho.situacao.nivel]
  return (
    <li className={css.aparelho}>
      <Icone nome="celular" tamanho={20} className={css.icone} />
      <h3 className={css.nome}>
        {aparelho.nome}
        {aparelho.diferencial && <span className={css.diferencial}> · {aparelho.diferencial}</span>}
      </h3>
      <p className={css.situacao}>
        <Chip papel="tag" icone={selo.icone} rotuloIcone={selo.texto} className={selo.classe}>{selo.texto}</Chip>
        {aparelho.situacao.texto && <span>{aparelho.situacao.texto}</span>}
      </p>
      <dl className={css.campos}><Campo campo={aparelho.contato} /></dl>
      {aparelho.detalhes.length > 0 && (
        <details key={celular ? 'celular' : 'largo'} className={css.detalhes} open={!celular}>
          <summary className={css.resumo}>Ver detalhes</summary>
          <dl className={css.campos}>
            {aparelho.detalhes.map((campo) => <Campo key={campo.rotulo} campo={campo} />)}
          </dl>
        </details>
      )}
    </li>
  )
}

export function CorpoDosAparelhos({ carregando, erro, aparelhos, tentarDeNovo }) {
  const celular = useNoCelular()
  return (
    <div className={css.aba}>
      {aparelhos.length > 0 && (
        <TopoDaTela>
          <Explicacao rotulo="O que cada campo mostra">
            O que cada aparelho contou ao EasyStok. Situação: se o aparelho está em dia ou precisa de atenção.
            Fila na abertura: itens que esperavam envio quando o app abriu, não é em tempo real.
          </Explicacao>
        </TopoDaTela>
      )}
      {erro && (
        <div className={css.erro} role="alert">
          <p>Não foi possível carregar os aparelhos.</p>
          <Botao variante="secundario" onClick={tentarDeNovo}>Tentar de novo</Botao>
        </div>
      )}
      {carregando && <EsqueletoDeLista linhas={3}>Carregando os aparelhos…</EsqueletoDeLista>}
      {!carregando && !erro && aparelhos.length === 0 && (
        <Vazio icone="celular" titulo="Nenhum celular ou tablet conectado">Quando um celular ou tablet da loja se conectar, o estado dele aparece aqui.</Vazio>
      )}
      {aparelhos.length > 0 && (
        <ul className={css.lista}>
          {aparelhos.map((aparelho) => <Aparelho key={aparelho.id} aparelho={aparelho} celular={celular} />)}
        </ul>
      )}
    </div>
  )
}

export function AbaAparelhos() {
  return <CorpoDosAparelhos {...useAparelhosDaGestao()} />
}
