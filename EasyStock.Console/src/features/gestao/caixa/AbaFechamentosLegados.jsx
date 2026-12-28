// Financeiro › Fechamentos do aparelho (#2813, B4, só no modo API): os caixas que o aparelho antigo fechou, SÓ PARA CONSULTA.
// É arquivo histórico: o aparelho nunca mais envia fechamento (#2030), então a tela não edita, não apaga nem reenvia nada.
// A rota é da policy Gerente; quem não pode nem vê a tela (`acao` em dominio/modulos.js).
import { Botao } from '../../../componentes/Botao'
import { Explicacao } from '../../../componentes/Explicacao'
import { TopoDaTela } from '../../../componentes/TopoDaTela'
import { Pilula } from '../../../componentes/Pilula'
import { EsqueletoDeLista } from '../../../componentes/Esqueleto'
import { Vazio } from '../../../componentes/Vazio'
import { useFechamentosLegados } from '../../../aplicacao/fechamentosLegados'
import { falhaDeLeitura, saidaDaFalha } from '../../../dominio/falha'
import { ROTULO_GAVETA_NAO_CONFERIDA, avisoDeIgnorados, diaDoFechamento, quemFechou, totaisDoFechamento } from '../../../dominio/fechamentosLegados'
import css from './fechamentosLegados.module.css'

// Só desenha o estado recebido; a leitura mora no hook. Carregando, erro e vazio nunca aparecem juntos: lista vazia
// sem leitura concluída é "carregando" ou "erro", não "nenhum fechamento".
export function CorpoDosFechamentosLegados({ carregando, erro, falha = erro, itens, ignorados, tentarDeNovo }) {
  const aviso = avisoDeIgnorados(ignorados)
  const saida = saidaDaFalha(falha)
  return (
    <div className={css.aba}>
      {aviso && <output className={css.aviso}>{aviso}</output>}
      {erro && (
        <p className={css.erro} role="alert">
          {falhaDeLeitura('Os fechamentos antigos não carregaram.', falha)}{' '}
          {saida && <Botao variante="texto" onClick={tentarDeNovo}>{saida === 'atualizar' ? 'Atualizar a lista' : 'Tentar de novo'}</Botao>}
        </p>
      )}
      {carregando && <EsqueletoDeLista linhas={4}>Carregando os fechamentos…</EsqueletoDeLista>}
      {!carregando && !erro && itens.length === 0 && (
        <Vazio centro icone="historico" titulo="Nenhum fechamento do aparelho"
          acao={<a className={css.irAoCaixa} href="#/m/financeiro/caixa">Ir para o Caixa do dia</a>}>
          O fechamento do dia fica no Caixa do dia.
        </Vazio>
      )}
      {itens.length > 0 && (
        <ul className={css.lista}>
          {itens.map((fechamento) => (
            <li key={fechamento.id} className={css.fechamento}>
              <div className={css.cabecalho}>
                <h3 className={css.dia}><time dateTime={fechamento.dia}>{diaDoFechamento(fechamento)}</time></h3>
                <span className={css.quem}>{quemFechou(fechamento)}</span>
              </div>
              {fechamento.observacoes && <p className={css.observacoes}><strong>Observações:</strong> {fechamento.observacoes}</p>}
              <dl className={css.totais}>
                {totaisDoFechamento(fechamento).map((total) => (
                  <div key={total.rotulo} className={total.rotulo === 'Saldo' ? `${css.total} ${css.totalSaldo}` : css.total}>
                    <dt>{total.rotulo}</dt>
                    {/* #3389: gaveta sem conferência é aviso de estado (Pílula), não texto solto que parece um valor. */}
                    <dd>{total.valor === ROTULO_GAVETA_NAO_CONFERIDA ? <Pilula tom="aviso">{total.valor}</Pilula> : total.valor}</dd>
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

export function AbaFechamentosLegados() {
  const leitura = useFechamentosLegados()
  // A explicação mora no topo, fora do corpo: a lista continua sem botão nenhum.
  return (
    <>
      <TopoDaTela>
        <Explicacao rotulo="Sobre este arquivo">
          Caixas fechados no aparelho antigo, do mais recente para o mais antigo. É um arquivo só para consulta: o aparelho
          não envia mais fechamentos, e o fechamento do dia continua no Caixa do dia.
        </Explicacao>
      </TopoDaTela>
      <CorpoDosFechamentosLegados {...leitura} />
    </>
  )
}
