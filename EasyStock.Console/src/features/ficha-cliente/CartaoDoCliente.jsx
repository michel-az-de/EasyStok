import { useEffect, useState } from 'react'
import { apresentacaoDoNome, nomeDaConversa } from '../../dominio/nomeDoContato'
import { Botao } from '../../componentes/Botao'
import { Icone } from '../../componentes/Icone'
import { Tooltip } from '../../componentes/Tooltip'
import { useCatalogo } from '../../aplicacao/contextos'
import { useAcessoModulos } from '../../aplicacao/acessoModulos'
import { ehRestricao, ordenarTags, ROTULO_RESTRICAO, rotuloDaTag } from '../../dominio/cliente'
import { acoesDoCartao, botaoDaSituacao, leadSemCadastro, telefoneDaConversa } from '../../dominio/cadastroDoLead'
import { obterCandidatosCliente } from '../../aplicacao/vinculoCliente'
import { hashDoCadastroDoCliente } from '../../dominio/fichaCliente'
import { AcoesDoCliente } from './AcoesDoCliente'
import { ConsultaFreteCliente } from './ConsultaFreteCliente'
import { QuemEDoCliente } from './QuemEDoCliente'
import { copiarTexto } from './apresentacaoDaFicha'
import css from './ficha.module.css'
import notasCss from './NotasDoCliente.module.css'

// #1839: o que se vê sempre no Resumo, sem abrir nada: quem é o cliente (resumo da IA), quanto já
// comprou no total, o que costuma pedir, as tags e a última nota interna como post-it. O resto
// (endereço, histórico, conversas) segue em "Cliente e histórico".
export function CartaoDoCliente({ conversa, fonteApi, aoAbrir, aoCadastrar, aoVincular, aoVerEntrega, aoConsultarFrete, aoVerAoLado, focoFrete, mostrarEntrega = true }) {
  const { cliente } = conversa
  const modulos = useAcessoModulos().acoes ?? {}
  const [freteAberto, setFreteAberto] = useState(false)
  const [retorno, setRetorno] = useState(null) // 'copiado' | 'falhou'
  useEffect(() => {
    if (!retorno) return undefined
    const id = setTimeout(() => setRetorno(null), 2400)
    return () => clearTimeout(id)
  }, [retorno])
  const copiar = async (texto) => setRetorno(await copiarTexto(texto) ? 'copiado' : 'falhou')
  const semCadastro = conversa.conta === 'lead' || !conversa.clienteId
  const { rotulo } = apresentacaoDoNome(nomeDaConversa(conversa), { comanda: conversa.numeroComanda })
  const acoes = acoesDoCartao(conversa, { fonteApi })
  // #4071: a conversa não diz se o telefone já tem cadastro; a consulta de candidatos (só leitura) diz.
  // Sem a permissão de corrigir o vínculo (a API só dá à gerência), a janela travaria: resta cadastrar.
  const podeVincular = fonteApi && Boolean(modulos.corrigirVinculoClienteConversa)
  const telefone = podeVincular && leadSemCadastro(conversa) ? telefoneDaConversa(conversa) : ''
  const [achado, setAchado] = useState(null)
  useEffect(() => {
    if (!telefone) return undefined
    const controle = new AbortController()
    obterCandidatosCliente(conversa.id, telefone, controle.signal).then(
      (lista) => setAchado({ id: conversa.id, telefone, nome: lista?.[0]?.nome ?? null }), () => {})
    return () => controle.abort()
  }, [conversa.id, telefone])
  const dono = achado?.id === conversa.id && achado.telefone === telefone ? achado.nome : null
  const botao = aoCadastrar ? botaoDaSituacao(conversa, { dono }) : null
  const { restricoes } = useCatalogo()
  const tags = ordenarTags(cliente.tags ?? [], restricoes).filter((tag, indice) => indice < 4 || ehRestricao(tag, restricoes))
  return (
    <section className={css.cartaoCliente} aria-label={`Pedido de ${rotulo}`}>
      {/* #2780: cadastro desativado não some da conversa; o cartão diz e leva ao cadastro para reativar. */}
      {!semCadastro && cliente.inativo && (
        <p className={css.avisoInativo} role="status" data-aviso-inativo>
          <Icone nome="alerta" tamanho={16} />
          <span><strong>Cadastro desativado.</strong> Não aparece nas listas de clientes ativos. <a href={hashDoCadastroDoCliente(conversa.clienteId)}>Abrir o cadastro para reativar</a></span>
        </p>
      )}
      <QuemEDoCliente conversa={conversa} aoCopiar={copiar} />
      {/* #2232 (F2): o endereço fica como texto; copiar e abrir no mapa estão na fileira de ações (#3265, R1). */}
      {cliente.endereco && (
        <p className={css.enderecoCliente}>
          <Icone nome="map-pin" tamanho={16} />
          <Tooltip texto={cliente.endereco} soSeCortado><span className={css.enderecoClienteInline}>{cliente.endereco}</span></Tooltip>
        </p>
      )}
      <AcoesDoCliente conversa={conversa} conferir={acoes.vincular && !acoes.cadastrar} aoCopiar={copiar} />
      <output className={css.retornoCopia} aria-live="polite">
        {retorno === 'copiado' ? 'Copiado' : retorno === 'falhou' ? 'Não foi possível copiar' : ''}
      </output>
      {botao && <Botao largo variante="primario" icone={botao.tipo === 'vincular' ? 'usuarios' : 'ficha'} data-botao-da-situacao
        data-cadastrar-cliente={botao.tipo === 'cadastrar' || undefined} onClick={botao.tipo === 'vincular' ? aoVincular : aoCadastrar}>{botao.rotulo}</Botao>}
      {mostrarEntrega && <div className={notasCss.acoesCliente}>
        {aoVerEntrega
          ? <Botao data-foco-reserva={focoFrete} variante="texto" icone="moto" aria-label="Ver frete e entrega" onClick={aoConsultarFrete ?? aoVerEntrega}>Frete</Botao>
          : fonteApi && conversa.clienteId && cliente.endereco ? <Botao data-foco-reserva={focoFrete} variante="texto" icone="moto" aria-label="Consultar frete" onClick={aoConsultarFrete ?? (() => setFreteAberto(true))}>Frete</Botao>
            : fonteApi && conversa.clienteId && <Botao variante="texto" icone="map-pin" onClick={aoAbrir}>Adicionar endereço</Botao>}
      </div>}
      {tags.length > 0 && (
        // #2734: o cartão mostra só o resumo; a lista completa ("Tags do cliente") fica na Ficha, logo abaixo.
        <ul className={css.tagsCliente} aria-label="Resumo das tags do cliente">
          {tags.map((t) => <li key={t} className={ehRestricao(t, restricoes) ? css.tagRestricao : undefined}>
            {ehRestricao(t, restricoes) && <Icone nome="alerta" tamanho={16} rotulo={ROTULO_RESTRICAO} />}{rotuloDaTag(t)}</li>)}
        </ul>
      )}
      {freteAberto && <ConsultaFreteCliente conversa={conversa} aoFechar={() => setFreteAberto(false)}
        aoVerAoLado={aoVerAoLado ? (dados) => { setFreteAberto(false); aoVerAoLado(dados) } : undefined}
        aoEditarEndereco={() => { setFreteAberto(false); aoAbrir() }} />}
    </section>
  )
}
