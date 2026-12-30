import { useRef, useState } from 'react'
import { Botao } from '../../../componentes/Botao'
import { CampoReais } from '../../../componentes/CampoReais'
import { DiferencaDaGaveta } from '../../../componentes/DiferencaDaGaveta'
import { Modal, PerguntaNoRodape, pedirFechamento } from '../../../componentes/Modal'
import { useConfirmacaoDoFechamento } from '../../../aplicacao/useConfirmacaoDoFechamento'
import { useDevolucoesPendentes } from '../../../aplicacao/useDevolucoesPendentes'
import { avisoAoFecharCaixa, diaMes } from '../../../dominio/aberturaDaLoja'
import {
  ROTULO_CONTADO_DO_ESQUECIDO, ROTULO_DIAS_DO_MEIO, ROTULO_ENTROU_DEPOIS, ROTULO_FORA_DA_GAVETA, avisoDeDevolucoesPendentes,
  conferenciaDaGaveta, esperadoDoEsquecido, linhasPagoNoIfood,
} from '../../../dominio/caixa'
import {
  dataIsoNoFuso, lerMoeda, moedaAltaDemais,
} from '../../../dominio/formato'
import { valorDoResumo } from './ValorDoResumo'
import css from './abaCaixa.module.css'

// Fechar o dia com conferência (aceite): ela digita o que contou na mão, o
// sistema mostra a diferença contra o esperado (SaldoInicial + entradas -
// saídas + pagamentos de pedido, igual ao FechamentoCaixa do EasyStok).
// Diferença não trava o fechamento: é achado para ela decidir, não erro do
// sistema (mesma filosofia de RN-06 "o sistema avisa, não trava a venda").
// #4133: a diferença grande pergunta uma vez, no rodapé, porque o caixa fechado não reabre.
//
// #1474: com `gaveta` (modo API), o esperado é só o dinheiro da gaveta; Pix e cartão
// aparecem à parte e não entram na diferença do que ela contou. O campo nasce vazio (nascer
// com o esperado mostrava "bate certo" sem ninguém contar) e o botão espera a contagem.
// "Fechar o caixa", não "fechar o dia": fechar a loja é outro gesto.
// J2 (#1990): o valor contado se digita em reais ("58" é R$ 58,00) e, no modo API
// (`consultarDevolucoes`), o modal avisa o que falta devolver de pedidos cancelados, sem travar.
//
// #2078: o foco abre no campo do contado e, com valor digitado, Esc e clique fora não fecham (B11/E4).
// Dois avisos (B12): `aviso` é da releitura antes de fechar; `erro` é a frase pronta da gravação que falhou.
// Nenhum deles culpa o valor contado: a API nem recebe o contado como número.
export function ModalFecharCaixa({
  resumo, gaveta = null, aoFechar, aoConfirmar, enviando = false, erro = null, aviso = null, consultarDevolucoes = false, desfecho = null,
}) {
  const esperado = gaveta ? gaveta.naGaveta : resumo.saldoEsperado
  const [centavosContado, setCentavosContado] = useState(null)
  // O dia da loja na abertura do modal: o aviso compara com ele a data do caixa que está fechando.
  const [hoje] = useState(() => dataIsoNoFuso(Date.now()))
  // #2113 (D1 da #2084): no caixa esquecido, confere o esperado do dia da abertura; o que entrou depois fica à parte.
  const esquecido = gaveta ? esperadoDoEsquecido(resumo) : null
  const linhasIfood = linhasPagoNoIfood(resumo)
  const conferencia = conferenciaDaGaveta(centavosContado, esperado)
  const devolucoes = useDevolucoesPendentes(consultarDevolucoes)
  const avisoDevolucoes = avisoDeDevolucoesPendentes(devolucoes)
  const falha = aviso ?? erro
  const confirmacao = useConfirmacaoDoFechamento(centavosContado, conferencia, esperado)
  const { pergunta } = confirmacao
  const corpoRef = useRef(null)
  const voltarAContar = () => { confirmacao.desfazer(); corpoRef.current?.querySelector('input')?.focus() }
  // O sim tira da tela o botão que tinha o foco; ele fica na janela, sem abrir o teclado do celular.
  const confirmar = () => { if (pergunta) corpoRef.current?.focus(); confirmacao.desfazer(); aoConfirmar(centavosContado / 100, pergunta?.esperadoVisto) }

  // #4134: o caixa da janela não está mais aberto; sai o formulário, sem pergunta de descarte.
  if (desfecho) {
    return (
      <Modal titulo="Fechar o caixa" aoFechar={aoFechar} rodape={<Botao variante="primario" onClick={aoFechar}>Ver o caixa</Botao>}>
        <p className={css.avisoFechado} role="alert">{desfecho}</p>
      </Modal>
    )
  }

  return (
    <Modal
      titulo="Fechar o caixa"
      descricao={avisoAoFecharCaixa(resumo.abertoDesde, resumo.data ?? hoje)}
      focarCampo
      segurarFechamento={enviando}
      confirmarDescarte={centavosContado != null && !pergunta}
      aoFechar={() => { if (enviando) return; if (pergunta) voltarAContar(); else aoFechar() }}
      rodape={pergunta ? (
        <PerguntaNoRodape titulo={pergunta.titulo} detalhe={pergunta.texto} voltar="Contar de novo" aoVoltar={voltarAContar}
          confirmar="Fechar mesmo assim" aoConfirmar={confirmar} />
      ) : (
        <>
          <Botao variante="texto" disabled={enviando} onClick={pedirFechamento}>Cancelar</Botao>
          <Botao
            variante="primario"
            icone="lock"
            disabled={enviando || !conferencia.pronta || moedaAltaDemais(centavosContado)}
            motivo={conferencia.pronta ? undefined : 'Conte o dinheiro e digite o valor.'}
            onClick={() => { if (!confirmacao.segurar()) confirmar() }}
          >
            {enviando ? 'Fechando o caixa…' : 'Fechar o caixa'}
          </Botao>
        </>
      )}
    >
      {/* #2078 (B12): em grade, para o aviso de devolução não colar no rótulo do campo. */}
      <div ref={corpoRef} tabIndex={-1} className={css.corpoModal}>
        <dl className={`${css.resumoLista} ${css.resumoModal}`}>
          {esquecido ? (
            <>
              <div className={css.resumoForte}><dt>Esperado no fechamento de {diaMes(resumo.abertoDesde)}</dt><dd>{valorDoResumo(esquecido.esperado)}</dd></div>
              <div><dt>{ROTULO_ENTROU_DEPOIS}</dt><dd>{valorDoResumo(esquecido.entrouDepois)}</dd></div>
              {Boolean(esquecido.noMeio) && <div><dt>{ROTULO_DIAS_DO_MEIO}</dt><dd>{valorDoResumo(esquecido.noMeio)}</dd></div>}
            </>
          ) : gaveta ? (
            <div className={css.resumoForte}><dt>Na gaveta (dinheiro)</dt><dd>{valorDoResumo(gaveta.naGaveta)}</dd></div>
          ) : (
            <div className={css.resumoForte}><dt>Saldo esperado</dt><dd>{valorDoResumo(resumo.saldoEsperado)}</dd></div>
          )}
          {/* #1627: pode ser dinheiro que já está na gaveta (venda do pedido entregue pelo PWA, #1630). */}
          {Boolean(gaveta?.semForma) && <div><dt>Sem forma de pagamento (confira se é dinheiro)</dt><dd>{valorDoResumo(gaveta.semForma)}</dd></div>}
        </dl>

        {avisoDevolucoes && <output className={css.avisoAtencao}>{avisoDevolucoes}</output>}
        {devolucoes.estado === 'erro' && (
          <output className={css.avisoAtencao}>Não foi possível conferir se há devolução pendente de pedido cancelado.</output>
        )}

        <CampoReais
          disabled={enviando}
          rotulo={esquecido ? ROTULO_CONTADO_DO_ESQUECIDO : gaveta ? 'Quanto você contou na gaveta (só dinheiro)' : 'Quanto você contou no caixa'}
          placeholder="Digite o que contou"
          centavos={centavosContado}
          ler={lerMoeda}
          erro={moedaAltaDemais(centavosContado) ? 'Valor alto demais' : null}
          aoMudar={(valor) => { setCentavosContado(valor); confirmacao.desfazer() }}
          data-foco-inicial=""
        />

        {falha && <p className={css.avisoFechado} role="alert">{falha}</p>}

        <DiferencaDaGaveta conferencia={conferencia} className={css.corpoDiferenca} />

        {/* #4133: as parcelas do esperado são conferência; o que ela veio fazer é contar. Ficam recolhidas abaixo do campo. */}
        <details className={css.contaDoFechamento}>
        <summary>Ver a conta</summary>
        <dl className={`${css.resumoLista} ${css.resumoModal}`}>
          <div><dt>Saldo inicial</dt><dd>{valorDoResumo(resumo.saldoInicial)}</dd></div>
          {Boolean(resumo.totalVendas) && <div><dt>Vendas</dt><dd>{valorDoResumo(resumo.totalVendas)}</dd></div>}
          <div><dt>Outras entradas</dt><dd>{valorDoResumo(resumo.totalEntradasExtras)}</dd></div>
          <div><dt>Outras saídas</dt><dd>{valorDoResumo(resumo.totalSaidasExtras)}</dd></div>
          <div><dt>Pagamentos de pedidos</dt><dd>{valorDoResumo(resumo.totalPagamentosPedidos)}</dd></div>
          {gaveta && <div><dt>{ROTULO_FORA_DA_GAVETA}</dt><dd>{valorDoResumo(gaveta.pixECartao)}</dd></div>}
        </dl>
        {/* #3862: o que foi pago no iFood não está na gaveta nem no que vai ser contado; fica fora da grade, em linha inteira. */}
        {linhasIfood.length > 0 && (
          <dl className={css.resumoPagoNoIfoodModal}>
            {linhasIfood.map((l) => <div key={l.rotulo}><dt>{l.rotulo}</dt><dd>{valorDoResumo(l.valor)}</dd></div>)}
          </dl>
        )}
        </details>
      </div>
    </Modal>
  )
}
