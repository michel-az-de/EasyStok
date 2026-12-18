import { useState } from 'react'
import { useAcessoModulos } from '../../aplicacao/acessoModulos'
import { useEstornosManuais } from '../../aplicacao/useEstornosManuais'
import { Bloco } from '../../componentes/Bloco'
import { RESUMO_COM_ERRO } from '../../dominio/ficha'
import { Botao } from '../../componentes/Botao'
import { CampoSelecao, CampoTexto } from '../../componentes/Campo'
import { CampoReais } from '../../componentes/CampoReais'
import { lerMoeda, moeda } from '../../dominio/formato'
import { aDevolverDe, pagoNoIfoodDe, referenciaObrigatoriaNaDevolucao, resumoDasDevolucoes, temAcertoNaLoja, temEstornoOnline, textoADevolver } from '../../dominio/cobranca'
import { algumPassaDoLimite } from '../../componentes/limiteDoCampo'
import css from './ficha.module.css'
import { EstornosOnline } from './EstornosOnline'

const meios = [
  { valor: 'dinheiro', rotulo: 'Dinheiro' }, { valor: 'pix', rotulo: 'Pix direto' },
  { valor: 'credito', rotulo: 'Cartão de crédito' }, { valor: 'debito', rotulo: 'Cartão de débito' },
  { valor: 'transferencia', rotulo: 'Transferência' }, { valor: 'outro', rotulo: 'Outro' },
]
// #2792: limites que espelham o servidor; sem `maxLength`, o texto colado fica inteiro e o envio trava.
const LIMITE_MOTIVO = 500
const LIMITE_REFERENCIA = 120
const data = (valor) => new Date(valor).toLocaleString('pt-BR')

// #3862: o que foi pago no iFood volta ao cliente pelo iFood e nunca sai da gaveta; no pedido misto, a loja só devolve o resto.
export function LinhaRecebido({ pagamentos, totalDevolvido, comOnline }) {
  const total = pagamentos.reduce((s, p) => s + p.valor, 0)
  const ifood = pagoNoIfoodDe(pagamentos)
  if (ifood > 0 && ifood === total) return <p className={css.corpoBloco}>Pago no iFood: {moeda(ifood)}. Se houver devolução, quem faz é o iFood; não sai da gaveta.</p>
  const manual = (totalDevolvido > 0 || !comOnline) && <> Devolução manual confirmada: {moeda(totalDevolvido)}.</>
  // #2079 (C11): o "manual R$ 0,00" ao lado do estorno online parecia dizer que nada foi devolvido.
  if (ifood > 0) return <p className={css.corpoBloco}>Recebido: {moeda(total)} ({moeda(ifood)} pagos no iFood, cuja devolução é do iFood, e {moeda(total - ifood)} na loja).{manual}</p>
  return <p className={css.corpoBloco}>Recebido: {moeda(total)}.{manual}</p>
}

// #2079 (C4): `aoAlterado` pede à Ficha que releia o pedido depois de uma devolução (o "a devolver" do Resumo).
export function BlocoDevolucoes({ pedidoId, cancelado = false, aoAlterado = null }) {
  const { acoes } = useAcessoModulos()
  const { dados, erro, aviso, pendente, ocupado, atualizar, registrar } = useEstornosManuais(pedidoId)
  // O estorno online só relia a si mesmo: "A devolver" daqui e a Ficha seguiam com o valor de antes.
  const mudou = () => { atualizar(); aoAlterado?.() }
  const [aberto, setAberto] = useState(false)
  const [pagamentoId, setPagamentoId] = useState('')
  const [centavos, setCentavos] = useState('')
  const [metodo, setMetodo] = useState('dinheiro')
  const [motivo, setMotivo] = useState('')
  const [referencia, setReferencia] = useState('')
  const [confirmado, setConfirmado] = useState(false)
  const disponiveis = dados?.pagamentos.filter((p) => p.manual && p.disponivel > 0) ?? []
  const pagamento = disponiveis.find((p) => p.id === pagamentoId)
  const valor = Number(centavos || 0) / 100
  const podeRegistrar = acoes.devolverPagamentoManual === true
  // #1686 (item 10): devolução em dinheiro não tem comprovante; nos outros meios a referência segue obrigatória.
  const referenciaObrigatoria = referenciaObrigatoriaNaDevolucao(metodo)
  const passaDoLimite = algumPassaDoLimite([motivo, LIMITE_MOTIVO], [referencia, LIMITE_REFERENCIA])
  const valido = pagamento && valor > 0 && valor <= pagamento.disponivel && motivo.trim() && (!referenciaObrigatoria || referencia.trim()) && confirmado && !passaDoLimite
  const totalDevolvido = dados?.estornos.reduce((soma, e) => soma + e.valor, 0) ?? 0
  const conferirAcerto = cancelado && temAcertoNaLoja(dados?.pagamentos)
  // #1966: valor recebido do pedido cancelado que ainda falta devolver (evento `devolucao_a_fazer`).
  const aDevolver = aDevolverDe(dados)
  const comOnline = temEstornoOnline(dados?.pagamentos)

  function escolher(id) {
    setPagamentoId(id)
    const p = disponiveis.find((item) => item.id === id)
    setCentavos(p ? String(Math.round(p.disponivel * 100)) : '')
    setMetodo(p?.metodo ?? 'dinheiro')
    setConfirmado(false)
  }

  async function salvar(evento) {
    evento.preventDefault()
    if (!valido || ocupado) return
    if (await registrar({ pagamentoId, valor, metodo, motivo: motivo.trim(), referencia: referencia.trim(), valorJaDevolvido: confirmado })) {
      setAberto(false); setConfirmado(false); setPagamentoId(''); setMotivo(''); setReferencia('')
      aoAlterado?.()
    }
  }

  return (
    <Bloco titulo={conferirAcerto ? 'Conferir acerto' : 'Devoluções'} chave="devolucoes" recolhidoDePadrao={!erro}
      resumo={erro ? RESUMO_COM_ERRO : resumoDasDevolucoes({ aDevolver, totalDevolvido, conferirAcerto })}>
      <div className={css.acoesPedido}>
        {erro && <p role="alert" className={css.corpoBloco}>{erro}</p>}
        {aviso && <output className={css.corpoBloco}>{aviso}</output>}
        {!dados && <p className={css.corpoBloco}>{ocupado ? 'Consultando devoluções…' : 'Não foi possível consultar as devoluções.'}</p>}
        {dados && <>
          {aDevolver > 0 && <output className={css.corpoBloco}><strong>A devolver: {moeda(aDevolver)}</strong>. {textoADevolver({ comOnline })}</output>}
          <LinhaRecebido pagamentos={dados.pagamentos} totalDevolvido={totalDevolvido} comOnline={comOnline} />
          {comOnline && <EstornosOnline pedidoId={pedidoId} aoAlterado={mudou} />}
          {dados.estornos.map((e) => <p key={e.id} className={css.corpoBloco}>
            <strong>{moeda(e.valor)} · {meios.find((m) => m.valor === e.metodo)?.rotulo ?? e.metodo}</strong><br />
            {data(e.registradoEm)}{e.usuarioNome ? ` · ${e.usuarioNome}` : ''}<br />
            {e.motivo}{e.referencia && <><br />Referência: {e.referencia}</>}
          </p>)}
          {!podeRegistrar && <p className={css.corpoBloco}>Só a dona ou um gerente pode confirmar a devolução.</p>}
          {!pendente && podeRegistrar && disponiveis.length > 0 && !aberto && <Botao onClick={() => { escolher(disponiveis[0].id); setAberto(true) }}>Registrar devolução manual</Botao>}
          {!pendente && podeRegistrar && !disponiveis.length && <p className={css.corpoBloco}>Nenhum recebimento manual com saldo para devolver.</p>}
        </>}
        {pendente && <>
          <output className={css.corpoBloco}>{ocupado ? 'Conferindo o registro da devolução…' : `Há uma confirmação de ${moeda(pendente.valor)} sem resposta conclusiva. Atualize para conferir ou repita o mesmo registro. Não devolva o dinheiro novamente.`}</output>
          {podeRegistrar && <Botao disabled={ocupado} onClick={() => registrar(pendente)}>Repetir confirmação pendente</Botao>}
        </>}
        {aberto && !pendente && podeRegistrar && <form className={css.acoesPedido} onSubmit={salvar}>
          <CampoSelecao rotulo="Recebimento a devolver" value={pagamentoId} disabled={ocupado} onChange={(e) => escolher(e.target.value)} opcoes={disponiveis.map((p) => ({ valor: p.id, rotulo: `${data(p.pagoEm)} · ${p.metodo} · disponível ${moeda(p.disponivel)}` }))} />
          <CampoReais rotulo="Valor devolvido" centavos={centavos ? Number(centavos) : null} ler={lerMoeda} aoMudar={(valor) => setCentavos(valor == null ? '' : String(valor))} disabled={ocupado} dica={pagamento ? `Até ${moeda(pagamento.disponivel)} deste recebimento.` : 'Escolha um recebimento.'} />
          <CampoSelecao rotulo="Meio usado na devolução" value={metodo} onChange={(e) => setMetodo(e.target.value)} opcoes={meios} disabled={ocupado} />
          <CampoTexto rotulo="Motivo da devolução" value={motivo} onChange={(e) => setMotivo(e.target.value)} limite={LIMITE_MOTIVO} required disabled={ocupado} />
          <CampoTexto rotulo={referenciaObrigatoria ? 'Comprovante ou referência da devolução' : 'Comprovante ou referência (opcional em dinheiro)'} value={referencia} onChange={(e) => setReferencia(e.target.value)} limite={LIMITE_REFERENCIA} required={referenciaObrigatoria} disabled={ocupado} />
          <label className={css.corpoBloco}><input type="checkbox" checked={confirmado} onChange={(e) => setConfirmado(e.target.checked)} disabled={ocupado} /> Confirmo que já devolvi este valor ao cliente.</label>
          <p className={css.corpoBloco}>O registro gera uma saída no Caixa de hoje e preserva o recebimento original. O Caixa do dia precisa estar sem fechamento.</p>
          <Botao type="submit" variante="primario" disabled={!valido || ocupado} aria-busy={ocupado || undefined} motivo={passaDoLimite ? 'Encurte os campos que passam do limite.' : undefined}>{ocupado ? 'Registrando…' : 'Confirmar devolução já realizada'}</Botao>
          <Botao type="button" disabled={ocupado} onClick={() => setAberto(false)}>Voltar</Botao>
        </form>}
        <Botao disabled={ocupado} onClick={atualizar}>Atualizar devoluções</Botao>
      </div>
    </Bloco>
  )
}
