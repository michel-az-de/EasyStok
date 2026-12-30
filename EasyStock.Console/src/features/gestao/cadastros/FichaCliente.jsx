import { useCallback, useEffect, useId, useRef, useState } from 'react'
import { adicionarEnderecoCliente, adicionarTelefoneCliente, obterCadastro, removerEnderecoCliente, removerTelefoneCliente } from '../../../aplicacao/cadastros'
import { listarPedidosDoCliente, obterPedido } from '../../../aplicacao/pedidosCadastro'
import { useAcessoModulos } from '../../../aplicacao/acessoModulos'
import { BarraDeAbas } from '../../../componentes/BarraDeAbas'
import { Botao } from '../../../componentes/Botao'
import { CampoTexto } from '../../../componentes/Campo'
import { Modal } from '../../../componentes/Modal'
import { Pilula } from '../../../componentes/Pilula'
import { Vazio } from '../../../componentes/Vazio'
import { telefoneNaTela } from '../../../dominio/cadastros'
import { semConfirmacao } from '../../../dominio/falha'
import { AvisoDeFalha } from './AvisoDeFalha'
import { useRelatarFalha } from './useFalhasDaFicha'
import { AVISO_NAO_CELULAR, avisoDeCelularBr } from '../../../dominio/validacaoDoCadastro'
import { abasDaFicha, aplicarNaFicha, corpoDoEndereco, corpoDoTelefone, ENDERECO_VAZIO, enderecoVaiComoPadrao, erroDoTelefoneExtra, errosDoEndereco, linhaDoEndereco, mensagemDaFicha, resumoDePedidos, telefonesDaFicha } from '../../../dominio/fichaCliente'
import { dataHora, mascaraCep, moeda } from '../../../dominio/formato'
import { rotuloDaSituacao, tituloDoPedido } from '../../../dominio/pedidosCadastro'
import { DetalhePedido } from './DetalhePedido'
import { NovoEndereco } from './NovoEndereco'
import { useConferenciaDeCep } from '../../../aplicacao/useSugestoesDeEndereco'
import css from './cadastros.module.css'
import perfil from './perfilDoCliente.module.css'

// #2495 (S6, I4): ficha do cliente existente no editor de Cadastros. Grava sozinha, fora do formulário: adicionar
// ou remover endereço e telefone não mexe no que a pessoa digitou acima nem marca o cadastro como alterado.
const TITULO = { endereco: 'Novo endereço', telefone: 'Novo telefone', removerEndereco: 'Remover endereço?', removerTelefone: 'Remover telefone?' }
const CONFIRMAR = { endereco: 'Adicionar endereço', telefone: 'Adicionar telefone', removerEndereco: 'Remover', removerTelefone: 'Remover' }
const SUCESSO = { endereco: 'Endereço adicionado.', telefone: 'Telefone adicionado.', removerEndereco: 'Endereço removido.', removerTelefone: 'Telefone removido.' }
// #2734 (A14): CEP e telefone ganham a máscara enquanto a pessoa digita, a mesma do campo Telefone do cadastro.
// O endereço também tem um campo `numero` (o da casa): a máscara de telefone só vale no formulário de telefone.
const comMascara = (acao, chave, valor) => (chave === 'cep' ? mascaraCep(valor) : acao === 'telefone' && chave === 'numero' ? telefoneNaTela(valor) : valor)
const pedirFechamento = (evento) => evento.currentTarget.closest('dialog')?.dispatchEvent(new Event('cancel', { cancelable: true }))

// Carregando é derivado (a resposta guardada é de outra chave), sem setState síncrono no efeito.
function usePedidosDoCliente(clienteId, { empresaId, identidade }, habilitado) {
  const [revisao, recarregar] = useState(0)
  const chave = `${clienteId}:${empresaId}:${revisao}`
  const [estado, definir] = useState({ chave: null, itens: [], erro: null })
  useEffect(() => {
    if (!habilitado) return undefined
    const controlador = new AbortController()
    listarPedidosDoCliente(clienteId, { empresaId, identidade }, controlador.signal).then(
      itens => { if (!controlador.signal.aborted) definir({ chave, itens, erro: null }) },
      e => { if (!controlador.signal.aborted) definir({ chave, itens: [], erro: e }) },
    )
    return () => controlador.abort()
  }, [chave, clienteId, empresaId, identidade, habilitado])
  const atual = estado.chave === chave
  return { itens: atual ? estado.itens : [], erro: atual ? estado.erro : null, carregando: habilitado && !atual, recarregar: () => recarregar(r => r + 1) }
}

// #2734: `relacionamento` é o dossiê já lido pelo editor (valor total, favorito e conversas recentes); sem
// `aoAbrirConversa` (cadastro com mudança por salvar) as conversas ficam listadas, mas não abrem.
// `conversasNoAtendimento` são as que o Atendimento já carregou. Vem por prop: este editor também abre pela
// Buscar na Casa, fora do AtendimentoProvider, e lá as conversas ficam só como registro.
// `aoGravar` avisa quem mostra a mesma pessoa (a Ficha do Atendimento) de que endereço ou telefone mudou.
export function FichaCliente({ cliente, detalhe, contexto, podeEditar, relacionamento, conversasNoAtendimento, aoAbrirConversa, aoGravar, relatar }) {
  const ids = { pedidos: useId(), enderecos: useId(), telefones: useId(), conversas: useId(), form: useId(), abas: useId() }
  // #3249: Pedidos, Endereços, Telefones e Conversas em abas, um painel por vez (padrão do ModalHistorico). Os ids são
  // desta ficha: o `painel-da-aba` padrão da BarraDeAbas já é o da Moldura no celular.
  const [abaEscolhida, escolherAba] = useState('pedidos')
  const { acoes } = useAcessoModulos()
  const vePedidos = acoes.verPedidos === true
  const pedidos = usePedidosDoCliente(cliente.id, contexto, vePedidos)
  useRelatarFalha(relatar, 'pedidos', pedidos.erro, pedidos.carregando, pedidos.recarregar, cliente.id)
  const [listas, definirListas] = useState({ enderecos: detalhe?.enderecos ?? [], telefones: detalhe?.telefones ?? [] })
  const [intencao, escolher] = useState(null)
  const [form, definirForm] = useState(ENDERECO_VAZIO)
  // #4043: o Novo endereço começa na busca (etapa "buscar") e guarda o texto digitado para o descarte.
  const [etapaEndereco, definirEtapaEndereco] = useState('buscar')
  const [busca, definirBusca] = useState('')
  const preencherEndereco = useCallback(campos => definirForm(atual => (Object.entries(campos).every(([chave, valor]) => atual[chave] === valor) ? atual : { ...atual, ...campos })), [])
  // A sugestão escolhida e a conferência do CEP moram aqui para o botão do rodapé e o Enter esperarem por ela.
  const [sugestaoEndereco, escolherSugestaoEndereco] = useState(null)
  const conferencia = useConferenciaDeCep(sugestaoEndereco, contexto)
  const [whatsapp, marcarWhatsapp] = useState(false)
  const [erros, definirErros] = useState({})
  // Trocar de etapa ou de sugestão tira o erro antigo: ele não fica sobre um valor já corrigido.
  const irParaEtapaEndereco = useCallback((etapa, campos) => { definirEtapaEndereco(etapa); definirErros({}); if (campos) definirForm(atual => ({ ...atual, ...campos })) }, [])
  const [erro, falhar] = useState(null)
  const [ocupado, ocupar] = useState(false)
  const [sucesso, avisar] = useState(null)
  const [pedidoAberto, abrirPedido] = useState(null)
  const [abrindo, marcarAbrindo] = useState(null)
  const [naoAbriu, anotarNaoAbriu] = useState(null)
  // #4124: com uma gravação em dúvida, `lendo` enquanto a ficha confere e `erro` se a releitura cair.
  const [releitura, marcarReleitura] = useState({})
  const emVoo = useRef(false)
  const formRef = useRef(null)
  const leitura = useRef(0)
  const emDuvida = useRef(false)
  const montado = useRef(true)
  useEffect(() => { montado.current = true; return () => { montado.current = false } }, [])
  // #2734: removido o endereço ou o telefone, o botão que tinha o foco sai da tela. O foco vai para o controle da
  // mesma seção; sem isto ele caía no X do cadastro. Roda depois da limpeza do Modal, que devolve o foco antes.
  const botaoEndereco = useRef(null)
  const botaoTelefone = useRef(null)
  const focoPendente = useRef(null)
  useEffect(() => {
    const alvo = focoPendente.current
    if (!alvo) return
    focoPendente.current = null
    alvo.current?.focus()
  })
  const resumo = resumoDePedidos(cliente)
  const telefones = telefonesDaFicha(listas.telefones)
  const recentes = relacionamento?.conversas ?? []
  const abas = abasDaFicha({ pedidos: cliente.orderCount, enderecos: listas.enderecos.length, telefones: telefones.length, comConversas: Boolean(relacionamento) })
  const ativa = abas.some(a => a.id === abaEscolhida) ? abaEscolhida : 'pedidos'
  const idPainel = `${ids.abas}painel`, prefixoAba = `${ids.abas}aba`
  // Só abre daqui a conversa que o Atendimento já carregou; as outras ficam como registro.
  const noAtendimento = new Set(conversasNoAtendimento ?? [])
  const digitando = Boolean(intencao) && !intencao.acao.startsWith('remover')
  const buscandoEndereco = intencao?.acao === 'endereco' && (etapaEndereco === 'buscar' || conferencia.estado === 'conferindo')
  const comTexto = digitando && (Object.values(form).some(valor => String(valor ?? '').trim()) || busca.trim() !== '')

  const abrir = (acao, alvo = null) => { falhar(null); anotarNaoAbriu(null); avisar(null); definirErros({}); definirForm(acao === 'telefone' ? { numero: '' } : ENDERECO_VAZIO); definirEtapaEndereco('buscar'); definirBusca(''); escolherSugestaoEndereco(null); marcarWhatsapp(false); escolher({ acao, alvo }) }
  const fechar = () => { if (!emVoo.current) escolher(null) }
  const mudar = (chave, valor) => { definirForm(atual => ({ ...atual, [chave]: comMascara(intencao?.acao, chave, valor) })); definirErros(atual => ({ ...atual, [chave]: null })) }

  async function confirmar(evento) {
    evento?.preventDefault()
    if (emVoo.current || !intencao) return
    const { acao, alvo } = intencao
    // #4043: enquanto a conferência do CEP roda, Enter e gravar esperam: nada vai sem o CEP da sugestão.
    if (acao === 'endereco' && conferencia.estado === 'conferindo') return
    const problemas = acao === 'endereco' ? errosDoEndereco(form) : acao === 'telefone' && erroDoTelefoneExtra(form.numero) ? { numero: erroDoTelefoneExtra(form.numero) } : {}
    if (Object.keys(problemas).length) {
      // Erro de campo que a confirmação não mostra (rua, bairro, cidade, UF) abre o formulário completo, com o erro à vista.
      if (acao === 'endereco' && etapaEndereco === 'confirmar' && ['logradouro', 'bairro', 'cidade', 'estado'].some(campo => campo in problemas)) definirEtapaEndereco('formulario')
      definirErros(problemas)
      requestAnimationFrame(() => formRef.current?.querySelector('[aria-invalid="true"]')?.focus())
      return
    }
    emVoo.current = true; ocupar(true); falhar(null)
    const corpo = acao === 'endereco' ? corpoDoEndereco(form, contexto.empresaId, enderecoVaiComoPadrao(listas.enderecos))
      : acao === 'telefone' ? corpoDoTelefone(form.numero, whatsapp, contexto.empresaId) : null
    try {
      const resposta = acao === 'endereco' ? await adicionarEnderecoCliente(cliente.id, corpo, contexto)
        : acao === 'telefone' ? await adicionarTelefoneCliente(cliente.id, corpo, contexto)
        : acao === 'removerEndereco' ? await removerEnderecoCliente(cliente.id, alvo.id, contexto)
        : await removerTelefoneCliente(cliente.id, alvo.id, contexto)
      // A Ficha do Atendimento relê a pessoa mesmo que este editor já tenha fechado, e também sem resposta: pode ter entrado.
      aoGravar?.()
      if (!montado.current) return
      if (acao === 'removerEndereco') focoPendente.current = botaoEndereco
      if (acao === 'removerTelefone') focoPendente.current = botaoTelefone
      escolher(null); avisar(SUCESSO[acao])
      definirListas(atual => aplicarNaFicha(atual, acao, alvo, corpo, resposta?.id))
      sincronizar()
    } catch (e) {
      if (semConfirmacao(e)) aoGravar?.()
      if (!montado.current) return
      falhar(mensagemDaFicha(acao, e))
      if (semConfirmacao(e)) { emDuvida.current = true; sincronizar() }
    }
    finally { emVoo.current = false; if (montado.current) ocupar(false) }
  }

  // Gravação confirmada: a recarga só traz o que o servidor guardou e, se falhar, a lista local fica. Sem resposta (#4124),
  // a recarga é o que a pessoa vai conferir: se falhar, a ficha diz. Vale a última leitura.
  async function sincronizar() {
    const minha = ++leitura.current
    const vale = () => montado.current && minha === leitura.current
    if (emDuvida.current) marcarReleitura({ lendo: true })
    try {
      const atual = await obterCadastro('clientes', cliente.id, contexto)
      if (!vale()) return
      definirListas({ enderecos: atual.detalhe?.enderecos ?? [], telefones: atual.detalhe?.telefones ?? [] })
      emDuvida.current = false; marcarReleitura({})
    } catch (e) { if (emDuvida.current && vale()) marcarReleitura({ erro: e }) }
  }

  async function verPedido(item) {
    if (abrindo) return
    marcarAbrindo(item.id); anotarNaoAbriu(null)
    try { const dados = await obterPedido(item.id, contexto); if (montado.current) abrirPedido(dados) }
    catch (e) { if (montado.current) { avisar(null); anotarNaoAbriu({ item, e }) } }
    finally { if (montado.current) marcarAbrindo(null) }
  }

  return <div className={css.ficha}>
    {/* #2734: a região de aviso fica sempre na tela; o leitor de tela só anuncia o que muda dentro dela. */}
    <div role="status" className={css.vivo}>{sucesso && <p className={css.sucesso}>{sucesso}</p>}{!intencao && releitura.lendo && <p className={css.legenda}>Conferindo os endereços e os telefones…</p>}</div>
    {!intencao && naoAbriu && <AvisoDeFalha oQue="O pedido não abriu." erro={naoAbriu.e} aoRepetir={() => verPedido(naoAbriu.item)} aoAtualizar={() => { anotarNaoAbriu(null); pedidos.recarregar() }} aoFechar={() => anotarNaoAbriu(null)} />}
    {!intencao && releitura.erro && <AvisoDeFalha oQue="Não deu para atualizar os endereços e os telefones." erro={releitura.erro} aoRepetir={sincronizar} />}
    <BarraDeAbas abas={abas} ativa={ativa} aoTrocar={escolherAba} idPainel={idPainel} prefixoId={prefixoAba} rotulo="Partes da ficha" rolavel className={perfil.abas} />
    <div role="tabpanel" id={idPainel} aria-labelledby={`${prefixoAba}-${ativa}`} tabIndex={0} className={perfil.painelDaAba}>
    {ativa === 'pedidos' && <section aria-labelledby={ids.pedidos}>
      {/* #3387: a aba já diz "Pedidos"; o título fica para o leitor de tela. Valor total e o que costuma pedir saíram
          daqui: o total está no cartão e o prato em "O que oferecer", e a ficha não repete o mesmo número. */}
      <h3 id={ids.pedidos} className="sr">Pedidos</h3>
      <p><strong>{resumo.contagem}</strong>{resumo.ultimo && <> · {resumo.ultimo}</>}</p>
      {vePedidos && (pedidos.erro ? <p className={css.legenda}>Os pedidos não carregaram.</p>
        : pedidos.carregando ? <p className={css.legenda}>Carregando pedidos…</p>
        : pedidos.itens.length > 0 && <ul className={`${css.itensFicha} ${perfil.pedidos}`} aria-label="Últimos pedidos">{pedidos.itens.map(p => <li key={p.id}>
          {/* #3387: data e situação à esquerda, o valor alinhado à direita em algarismos de mesma largura. */}
          <span><strong>{tituloDoPedido(p)}</strong><small>{[p.criadoEm && dataHora(p.criadoEm), rotuloDaSituacao(p.status)].filter(Boolean).join(' · ')}</small></span>
          <span className={perfil.valorDoPedido}>{moeda(p.total)}</span>
          <Botao disabled={Boolean(abrindo)} onClick={() => verPedido(p)} aria-label={`Abrir ${tituloDoPedido(p)}`}>{abrindo === p.id ? 'Abrindo…' : 'Abrir'}</Botao>
        </li>)}</ul>)}
    </section>}
    {ativa === 'enderecos' && <section aria-labelledby={ids.enderecos}>
      <div className={css.barra}><h3 id={ids.enderecos}>Endereços</h3>{podeEditar && <Botao ref={botaoEndereco} icone="mais" onClick={() => abrir('endereco')}>Adicionar endereço</Botao>}</div>
      {listas.enderecos.length === 0 ? <Vazio variante="linha" titulo="Nenhum endereço cadastrado." />
        : <ul className={css.itensFicha}>{listas.enderecos.map(e => { const linha = linhaDoEndereco(e); return <li key={e.id}>
          <span><strong>{linha.principal}</strong>{linha.detalhe && <small>{linha.detalhe}</small>}</span>
          <span className={css.acoes}>{e.padrao && <Pilula fina>Padrão</Pilula>}{podeEditar && <Botao variante="texto" aria-label={`Remover endereço ${linha.principal}`} onClick={() => abrir('removerEndereco', e)}>Remover</Botao>}</span>
        </li> })}</ul>}
    </section>}
    {ativa === 'telefones' && <section aria-labelledby={ids.telefones}>
      <div className={css.barra}><h3 id={ids.telefones}>Telefones</h3>{podeEditar && <Botao ref={botaoTelefone} icone="mais" onClick={() => abrir('telefone')}>Adicionar telefone</Botao>}</div>
      {telefones.length === 0 ? <Vazio variante="linha" titulo="Nenhum telefone extra." />
        : <ul className={css.itensFicha}>{telefones.map(t => { const numero = telefoneNaTela(t.numero) || t.numero; return <li key={t.id}>
          <span><strong>{numero}</strong></span>
          <span className={css.acoes}>{t.principal && <Pilula fina>Principal</Pilula>}{t.principal && avisoDeCelularBr(t.numero) && <Pilula tom="aviso" fina>Sem celular para pedido</Pilula>}{t.whatsapp && <Pilula fina>WhatsApp</Pilula>}{podeEditar && t.removivel && <Botao variante="texto" aria-label={`Remover telefone ${numero}`} onClick={() => abrir('removerTelefone', t)}>Remover</Botao>}</span>
        </li> })}</ul>}
      {telefones.some(t => t.principal) && <p className={css.legenda}>O telefone principal identifica a pessoa no Atendimento e não sai por esta lista.</p>}
      {/* #3155: o principal que o Novo pedido recusa (fixo, de outro país) ganha selo e a frase do motivo. */}
      {telefones.some(t => t.principal && avisoDeCelularBr(t.numero)) && <p className={css.legenda}>{AVISO_NAO_CELULAR}</p>}
    </section>}
    {ativa === 'conversas' && relacionamento && <section aria-labelledby={ids.conversas}>
      <div className={css.barra}><h3 id={ids.conversas}>Conversas recentes</h3></div>
      {recentes.length === 0 ? <Vazio variante="linha" titulo="Nenhuma conversa ainda." />
        : <ul className={css.itensFicha}>{recentes.map(c => <li key={c.id}>
          <span>{[c.canal, c.estado, c.em].filter(Boolean).join(' · ')}</span>
          {noAtendimento.has(c.id) && <Botao disabled={!aoAbrirConversa} onClick={() => aoAbrirConversa?.(c.id)} aria-label={`Abrir conversa de ${[c.canal, c.em].filter(Boolean).join(', ')}`}>Abrir conversa</Botao>}
        </li>)}</ul>}
      {/* #2734: conversa sem botão tem explicação; pela Buscar na Casa nenhuma abre daqui. */}
      {recentes.some(c => !noAtendimento.has(c.id)) && <p className={css.legenda}>{conversasNoAtendimento
        ? 'Só a conversa que está na lista do Atendimento abre daqui. As outras ficam como registro.'
        : 'Aqui as conversas ficam como registro. Para abrir uma, use o Atendimento.'}</p>}
      {!aoAbrirConversa && recentes.some(c => noAtendimento.has(c.id)) && <p className={css.legenda}>Salve ou descarte as mudanças do cadastro para abrir uma conversa.</p>}
    </section>}
    </div>
    {intencao && <Modal titulo={TITULO[intencao.acao]} largura={intencao.acao === 'endereco' ? 'md' : 'sm'} focarCampo={digitando} aoFechar={ocupado ? undefined : fechar} segurarFechamento={ocupado} confirmarDescarte={comTexto && !ocupado}
      rodape={<><Botao disabled={ocupado} onClick={digitando ? pedirFechamento : fechar}>Cancelar</Botao><Botao variante={intencao.acao.startsWith('remover') ? 'perigo' : 'primario'} disabled={ocupado || buscandoEndereco} aria-busy={conferencia.estado === 'conferindo' || undefined} motivo={buscandoEndereco ? (etapaEndereco === 'buscar' ? 'Escolha um endereço ou preencha à mão.' : 'Confirmando o CEP desta rua.') : undefined} {...(intencao.acao.startsWith('remover') ? { onClick: confirmar } : { tipo: 'submit', form: ids.form })}>{ocupado ? 'Salvando…' : CONFIRMAR[intencao.acao]}</Botao></>}>
      {intencao.acao === 'endereco' && <NovoEndereco etapa={etapaEndereco} irPara={irParaEtapaEndereco} preencher={preencherEndereco} busca={busca} aoMudarBusca={definirBusca}
        form={form} mudar={mudar} erros={erros} ocupado={ocupado} contexto={contexto} escolhida={sugestaoEndereco} escolher={escolherSugestaoEndereco} conferencia={conferencia} formId={ids.form} formRef={formRef} aoEnviar={confirmar} />}
      {intencao.acao === 'telefone' && <form id={ids.form} ref={formRef} onSubmit={confirmar} noValidate>
        <CampoTexto rotulo="Telefone" obrigatorio tipo="tel" inputMode="tel" value={form.numero ?? ''} erro={erros.numero} disabled={ocupado} onChange={e => mudar('numero', e.target.value)} />
        <label className={css.check}><input type="checkbox" checked={whatsapp} disabled={ocupado} onChange={e => marcarWhatsapp(e.target.checked)} />Tem WhatsApp</label>
      </form>}
      {intencao.acao === 'removerEndereco' && <p>{linhaDoEndereco(intencao.alvo).principal} sai do cadastro. Para mudar um endereço, remova e adicione de novo.</p>}
      {intencao.acao === 'removerTelefone' && <p>{telefoneNaTela(intencao.alvo.numero) || intencao.alvo.numero} sai do cadastro.</p>}
      {erro && <p className={css.erro} role="alert">{erro}</p>}
    </Modal>}
    {pedidoAberto && <DetalhePedido dados={pedidoAberto} aoFechar={() => abrirPedido(null)} />}
  </div>
}
