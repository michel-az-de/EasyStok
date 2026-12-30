import { useEffect, useId, useRef, useState } from 'react'
import { Modal, pedirFechamento } from '../../../componentes/Modal'
import { Botao } from '../../../componentes/Botao'
import { CampoTexto, CampoSelecao, CampoArea } from '../../../componentes/Campo'
import { CampoReais } from '../../../componentes/CampoReais'
import { useAcessoModulos } from '../../../aplicacao/acessoModulos'
import { erroDoLimite, algumPassaDoLimite } from '../../../componentes/limiteDoCampo'
import { moeda, lerMoeda, moedaAltaDemais } from '../../../dominio/formato'
import { METODOS_CAIXA, nomeDoMetodoCaixa } from '../../../dominio/caixa'
import { nomeDoTipoDeCategoria, diaFinanceiro, instanteFinanceiro, parcelasFinanceiras, motivoContaInvalida, palavrasDoLado, mensagemFinanceira, falhaFinanceira, oQueFalta, lerParcelas, corpoDaNovaCategoria, motivoDaNovaCategoria } from '../../../dominio/financeiro'
import { useOperacaoFinanceira, listarCategoriasFinanceiras, salvarContaFinanceira, registrarParcelaFinanceira, salvarCadastroFinanceiro, adicionarParcelaFinanceira } from '../../../aplicacao/useFinanceiroApi'
import { criarChaveDeEnvio } from '../../../aplicacao/chaveDeEnvio'
import { CONTINUA_AQUI, falhaDeEscrita, falhaDeLeitura, saidaDaFalha, semConfirmacao } from '../../../dominio/falha'
import css from './financeiro.module.css'

export function DinheiroFinanceiro({ rotulo, centavos, aoMudar, disabled, ...props }) {
  // #2005 (console-04): em reais, como o caixa ("100" é R$ 100,00). Campo vazio vale zero.
  return <CampoReais rotulo={rotulo} centavos={centavos} ler={lerMoeda} disabled={disabled} erro={moedaAltaDemais(centavos) ? 'Valor alto demais' : null} aoMudar={(valor) => aoMudar(valor ?? 0)} {...props} />
}
// #2095 (F4): texto técnico do servidor vira uma frase humana.
export function ErroFinanceiro({ erro }) { return erro ? <p role="alert" className={css.erro}>{mensagemFinanceira(erro)}</p> : null }

// #4124: a leitura que falhou diz o que não carregou; o botão repete a mesma leitura ou, no 404, atualiza a lista.
export function FalhaFinanceira({ oQue, consulta, aoAtualizar = consulta.recarregar }) {
  const saida = saidaDaFalha(consulta.falha)
  return <div className={css.falha}><ErroFinanceiro erro={falhaDeLeitura(oQue, falhaFinanceira(consulta.falha))} />{saida && <Botao icone="refresh-cw" onClick={saida === 'atualizar' ? aoAtualizar : consulta.recarregar}>{saida === 'atualizar' ? 'Atualizar a lista' : 'Tentar de novo'}</Botao>}</div>
}

// #3389: a forma nasce sem valor e é obrigatória; o Pix pré-marcado passava sem o operador olhar.
const opcoesDaForma = [{ valor: '', rotulo: 'Escolha a forma' }, ...METODOS_CAIXA.map((item) => ({ valor: item, rotulo: nomeDoMetodoCaixa(item) }))]

// #4124: `propria` marca a falha que já chega com a frase inteira (a conta salva sem o pagamento).
const fraseDaFalha = (operacao, oQue, opcoes) => (!operacao.erro || operacao.falha?.propria ? operacao.erro : falhaDeEscrita(oQue, falhaFinanceira(operacao.falha), opcoes))

// #917: fora dos modais, para a chave valer também se ela fechar e abrir o formulário de novo.
const envioDaConta = criarChaveDeEnvio()
const envioDaParcela = criarChaveDeEnvio()

function FormularioFinanceiro({ oQue, fica = CONTINUA_AQUI, comChave = false, onde = '', titulo, aoFechar, operacao, aoEnviar, children, salvar = 'Salvar', fechar = 'Cancelar', valido = true, motivo = null, digitado = false, varianteSalvar = 'primario' }) {
  const id = useId()
  const falhou = fraseDaFalha(operacao, oQue, { fica, comChave, onde })
  const sair = () => { aoFechar(); operacao.aoSair() }
  // #2258: com algo digitado, Esc, fundo e X perguntam antes de descartar; durante o envio nada fecha.
  return <Modal titulo={titulo} aoFechar={operacao.ocupado ? undefined : sair} segurarFechamento={operacao.ocupado} confirmarDescarte={digitado && !operacao.ocupado} largura="min(720px, calc(100vw - 24px))" rodape={<>{/* #3389: o erro da API fica no rodapé, junto do Salvar, sempre à vista; no fim do formulário ele caía fora da vista. */}{falhou && <div className={css.erroRodape}><ErroFinanceiro erro={falhou} /></div>}<Botao disabled={operacao.ocupado} onClick={pedirFechamento}>{fechar}</Botao><Botao tipo="submit" form={id} variante={varianteSalvar} motivo={!valido && !operacao.ocupado ? motivo : undefined} disabled={!valido || operacao.ocupado}>{operacao.ocupado ? 'Salvando…' : salvar}</Botao></>}>
    <form id={id} className={css.formulario} onSubmit={(evento) => { evento.preventDefault(); if (valido && !operacao.ocupado) aoEnviar() }}>
      <fieldset disabled={operacao.ocupado} className={css.campos}>{children}</fieldset>
    </form>
  </Modal>
}

export function ModalContaFinanceira({ lado, conta, cadastros, aoFechar, aoGravar, aoCriar, aoCriarCategoria }) {
  const [descricao, setDescricao] = useState(conta?.descricao ?? '')
  const [categoria, setCategoria] = useState(conta?.categoriaFinanceiraId ?? '')
  const [centro, setCentro] = useState(conta?.centroCustoId ?? '')
  const [observacoes, setObservacoes] = useState(conta?.observacoes ?? '')
  const [centavos, setCentavos] = useState(0)
  // #2258 (F13): texto de dígitos; o número sai de `lerParcelas`.
  const [parcelasTexto, setParcelasTexto] = useState('1')
  const [vencimento, setVencimento] = useState(diaFinanceiro())
  const [emissao, setEmissao] = useState(diaFinanceiro())
  const [emitir, setEmitir] = useState(true)
  // #2095 (C7): "Já foi paga/recebida" registra a parcela única no mesmo gesto.
  const [jaFeito, setJaFeito] = useState(false)
  const [metodo, setMetodo] = useState('')
  const [dataFeito, setDataFeito] = useState(diaFinanceiro())
  const [referencia] = useState(() => crypto.randomUUID())
  const criada = useRef(null)
  // Revisão #2105 (3): criada a conta, os campos dela travam; a nova tentativa só registra o pagamento.
  const [travada, setTravada] = useState(false)
  const palavras = palavrasDoLado(lado)
  const operacao = useOperacaoFinanceira(aoGravar)
  const tipo = lado === 'pagar' ? 'Despesa' : 'Receita'
  const parcelasLidas = lerParcelas(parcelasTexto)
  const quantidade = parcelasLidas.erro ? null : parcelasLidas.quantidade
  // #2258 (F12): categoria criada ali mesmo entra na escolha e vem selecionada.
  const { acoes } = useAcessoModulos()
  const podeCriarCategoria = acoes.gerenciarCategoriasFinanceiras === true
  const [criadas, setCriadas] = useState([])
  const [criandoCategoria, setCriandoCategoria] = useState(false)
  const [nomeNovaCategoria, setNomeNovaCategoria] = useState('')
  const criacao = useOperacaoFinanceira()
  const campoNovaCategoria = useRef(null)
  // #3159: fechado o bloco, o foco não cai no body: Criar leva ao campo Categoria (com a nova escolhida), Cancelar volta ao
  // "+ Nova categoria" que o abriu. O alvo só monta depois do commit, por isso o efeito.
  const campoCategoria = useRef(null)
  const botaoNovaCategoria = useRef(null)
  const voltarPara = useRef(null)
  useEffect(() => {
    if (criandoCategoria) { campoNovaCategoria.current?.focus(); return }
    voltarPara.current?.current?.focus(); voltarPara.current = null
  }, [criandoCategoria])
  const todasCategorias = [...cadastros.categorias, ...criadas.filter((nova) => !cadastros.categorias.some((item) => item.id === nova.id))]
  const categorias = todasCategorias.filter((item) => (item.ativa && [tipo, 'Ambas'].includes(item.tipo)) || item.id === categoria)
  const criarCategoria = async () => {
    if (motivoDaNovaCategoria(nomeNovaCategoria) || algumPassaDoLimite([nomeNovaCategoria, 100]) || criacao.ocupado) return
    const corpo = corpoDaNovaCategoria(nomeNovaCategoria, lado)
    let nova = null
    // O nome repetido é o da API: mesmo nível, sem olhar maiúsculas; a de Ambas também serve a esta conta.
    const naLista = async () => (await listarCategoriasFinanceiras()).find((item) => item.ativa && !item.parentId && item.nome.toLowerCase() === corpo.nome.toLowerCase() && [corpo.tipo, 'Ambas'].includes(item.tipo))
    const ok = await criacao.executar(async () => {
      // #4124: sem resposta, ou recusada porque já existe, a categoria pode estar na lista: achada, é ela que entra na escolha.
      const resposta = await salvarCadastroFinanceiro('categorias', corpo).catch(async (erro) => {
        const existente = await naLista().catch(() => null)
        if (!existente) throw erro
        return existente
      })
      nova = resposta?.id ? resposta : await naLista()
      if (!nova) throw Object.assign(new Error('A categoria foi criada, mas não apareceu na lista. Feche e abra a conta de novo.'), { propria: true })
    })
    // Na falha o botão estava desligado e o foco pode ter caído no body: volta ao nome, onde o erro aparece.
    if (!ok) { campoNovaCategoria.current?.focus(); return }
    setCriadas((atual) => [...atual, { ativa: true, ...corpo, ...nova }])
    setCategoria(nova.id); setNomeNovaCategoria(''); voltarPara.current = campoCategoria; setCriandoCategoria(false)
    aoCriarCategoria?.()
  }
  const parcelas = parcelasFinanceiras(centavos, quantidade, vencimento)
  const registrarJunto = !conta && jaFeito && quantidade === 1 && emitir
  // Só some a caixa "Já foi paga" com mais de uma parcela; valor inválido no campo não a esconde.
  const parcelaUnica = !(quantidade > 1)
  const digitado = !conta && !travada && Boolean(descricao.trim() || centavos > 0 || observacoes.trim() || categoria || centro)
  // #2792: sem `maxLength`; a descrição acima de 200 trava o Salvar com a frase do limite.
  const faltaNoPagamento = [registrarJunto && !metodo && palavras.forma.toLowerCase(), registrarJunto && !dataFeito && palavras.data.toLowerCase()]
  const motivo = !travada && erroDoLimite(descricao, 200) ? 'Encurte a descrição para salvar.' : travada ? oQueFalta(faltaNoPagamento) : conta
    ? oQueFalta([!descricao.trim() && 'descrição', !categoria && 'categoria'])
    : motivoContaInvalida({ descricao, categoria, centavos, quantidade, emissao, vencimento, outrasFaltas: faltaNoPagamento })
      ?? (moedaAltaDemais(centavos) ? 'Valor alto demais.' : null)
  const valido = !motivo && (conta || parcelas.length > 0)
  const salvar = async () => {
    const corpo = { descricao: descricao.trim(), observacoes }
    if (!conta || categoria !== conta.categoriaFinanceiraId) corpo.categoriaFinanceiraId = categoria
    if (!conta || centro !== (conta.centroCustoId ?? '')) corpo.centroCustoId = centro || null
    if (!conta) Object.assign(corpo, { dataEmissao: instanteFinanceiro(emissao), parcelas, emitirAposCriar: emitir, origem: 'Manual' })
    const ok = await operacao.executar(async () => {
      // Se o registro falhar, a conta já existe: a lista recarrega já e a nova tentativa só registra.
      if (!criada.current) {
        const chave = conta ? null : envioDaConta.para({ lado, ...corpo })
        criada.current = await salvarContaFinanceira(lado, corpo, conta?.id, chave)
        envioDaConta.confirmar(chave)
        if (registrarJunto) { setTravada(true); await aoGravar?.() }
      }
      const parcela = criada.current?.parcelas?.[0]
      if (registrarJunto && parcela) {
        try { await registrarParcelaFinanceira(lado, criada.current.id, parcela.id, { valor: parcela.saldo ?? parcela.valor, metodo, dataPagamento: instanteFinanceiro(dataFeito), observacao: '', gatewayProvedor: 'Manual', gatewayTransactionId: referencia }) }
        catch (erro) {
          const falha = falhaFinanceira(erro)
          const frase = semConfirmacao(erro)
            ? `A conta foi salva. ${falhaDeEscrita(`O ${palavras.registro} não foi registrado.`, falha, { comChave: true })}`
            : falhaDeEscrita(`A conta foi salva, mas o ${palavras.registro} não foi registrado.`, falha)
          throw Object.assign(new Error(frase), { propria: true, status: erro.status })
        }
      }
    })
    if (ok) fechar()
  }
  // Fechar depois de criar (mesmo se o registro falhou) abre a conta criada para terminar ali.
  const fechar = () => { aoFechar(); if (!conta && criada.current?.id) aoCriar?.(criada.current) }
  return <FormularioFinanceiro oQue="A conta não foi salva." comChave titulo={conta ? 'Editar conta' : `Nova conta a ${lado}`} aoFechar={fechar} operacao={operacao} aoEnviar={salvar} valido={valido} motivo={motivo} digitado={digitado} salvar={travada ? `Registrar ${palavras.registro}` : 'Salvar'}>
    {travada && <output className={css.aviso}>A conta já foi criada e aparece na lista. {semConfirmacao(operacao.falha) ? 'Para' : `Falta só registrar o ${palavras.registro}; para`} mudar a conta, feche e abra o detalhe.</output>}
    <fieldset disabled={travada} className={css.campos}>
    <CampoTexto rotulo="Descrição" obrigatorio required limite={200} dica="Até 200 caracteres." erro={descricao && !descricao.trim() ? 'Escreva a descrição da conta.' : null} value={descricao} onChange={(e) => setDescricao(e.target.value)} />
    <div className={css.grade}>
      <div className={css.categoria}>
        <CampoSelecao ref={campoCategoria} rotulo="Categoria financeira" obrigatorio required value={categoria} onChange={(e) => setCategoria(e.target.value)} opcoes={[{ valor: '', rotulo: 'Escolha a categoria' }, ...categorias.map((item) => ({ valor: item.id, rotulo: item.nome }))]} />
        {podeCriarCategoria && !criandoCategoria && <Botao ref={botaoNovaCategoria} variante="texto" onClick={() => setCriandoCategoria(true)}>+ Nova categoria</Botao>}
      </div>
      <CampoSelecao rotulo="Centro de custo" value={centro} dica="Ex.: Cozinha, Entregas" onChange={(e) => setCentro(e.target.value)} opcoes={[...(!conta?.centroCustoId ? [{ valor: '', rotulo: 'Sem centro de custo' }] : []), ...cadastros.centros.filter((item) => item.ativo || item.id === centro).map((item) => ({ valor: item.id, rotulo: item.nome }))]} />
    </div>
    {podeCriarCategoria && criandoCategoria && <fieldset className={css.novaCategoria}><legend className="sr">Nova categoria</legend>
      <CampoTexto ref={campoNovaCategoria} rotulo={`Nome da nova categoria de ${tipo.toLowerCase()}`} limite={100} erro={fraseDaFalha(criacao, 'A categoria não foi salva.', { fica: CONTINUA_AQUI, comChave: true })} value={nomeNovaCategoria} onChange={(e) => setNomeNovaCategoria(e.target.value)} onKeyDown={(e) => { if (e.key === 'Enter') { e.preventDefault(); criarCategoria() } }} />
      <Botao variante="primario" disabled={Boolean(motivoDaNovaCategoria(nomeNovaCategoria)) || algumPassaDoLimite([nomeNovaCategoria, 100]) || criacao.ocupado} onClick={criarCategoria}>{criacao.ocupado ? 'Criando…' : 'Criar categoria'}</Botao>
      <Botao variante="texto" disabled={criacao.ocupado} onClick={() => { voltarPara.current = botaoNovaCategoria; setCriandoCategoria(false); setNomeNovaCategoria(''); criacao.limpar() }}>Não criar categoria</Botao>
    </fieldset>}
    {!categorias.length && !criandoCategoria && <p className={css.aviso}>{podeCriarCategoria ? `Ainda não há categoria de ${tipo.toLowerCase()}. Use "+ Nova categoria" para criar a primeira.` : `Ainda não há categoria de ${tipo.toLowerCase()}. Peça a quem administra a loja para cadastrar uma.`}</p>}
    {!conta && <>
      <div className={css.grade}><DinheiroFinanceiro rotulo="Valor total" obrigatorio centavos={centavos} aoMudar={setCentavos} /><CampoTexto rotulo="Data de emissão" tipo="date" obrigatorio required value={emissao} onChange={(e) => setEmissao(e.target.value)} /></div>
      <div className={css.grade}><CampoTexto rotulo="Quantidade de parcelas" inputMode="numeric" autoComplete="off" dica="De 1 a 60" obrigatorio required erro={parcelasLidas.erro} value={parcelasTexto} onChange={(e) => setParcelasTexto(lerParcelas(e.target.value).texto)} /><CampoTexto rotulo="Primeiro vencimento" tipo="date" obrigatorio required min={emissao || undefined} erro={vencimento && emissao && vencimento < emissao ? 'O primeiro vencimento não pode ser antes da emissão.' : null} value={vencimento} onChange={(e) => setVencimento(e.target.value)} /></div>
      <ol className={css.parcelas}>{parcelas.map((item) => <li key={item.numero}>Parcela {item.numero}: {moeda(item.valor)} · {diaFinanceiro(item.dataVencimento).split('-').reverse().join('/')}</li>)}</ol>
      <label className={css.escolha}><input type="checkbox" checked={emitir} aria-describedby="conta-emitir-dica" onChange={(e) => { setEmitir(e.target.checked); if (!e.target.checked) setJaFeito(false) }} /> {palavras.emitir}</label>
      <p id="conta-emitir-dica" className={css.aviso}>{palavras.emitirDica}</p>
      {parcelaUnica && emitir && <label className={css.escolha}><input type="checkbox" checked={jaFeito} onChange={(e) => setJaFeito(e.target.checked)} /> {palavras.jaFeito}</label>}
      {registrarJunto && <div className={css.grade}><CampoSelecao rotulo={palavras.forma} obrigatorio required value={metodo} onChange={(e) => setMetodo(e.target.value)} opcoes={opcoesDaForma} /><CampoTexto rotulo={palavras.data} tipo="date" obrigatorio required max={diaFinanceiro()} value={dataFeito} onChange={(e) => setDataFeito(e.target.value)} /></div>}
    </>}
    <CampoArea rotulo="Observações" rows={3} value={observacoes} onChange={(e) => setObservacoes(e.target.value)} />
    </fieldset>
  </FormularioFinanceiro>
}

export function ModalPagamentoFinanceiro({ lado, conta, parcela, aoFechar, aoGravar }) {
  const [centavos, setCentavos] = useState(Math.round(parcela.saldo * 100))
  const [metodo, setMetodo] = useState('')
  const [data, setData] = useState(diaFinanceiro())
  const [observacao, setObservacao] = useState('')
  const [referencia] = useState(() => crypto.randomUUID())
  const operacao = useOperacaoFinanceira(aoGravar)
  const palavras = palavrasDoLado(lado)
  const valido = centavos > 0 && centavos <= Math.round(parcela.saldo * 100) && data && metodo && !moedaAltaDemais(centavos)
  const salvar = async () => {
    if (await operacao.executar(() => registrarParcelaFinanceira(lado, conta.id, parcela.id, { valor: centavos / 100, metodo, dataPagamento: instanteFinanceiro(data), observacao, gatewayProvedor: 'Manual', gatewayTransactionId: referencia }))) aoFechar()
  }
  return <FormularioFinanceiro oQue={`O ${palavras.registro} não foi registrado.`} comChave titulo={lado === 'pagar' ? 'Registrar pagamento' : 'Registrar recebimento'} aoFechar={aoFechar} operacao={operacao} aoEnviar={salvar} salvar={centavos > 0 ? `${palavras.verbo} ${moeda(centavos / 100)}` : palavras.verbo} valido={valido} motivo={oQueFalta([!(centavos > 0) && 'valor', !metodo && palavras.forma.toLowerCase(), !data && palavras.data.toLowerCase()])}>
    <p>{conta.descricao} · Parcela {parcela.numero} · Falta {moeda(parcela.saldo)}</p>
    <p className={css.aviso}>Registre o valor já {lado === 'pagar' ? 'pago' : 'recebido'}. A confirmação também gera o movimento correspondente no Caixa.</p>
    <DinheiroFinanceiro rotulo="Valor" obrigatorio centavos={centavos} aoMudar={setCentavos} />
    {centavos > Math.round(parcela.saldo * 100) && <ErroFinanceiro erro="O valor ultrapassa o saldo da parcela." />}
    <div className={css.grade}><CampoSelecao rotulo={palavras.forma} obrigatorio required value={metodo} onChange={(e) => setMetodo(e.target.value)} opcoes={opcoesDaForma} /><CampoTexto rotulo={palavras.data} tipo="date" obrigatorio required max={diaFinanceiro()} value={data} onChange={(e) => setData(e.target.value)} /></div>
    <CampoArea rotulo="Observação" rows={2} value={observacao} onChange={(e) => setObservacao(e.target.value)} />
  </FormularioFinanceiro>
}

export function ModalConfirmacaoFinanceira({ oQue, onde, titulo, descricao, exigirMotivo = false, acao, aoFechar, aoGravar, salvar = 'Confirmar', fechar = 'Cancelar', variante = 'primario' }) {
  const [motivo, setMotivo] = useState('')
  const operacao = useOperacaoFinanceira(aoGravar)
  return <FormularioFinanceiro oQue={oQue} onde={onde} fica={exigirMotivo ? CONTINUA_AQUI : ''} titulo={titulo} aoFechar={aoFechar} operacao={operacao} valido={!exigirMotivo || motivo.trim().length >= 3} motivo="Escreva o motivo (3 letras ou mais)." salvar={salvar} fechar={fechar} varianteSalvar={variante} aoEnviar={async () => { if (await operacao.executar(() => acao(motivo.trim()))) aoFechar() }}>
    <p>{descricao}</p>{exigirMotivo && <CampoArea rotulo="Motivo" obrigatorio required minLength={3} rows={3} value={motivo} onChange={(e) => setMotivo(e.target.value)} />}
  </FormularioFinanceiro>
}

export function ModalCadastroFinanceiro({ tipo, item, aoFechar, aoGravar }) {
  const categoria = tipo === 'categorias'
  const [nome, setNome] = useState(item?.nome ?? '')
  const [codigo, setCodigo] = useState(item?.codigo ?? '')
  const [tipoCategoria, setTipoCategoria] = useState(item?.tipo ?? 'Despesa')
  const [descricao, setDescricao] = useState(item?.descricao ?? '')
  const operacao = useOperacaoFinanceira(aoGravar)
  return <FormularioFinanceiro oQue={categoria ? 'A categoria não foi salva.' : 'O centro de custo não foi salvo.'} comChave={Boolean(item)} onde="na lista" titulo={`${item ? 'Editar' : 'Novo cadastro de'} ${categoria ? 'categoria financeira' : 'centro de custo'}`} aoFechar={aoFechar} operacao={operacao} valido={nome.trim() && (categoria || codigo.trim())} motivo={oQueFalta([!nome.trim() && 'nome', !categoria && !codigo.trim() && 'código'])} aoEnviar={async () => {
    const corpo = categoria ? { nome: nome.trim(), ...(item ? { cor: item.cor, icone: item.icone } : { tipo: tipoCategoria }) } : { nome: nome.trim(), descricao, ...(item ? {} : { codigo: codigo.trim() }) }
    if (await operacao.executar(() => salvarCadastroFinanceiro(tipo === 'centros' ? 'centros-custo' : tipo, corpo, item?.id))) aoFechar()
  }}>
    <CampoTexto rotulo="Nome" obrigatorio required dica={categoria ? undefined : 'Ex.: Cozinha, Entregas'} value={nome} onChange={(e) => setNome(e.target.value)} />
    {categoria ? <CampoSelecao rotulo="Tipo" disabled={Boolean(item)} value={tipoCategoria} onChange={(e) => setTipoCategoria(e.target.value)} opcoes={['Despesa', 'Receita', 'Ambas'].map((valor) => ({ valor, rotulo: nomeDoTipoDeCategoria(valor) }))} /> : <><CampoTexto rotulo="Código" obrigatorio required disabled={Boolean(item)} value={codigo} onChange={(e) => setCodigo(e.target.value)} /><CampoArea rotulo="Descrição" rows={3} value={descricao} onChange={(e) => setDescricao(e.target.value)} /></>}
  </FormularioFinanceiro>
}

export function ModalParcelaFinanceira({ lado, conta, aoFechar, aoGravar }) {
  const [centavos, setCentavos] = useState(0)
  const [vencimento, setVencimento] = useState(diaFinanceiro())
  const operacao = useOperacaoFinanceira(aoGravar)
  const numero = Math.max(0, ...conta.parcelas.map((item) => item.numero)) + 1
  return <FormularioFinanceiro oQue="A parcela não foi salva." comChave motivo={oQueFalta([!(centavos > 0) && 'valor', !vencimento && 'vencimento']) ?? 'Valor alto demais.'} titulo="Adicionar parcela" aoFechar={aoFechar} operacao={operacao} valido={centavos > 0 && vencimento && !moedaAltaDemais(centavos)} aoEnviar={async () => {
    const parcela = { numero, valor: centavos / 100, dataVencimento: instanteFinanceiro(vencimento) }
    const chave = envioDaParcela.para({ lado, contaId: conta.id, ...parcela })
    if (await operacao.executar(() => adicionarParcelaFinanceira(lado, conta.id, parcela, chave))) { envioDaParcela.confirmar(chave); aoFechar() }
  }}><DinheiroFinanceiro rotulo="Valor da parcela" obrigatorio centavos={centavos} aoMudar={setCentavos} /><CampoTexto rotulo="Vencimento" tipo="date" obrigatorio required value={vencimento} onChange={(e) => setVencimento(e.target.value)} /></FormularioFinanceiro>
}
