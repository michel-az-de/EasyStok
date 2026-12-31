import { useUltimoPedidoDoCliente } from '../../../aplicacao/ultimoPedidoDoCliente'
import { useAcessoModulos } from '../../../aplicacao/acessoModulos'
import { Icone } from '../../../componentes/Icone'
import { Pilula } from '../../../componentes/Pilula'
import { ehRestricao, rotuloDaTag } from '../../../dominio/cliente'
import { DIAS_PARADA, ESTAGIOS_DA_LEITURA, leituraDoCliente, proximoPassoDoCliente, ritmoDoCliente } from '../../../dominio/leituraDoCliente'
import { pratosParaOferecer } from '../../../dominio/pratosParaOferecer'
import { useRelatarFalha } from './useFalhasDaFicha'
import css from './leituraDoCliente.module.css'

// #3344: o painel que abre a Ficha. Leitura do cliente com as palavras da lista de Clientes (estágio, risco, última
// compra, reclamações), o que oferecer (só de compra real) e a IA por clique, que age só quando a pessoa pede e devolve texto
// para revisar. O editor remonta o painel por cliente (key), então o estado nasce limpo a cada ficha. `relacao` é a linha da lista; sem ela (ficha aberta fora da lista) o painel mostra só o que o dossiê sabe.
export function LeituraDoCliente({ cliente, relacao, relacionamento, contexto, agora, restricoes = [], semDossie = false, relatar }) {
  const { acoes } = useAcessoModulos()
  const leitura = leituraDoCliente(relacao, agora)
  const { pedido: ultimoPedido, falha, recarregar } = useUltimoPedidoDoCliente(cliente.id, contexto, acoes.verPedidos === true)
  const pratos = pratosParaOferecer({ favorito: relacionamento?.favorito, ultimoPedido })
  const passo = proximoPassoDoCliente(leitura)
  const alergias = (relacionamento?.tags ?? []).filter((t) => ehRestricao(t, restricoes)).map(rotuloDaTag)
  const ritmo = ritmoDoCliente(relacionamento?.ritmo)
  const semCompra = Number(relacao?.compras) === 0
  // Sem o dossiê lido, o aviso das notas já conta a falha: aqui não se afirma que não há sugestão.
  const ofereceAlgo = pratos.length > 0 || semCompra || Boolean(falha) || !semDossie
  const naoCarregou = pratos.length === 0 && !semCompra ? falha : null
  useRelatarFalha(relatar, 'sugestoes', naoCarregou, false, recarregar, cliente.id)
  if (!leitura && pratos.length === 0 && !relacionamento) return null


  // #3387: a leitura vira o destaque da ficha. Primeiro o que não pode passar batido (restrição alimentar), depois o
  // número que decide a conversa (há quantos dias pediu, ao lado do ritmo que a API calculou), a régua do estágio com
  // os nomes dos passos, e o próximo passo em frase. "O que oferecer" e a IA por clique seguem abaixo, como antes.
  return <section className={css.painel} aria-label="Leitura do cliente" data-leitura-do-cliente>
    {alergias.length > 0 && <p className={css.restricao} data-restricao-da-ficha>
      <Icone nome="alerta" tamanho={20} /><span><strong>Restrição alimentar</strong> {alergias.join(', ')}</span>
    </p>}
    {leitura && <div className={css.leitura}>
      <div className={leitura.parada ? `${css.recencia} ${css.parada}` : css.recencia} data-recencia-da-ficha>
        <strong>{leitura.parada && <Icone nome="alerta" tamanho={24} />}{leitura.parada && ritmo && <span className="sr">{DIAS_PARADA} dias ou mais sem pedir: </span>}{leitura.ultimaCompra ?? 'Sem data da última compra'}</strong>
        {ritmo ? <small>{ritmo.texto}<span className="sr">. </span><span>{ritmo.apoio}</span></small> : leitura.parada ? <small>{DIAS_PARADA} dias ou mais sem pedir</small> : null}
      </div>
      <div className={css.estagio}>
        <span className={css.passos} role="img" aria-label={`Estágio ${leitura.posicao + 1} de 4: ${leitura.estagio}`}>
          {ESTAGIOS_DA_LEITURA.map((nome, i) => <span key={nome} className={i < leitura.posicao ? css.feito : i === leitura.posicao ? css.atual : undefined}>
            <i /><small aria-hidden="true">{nome}</small>
          </span>)}
        </span>
      </div>
      {(leitura.emRisco || leitura.reclamacaoAberta || leitura.reclamacaoResolvida) && <div className={css.sinais}>
        {leitura.emRisco && <Pilula tom="aviso" tamanho="inline" titulo="Comprou 2 vezes ou mais e está há 30 dias sem pedir.">Em risco</Pilula>}
        {leitura.reclamacaoAberta && <Pilula tom="perigo" tamanho="inline">{leitura.reclamacaoAberta}</Pilula>}
        {leitura.reclamacaoResolvida && <span>{leitura.reclamacaoResolvida}</span>}
      </div>}
      {passo && <p className={leitura.reclamacaoAberta ? `${css.passo} ${css.passoUrgente}` : css.passo} data-passo-da-ficha>
        <Icone nome={leitura.reclamacaoAberta ? 'alerta' : 'dica'} tamanho={20} /><span>{passo}</span>
      </p>}
    </div>}
    {ofereceAlgo && <div className={css.linha}>
      <div className={css.oferta}>
        <h3>O que oferecer</h3>
        {pratos.length > 0
          ? <ul className={css.pratos}>{pratos.map((p) => <li key={p.nome}><strong>{p.nome}</strong><small>{p.motivo}</small></li>)}</ul>
          : naoCarregou ? <p className={css.vazio}>As sugestões não carregaram.</p>
          : <p className={css.vazio}>{semCompra ? 'Sem compras ainda. Registre um pedido para ver sugestões.' : 'Sem sugestão de pratos por enquanto.'}</p>}
      </div>
    </div>}
  </section>
}
