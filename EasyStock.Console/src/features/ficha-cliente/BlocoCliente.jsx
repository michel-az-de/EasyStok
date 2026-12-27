import { useEffect, useId, useLayoutEffect, useMemo, useRef, useState } from 'react'
import { createPortal } from 'react-dom'
import { useAcessoModulos } from '../../aplicacao/acessoModulos'
import { Avatar } from '../../componentes/Avatar'
import { Bloco } from '../../componentes/Bloco'
import { Botao } from '../../componentes/Botao'
import { CampoMascarado } from '../../componentes/CampoMascarado'
import { CampoTexto } from '../../componentes/Campo'
import { Icone } from '../../componentes/Icone'
import { MenuDeAcoes } from '../../componentes/MenuDeAcoes'
import { useAcoes, useAtendimento, useCatalogo } from '../../aplicacao/contextos'
import { useAcaoDisponivel } from '../../aplicacao/useAcaoDisponivel'
import { useRascunhoDoAjuste } from '../../aplicacao/rascunhosDosAjustes'
import { identidadeDaEdicao, mesmaIdentidadeDaEdicao } from '../../dominio/identidadeDaEdicao'
import {
  bloqueioDe, conversasDoCadastro, ehLead, estaBloqueada, resumoDoBloqueio,
} from '../../dominio/conversa'
import { apresentacaoDoNome } from '../../dominio/nomeDoContato'
import { canalDaConversa, fotoDoCliente } from '../../dominio/canal'
import {
  listaEmPortugues, mascaraCep, moeda,
} from '../../dominio/formato'
import { telefoneNaTela } from '../../dominio/cadastros'
import {
  avisoDaBuscaDoCep, enderecoDoCep, enderecoEscritoAMao, enderecoParaSalvar, erroDosNumeros, escreverNumero, numeroAConferir, ofertaDoCep, preencherPeloCep, usarEnderecoDoCep,
  valoresIniciaisDoCadastro,
} from '../../dominio/cadastroDoLead'
import { ehCep } from '../../dominio/buscaDeEndereco'
import { contextoCadastro } from '../../aplicacao/cadastros'
import { useSugestoesDeEndereco } from '../../aplicacao/useSugestoesDeEndereco'
import { hashDoCadastroDoCliente } from '../../dominio/fichaCliente'
import { indiceDoPasso } from '../../dominio/esteira'
import { numeroCurto, pedidoEncerrado } from '../../dominio/pedido'
import { SITUACOES, situacaoDoCep } from '../../dominio/areaEntrega'
import {
  chegouQuando, dicaDoCep, mesmoDomicilio, motivoParaNaoBloquear, nomeConhecidoDoLead, recusaDoEndereco, resumoDoContato, resumoFinanceiro,
} from '../../dominio/cliente'
import { historicoElegivelParaFidelidade, saldoDePontos } from '../../dominio/fidelidade'
import { notasRecentes } from '../../dominio/notas'
import { LIMITE_DO_NOME, erroDoNome, erroDoTelefone, validarCadastro } from '../../dominio/validacaoDoCadastro'
import { mostraHistorico, resumoDasTags } from '../../dominio/ficha'
import { CampoEmLinha } from './CampoEmLinha'
import { TagsDoCliente } from './TagsDoCliente'
import { ModalHistorico } from './ModalHistorico'
import { ModalBloqueio, ModalDesbloqueio } from './ModalBloqueio'
import { ModalFidelidade } from './ModalFidelidade'
import { AvisosDoCliente } from './AvisosDoCliente'
import { ContatoInformado } from './ContatoInformado'
import { ConferirDestinoDaEdicao } from './ConferirDestinoDaEdicao'
import css from './cliente.module.css'
import { ROTULOS } from '../../dominio/rotulos'

const dataCurta = (iso) =>
  new Date(iso + (iso.length === 10 ? 'T12:00:00' : '')).toLocaleDateString('pt-BR', { day: '2-digit', month: 'short' })

const NADA_RECOLHIDO = { contato: false, tags: false, historico: false }

function SecaoCliente({ integrado, titulo, chave, children, ...resto }) {
  if (!integrado) return <Bloco titulo={titulo} chave={chave} {...resto}>{children}</Bloco>
  return <section data-secao-cliente={chave}>{chave !== 'cliente' && <h3>{titulo}</h3>}{children}</section>
}

export function BlocoCliente({ conversa, recolhidas = NADA_RECOLHIDO, integrado = false, resumoIa, fotoCadastro, aoEscolherFoto, aoRemoverFoto, alterandoFoto = false, aoMudarSujo, rodapeDoCadastro, forcarCadastro = false, aoCadastrado }) {
  const { cliente } = conversa
  const chaveCadastro = `cadastro-conversa:${conversa.id}`
  const { conversas, historico, agora, fidelidade, fonteApi } = useAtendimento()
  // #1474 (R2): no modo API, mudar a entrega do pedido e os pontos não têm endpoint e somem.
  const disponivel = useAcaoDisponivel()
  const { canais, motivosBloqueio, prefixosCepAtendidos } = useCatalogo()
  const {
    bloquearCliente, desbloquearCliente, selecionar,
    salvarCadastroRapido, editarDadoCliente, mudarEnderecoDoPedido, resgatarRecompensa,
  } = useAcoes()

  const [modal, setModal] = useState(null)
  const [avisoEndereco, setAvisoEndereco] = useState(null)
  const [baseForm, setBaseForm] = useState(() => valoresIniciaisDoCadastro(conversa))
  const [identidadeInicial, definirIdentidadeInicial] = useState(() => identidadeDaEdicao(conversa))
  const [rascunhoRapido, guardarRapido] = useRascunhoDoAjuste(`${chaveCadastro}:rapido`)
  const [edicaoTelefone] = useRascunhoDoAjuste(`${chaveCadastro}:telefone`)
  const [edicaoEndereco] = useRascunhoDoAjuste(`${chaveCadastro}:endereco`)
  const [edicaoNome] = useRascunhoDoAjuste(`${chaveCadastro}:nome`)
  const form = rascunhoRapido?.form ?? baseForm
  const identidadeForm = rascunhoRapido ? rascunhoRapido.identidade : identidadeInicial
  const setForm = mudar => guardarRapido({ form: typeof mudar === 'function' ? mudar(form) : mudar, identidade: identidadeForm })
  // #1586: espera e erro do "Salvar cadastro", presos à conversa que iniciou (a Ficha troca de
  // conversa sem remontar este bloco). A ref trava o segundo toque.
  const [cadastro, setCadastro] = useState({ id: null, salvando: false, erro: null, dono: null })
  const cadastrando = useRef(false)
  // #2258 (auditoria T12 a T14, T17, T18): campos que já saíram do foco ou foram conferidos ao salvar
  // (só eles mostram erro), a base dos ids para focar o primeiro erro e o aviso de texto digitado.
  const [tocados, setTocados] = useState({})
  const idDoCadastro = useId()
  const nomeRef = useRef(null)

  // Troca de conversa: recarrega o rascunho do cadastro rápido e limpa avisos
  // que eram da conversa anterior. Só depende do id: editar o formulário não
  // pode disparar este reset a cada tecla.
  const formCarregado = useRef(form)
  useEffect(() => {
    const inicial = valoresIniciaisDoCadastro(conversa)
    formCarregado.current = inicial
    setBaseForm(inicial)
    definirIdentidadeInicial(identidadeDaEdicao(conversa))
    setAvisoEndereco(null)
    setTocados({})
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [conversa.id])

  const bloqueada = estaBloqueada(conversa)
  const bloqueio = bloqueioDe(conversa)
  // Rodada 5 (seção 2, passo zero): conversasDoCadastro passou a comparar
  // cadastroId, não nome (RN-14 sobrevive a renomear o cliente).
  const doCadastro = conversasDoCadastro(conversas, conversa.cadastroId).length
  const nomesDeCanal = listaEmPortugues(canais.map((c) => c.nome))
  const canal = canalDaConversa(canais, conversa)
  const lead = ehLead(conversa)
  // P2 (banca3/e1-e3, achado 2; decisão 34): com o endereço capturado
  // pendente, o banner "Endereço capturado" já é o caminho para cadastrar.
  // Mostrar TAMBÉM o formulário completo aqui virava dois blocos cadastrando
  // ao mesmo tempo, sem um saber do outro. Com o banner ativo, esta seção cai
  // para os campos comuns (linha 214 adiante), editáveis um a um.
  // #1430: o visitante do chat do site já informou nome e contato; a confirmação toma o lugar do formulário.
  const informado = lead ? conversa.contatoInformado : null
  // #3207: "Cadastrar cliente" abre o formulário mesmo com contato informado: um caminho só.
  const cadastroForcado = forcarCadastro && lead
  const precisaCadastro = Boolean(rascunhoRapido) || cadastroForcado || (!edicaoTelefone && !edicaoEndereco && lead && (!cliente.telefone || !cliente.endereco) && !cliente.enderecoCapturado
    && !informado)
  const mostraEndereco = !cliente.endereco || Boolean(rascunhoRapido) || cadastroForcado
  // #4071: o CEP completo consulta sozinho, só com servidor, empresa e o campo na tela.
  const contextoDoCep = contextoCadastro()
  const buscaDoCep = useSugestoesDeEndereco(
    fonteApi && contextoDoCep.empresaId && precisaCadastro && mostraEndereco && ehCep(form.cep) ? form.cep : '', contextoDoCep,
  )
  const achadoDoCep = enderecoDoCep(buscaDoCep.itens[0])
  useEffect(() => {
    const novo = preencherPeloCep(form, achadoDoCep)
    if (novo !== form) setForm(novo)
    // Só quando chega um achado ou o CEP muda: apagar o campo depois não o preenche de novo.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [achadoDoCep, form.cep, conversa.id])
  const oferta = ofertaDoCep(form, achadoDoCep)
  const avisoDoCep = avisoDaBuscaDoCep({ ...buscaDoCep, achado: achadoDoCep })
  const escritoAMao = enderecoEscritoAMao(form)
  const preenchidoPeloCep = Boolean(form.enderecoSemCep.trim()) && !escritoAMao
  const conferirNumero = numeroAConferir(form)
  const dicaDaRua = (conferirNumero && (escritoAMao ? 'Confira o número' : 'Rua trocada pelo CEP. Confira o número')) || (preenchidoPeloCep && 'Pelo CEP')
    || (cliente.enderecoCapturado ? 'Lido da conversa' : undefined)
  const falaDaRua = (conferirNumero && (escritoAMao ? 'Confira o número' : `Rua trocada pelo CEP: ${form.peloCep}. Confira o número`))
    || (preenchidoPeloCep && !form.numero?.trim() && `Endereço preenchido pelo CEP: ${form.peloCep}. Falta o número`) || ''
  const domicilio = mesmoDomicilio(conversa, conversas)
  const financeiro = resumoFinanceiro(historico)

  // Frente Fidelidade e cupons (rodada 13, issue #45, registro 107): saldo
  // DERIVADO do histórico pago (ver dominio/fidelidade.js), nunca um contador
  // à parte. Lead ainda não comprou, então não tem saldo (mesmo corte de
  // `financeiro`/`numerosCliente` abaixo).
  const pedidosElegiveis = historicoElegivelParaFidelidade(historico, conversa.pedido)
  const resgatesDoCadastro = fidelidade.resgatesPorCadastro[conversa.cadastroId] ?? []
  const saldoPontos = saldoDePontos(pedidosElegiveis, resgatesDoCadastro, fidelidade.config)

  // Achado 5 (banca capricho R10): com "Endereço capturado" pendente lá em
  // cima, esta linha mostrava "Adicionar endereço" como se nada tivesse
  // chegado, as duas verdades sem nenhuma ligação visual. Mesmo cálculo do
  // banner (linha 78 abaixo).
  const enderecoPendente = Boolean(cliente.enderecoCapturado) && !cliente.endereco
  const situacaoCep = form.cep ? situacaoDoCep(form.cep, prefixosCepAtendidos) : SITUACOES.SEM_CEP
  const cepForaDaArea = situacaoCep === SITUACOES.FORA || situacaoCep === SITUACOES.LIMITE
  // #2258 (T12, T14): as regras são do domínio; o botão nunca fica mudo, o erro aparece no próprio campo.
  // #4071: no formulário curto o nome é um campo como os outros. "visitante-59" não é nome.
  const nomeDigitado = form.nome ?? ''
  // #4112: o que está no lápis vale ao salvar, mesmo sem o campo ter gravado; só com o destino conferido, como em CampoEmLinha.
  const nomeNoLapis = edicaoNome && (!fonteApi || mesmaIdentidadeDaEdicao(edicaoNome.identidade, conversa)) ? edicaoNome.valor.trim() : null
  const nomeQueNaoGrava = nomeNoLapis !== null && Boolean(erroDoNome(nomeNoLapis))
  const nomeDoCadastro = cadastroForcado ? nomeDigitado.trim() : nomeNoLapis ?? conversa.nome
  const camposDoCadastro = ['nome', ...(cliente.telefone && !cadastroForcado ? [] : ['telefone']), ...(mostraEndereco ? ['cep', 'numero'] : [])]
  const { erros: errosConferidos, primeiro: primeiroComErro } = validarCadastro({ campos: camposDoCadastro, nome: nomeDoCadastro, telefone: form.telefone, cep: form.cep, numero: erroDosNumeros(form),
    // #4112: só o modo API recusa endereço sem CEP; a falta se cobra no campo CEP, com o endereço na janela.
    endereco: fonteApi && mostraEndereco ? enderecoParaSalvar(form) : '' })
  const errosDoCadastro = Object.fromEntries(Object.entries(errosConferidos).filter(([campo]) => tocados[campo]))
  // Um só mecanismo de "texto digitado e não salvo" (#2185 F16, #2258 T17): o formulário e os campos em linha
  // (nome, telefone, endereço) avisam a janela, que pergunta antes de fechar por Esc, X, fundo ou Fechar do rodapé
  // (Modal.confirmarDescarte). Compara com o que foi carregado: dado que chega da sincronização sem ninguém digitar
  // não é digitação a perder. Efeito de layout: a janela precisa saber antes do próximo evento, senão um Esc logo
  // depois da tecla (aparelho lento) ainda fechava e levava a digitação.
  const [emLinhaSujos, setEmLinhaSujos] = useState({})
  const sujoEmLinha = useMemo(() => Object.fromEntries(['nome', 'telefone', 'endereco'].map((campo) => [campo,
    (sujo) => setEmLinhaSujos((antes) => (Boolean(antes[campo]) === sujo ? antes : { ...antes, [campo]: sujo }))])), [])
  const cadastroSujo = (precisaCadastro && ['nome', 'telefone', 'enderecoSemCep', 'cep', 'numero', 'complemento']
    .some((campo) => (form[campo] ?? '') !== (formCarregado.current[campo] ?? '')))
    || Object.values(emLinhaSujos).some(Boolean)
  useLayoutEffect(() => { aoMudarSujo?.(cadastroSujo) }, [aoMudarSujo, cadastroSujo])
  useLayoutEffect(() => () => aoMudarSujo?.(false), [aoMudarSujo])
  const salvandoCadastro = cadastro.salvando && cadastro.id === conversa.id
  const erroCadastro = cadastro.id === conversa.id ? cadastro.erro : null
  const donoDoTelefone = cadastro.id === conversa.id && cadastro.dono?.telefone === form.telefone ? cadastro.dono : null
  // #3207: no celular o rodapé fica fixo e o erro nasce no corpo rolável; leva o aviso à vista.
  const erroRef = useRef(null)
  useEffect(() => { if (erroCadastro) erroRef.current?.scrollIntoView?.({ block: 'nearest' }) }, [erroCadastro])
  // O botão do vínculo nasce abaixo do erro; sem isto o rodapé fixo o cobre a 390 px.
  const vinculoRef = useRef(null)
  const temVinculoAOferecer = Boolean(donoDoTelefone)
  useEffect(() => { if (temVinculoAOferecer) vinculoRef.current?.scrollIntoView?.({ block: 'nearest' }) }, [temVinculoAOferecer])
  // #1586: lead sem cadastro no modo API não tem o que bloquear; o item nasce desabilitado.
  const motivoSemBloqueio = bloqueada ? null : motivoParaNaoBloquear(conversa, { fonteApi })
  const { acoes: capacidades } = useAcessoModulos()
  const podeBloquear = !fonteApi || capacidades?.controlarLoja === true

  // Na demonstração a ação é síncrona e não devolve nada: o `await` segue como sucesso.
  async function aoSalvarCadastro(opcoes = {}) {
    if (cadastrando.current) return
    cadastrando.current = true
    const id = conversa.id
    const endereco = [enderecoParaSalvar(form), form.cep ? mascaraCep(form.cep) : '']
      .filter(Boolean).join(', ') || null
    setCadastro({ id, salvando: true, erro: null, dono: null })
    let erro = null
    let dono = null
    try {
      // #3207: no cadastro forçado o cartão "Informado pelo visitante" some; o e-mail que ele informou segue junto.
      const email = cadastroForcado ? informado?.email : null
      const resultado = await salvarCadastroRapido(id, { nome: nomeDoCadastro, telefone: form.telefone, endereco, ...(email ? { email } : {}), ...opcoes }, agora, identidadeForm)
      erro = resultado?.erro ?? null
      // #1430: telefone que já é de um cadastro; no cadastro forçado o cartão do visitante some, então a pergunta vem aqui.
      if (resultado?.jaCadastrado) dono = { nome: resultado.jaCadastrado.nome, telefone: form.telefone }
      if (!erro) { guardarRapido(null); aoCadastrado?.() }
    } catch (falha) {
      erro = falha.message || 'Não foi possível salvar o cadastro. Tente de novo.'
    } finally {
      cadastrando.current = false
    }
    setCadastro({ id, salvando: false, erro, dono })
  }

  const validarNome = (v) => erroDoNome(v)
  const validarTelefone = (v) => erroDoTelefone(v)
  const idDoCampo = (campo) => idDoCadastro + '-' + campo
  const marcarTocado = (campo) => setTocados((t) => ({ ...t, [campo]: true }))
  // O nome edita em linha: o primeiro botão abre a edição ou confirma a aberta, e os dois devolvem o foco ao campo.
  const levarAoNome = () => nomeRef.current?.querySelector('button')?.click()

  // #4071: com a busca do CEP no ar e sem endereço escrito, o cadastro sairia sem a rua; o campo do CEP diz "Buscando o endereço".
  const esperaParaSalvar = cadastro.salvando || (buscaDoCep.carregando && !escritoAMao)
  // Clicar em "Salvar cadastro" confere tudo de uma vez e leva o foco ao primeiro campo com erro.
  function aoPedirSalvar() {
    if (esperaParaSalvar) return
    setTocados({ nome: true, telefone: true, cep: true, numero: true })
    if (!primeiroComErro) { aoSalvarCadastro(); return }
    if (primeiroComErro === 'nome' && !cadastroForcado) levarAoNome()
    else document.getElementById(idDoCampo(primeiroComErro))?.focus()
  }
  // Sem tirar o foco do campo ao apertar: a frase de erro que chega na saída empurra o botão e o clique se perde. O nome
  // no lápis é a exceção: ele só grava quando perde o foco (o que não passa na regra não grava, então o foco fica).
  const segurarFoco = (e) => { if (nomeQueNaoGrava || !nomeRef.current?.contains(document.activeElement)) e.preventDefault() }
  const botaoSalvarCadastro = (
    <Botao largo={!rodapeDoCadastro} className={css.acaoSalvar} variante="primario" icone="check" disabled={esperaParaSalvar} onClick={aoPedirSalvar} onMouseDown={segurarFoco}>
      {salvandoCadastro ? 'Salvando…' : 'Salvar cadastro'}
    </Botao>
  )

  function avisarDoEnderecoNoPedido() {
    // Modo API: rascunho de comanda leva o endereço do cadastro quando vira pedido, então não
    // há o que perguntar; pedido já criado segue com o endereço antigo (sem endpoint para trocar).
    if (fonteApi && !conversa.pedido?.pedidoId) return
    if (conversa.pedido && !pedidoEncerrado(conversa.pedido)) {
      const antesDeEntrega = indiceDoPasso(conversa.pedido.estado) < indiceDoPasso('entrega')
      setAvisoEndereco(antesDeEntrega && disponivel('mudarEnderecoDoPedido') ? 'perguntar' : 'aviso')
    }
  }

  // #1586: devolve a ida ao EasyStok para o campo esperar; o aviso sobre o pedido só vale
  // depois de o cadastro mudar de verdade.
  function aoSalvarEndereco(valor, identidade) {
    const ida = editarDadoCliente(conversa.id, 'endereco', valor, agora, identidade)
    if (!ida?.then) { avisarDoEnderecoNoPedido(); return ida }
    return ida.then((resultado) => {
      if (!resultado?.erro) avisarDoEnderecoNoPedido()
      return resultado
    })
  }

  const campoRua = (
    <CampoTexto
      rotulo="Endereço"
      value={form.enderecoSemCep}
      onChange={(e) => {
        setForm((f) => ({ ...f, enderecoSemCep: e.target.value }))
        // A pergunta sobre o número e a falta do CEP esperam a pessoa terminar o endereço.
        setTocados((t) => ({ ...t, numero: false, cep: form.cep ? t.cep : false }))
      }}
      placeholder={form.peloCep ? 'Rua e bairro' : 'Rua, número, complemento e bairro'}
      dica={dicaDaRua}
      onBlur={() => marcarTocado('numero')}
    />
  )
  const campoCep = (<>
    <CampoMascarado
      tipo="cep" rotulo="CEP"
      valor={form.cep}
      aoMudarDigitos={(d) => setForm((f) => ({ ...f, cep: mascaraCep(d) }))}
      id={idDoCampo('cep')}
      placeholder="00000-000"
      erro={errosDoCadastro.cep}
      onBlur={() => marcarTocado('cep')}
      dica={dicaDoCep(cepForaDaArea, { fonteApi }) ?? avisoDoCep}
    />
    {oferta && (
      <div className={css.ofertaDoCep}>
        <span>{oferta}</span>
        <Botao variante="texto" onClick={() => setForm(usarEnderecoDoCep(form, oferta))}>Usar este endereço</Botao>
      </div>
    )}
    <p className="sr" role="status">
      {[avisoDoCep ?? (oferta && `Endereço do CEP: ${oferta}`), falaDaRua].filter(Boolean).join('. ')}
    </p>
  </>)
  // #4071: com a rua do CEP, número e complemento têm campo próprio; escrito à mão, o endereço é um campo só.
  const campoNumero = form.peloCep && (
    <div className={css.numeroEComplemento}>
      <CampoTexto
        rotulo="Número" id={idDoCampo('numero')} value={form.numero ?? ''}
        onChange={(e) => setForm((f) => escreverNumero(f, e.target.value))}
        onBlur={() => marcarTocado('numero')} erro={errosDoCadastro.numero}
      />
      <CampoTexto rotulo="Complemento" value={form.complemento ?? ''} placeholder="Apto, bloco ou casa" onChange={(e) => setForm((f) => ({ ...f, complemento: e.target.value }))} />
    </div>
  )
  const formulario = (
      <div className={css.cadastroRapido} data-campo-ficha="cadastro">
        {fonteApi && <ConferirDestinoDaEdicao identidade={identidadeForm} conversa={conversa} aoConferir={identidade => guardarRapido({ form, identidade })} />}
        {cadastroForcado && (
          <CampoTexto
            rotulo="Nome" id={idDoCampo('nome')} value={nomeDigitado} limite={LIMITE_DO_NOME} data-foco-inicial
            onChange={(e) => setForm((f) => ({ ...f, nome: e.target.value }))}
            onBlur={() => marcarTocado('nome')} erro={errosDoCadastro.nome}
          />
        )}
        {(!cliente.telefone || rascunhoRapido || cadastroForcado) && (
          <CampoMascarado
            tipo="telefone" rotulo={ROTULOS.CELULAR}
            valor={form.telefone}
            aoMudarDigitos={(d, texto) => setForm((f) => ({ ...f, telefone: telefoneNaTela(texto ?? d) }))}
            id={idDoCampo('telefone')}
            placeholder="(00) 00000-0000"
            erro={errosDoCadastro.telefone}
            onBlur={() => marcarTocado('telefone')}
          />
        )}
        {mostraEndereco && (
          <div data-campo-ficha="endereco" className={css.contents}>
            {cadastroForcado ? <>{campoCep}{campoRua}</> : <>{campoRua}{campoCep}</>}
            {campoNumero}
          </div>
        )}
        {erroCadastro && <p ref={erroRef} className={css.erroEmLinha} role="alert">{erroCadastro}</p>}
        {donoDoTelefone && (
          <div ref={vinculoRef}>
            <Botao largo disabled={esperaParaSalvar} onClick={() => (primeiroComErro ? aoPedirSalvar() : aoSalvarCadastro({ confirmarVinculoExistente: true }))} onMouseDown={segurarFoco}>
              {salvandoCadastro ? 'Ligando…' : donoDoTelefone.nome ? `Ligar ao cadastro de ${donoDoTelefone.nome}` : 'Ligar ao cadastro'}
            </Botao>
          </div>
        )}
        {rodapeDoCadastro ? createPortal(botaoSalvarCadastro, rodapeDoCadastro) : botaoSalvarCadastro}
      </div>
  )
  if (cadastroForcado) return formulario

  // #1442: quatro seções que recolhem e lembram (Bloco com `chave`), para a
  // rolagem da ficha não ficar extensa. Recolhida, cada uma deixa um resumo.
  const resumoTags = resumoDasTags(cliente.tags.length)
  const resgataPontos = !lead && disponivel('resgatarRecompensa')
  const resumoHistorico = cliente.pedidos === 1 ? '1 pedido' : `${cliente.pedidos} pedidos`

  return (
    <>
      <SecaoCliente integrado={integrado} titulo="Cliente" chave="cliente" resumo={apresentacaoDoNome(conversa.nome, { comanda: conversa.numeroComanda }).rotulo}>
        <div className={css.identidade}>
          <Avatar nome={conversa.nome} foto={fotoCadastro ?? fotoDoCliente(canal, cliente)} tamanho="enorme" />
          <div className={css.identidadeTextos}>
            <div ref={nomeRef}>
              <CampoEmLinha key={chaveCadastro} chaveRascunho={`${chaveCadastro}:nome`} conversa={fonteApi ? conversa : undefined} rotulo="Nome do cliente" aoMudarSujo={sujoEmLinha.nome} valor={conversa.nome} validar={validarNome} dica="Nome e sobrenome" limite={LIMITE_DO_NOME}
                aoSalvar={(v, identidade) => editarDadoCliente(conversa.id, 'nome', v.trim(), agora, identidade)} />
             
              {errosDoCadastro.nome && !edicaoNome?.erro && <p className={css.erroEmLinha} role="alert">{errosDoCadastro.nome}</p>}
            </div>
            {lead ? (
              <span className={css.situacao}>Contato · {chegouQuando(conversa, agora)}</span>
            ) : cliente.desde && (
              // #1474: o cadastro da API não traz a data; sem ela, a linha não aparece vazia.
              <span className={css.situacao}>Cliente desde {cliente.desde}</span>
            )}
          </div>
          <MenuDeAcoes
            rotulo="Mais opções do cliente"
            itens={[
              aoEscolherFoto && { chave: 'foto', rotulo: cliente.fotoUrl ? 'Trocar foto' : 'Adicionar foto', icone: 'camera', desabilitado: alterandoFoto, aoEscolher: aoEscolherFoto },
              aoRemoverFoto && { chave: 'sem-foto', rotulo: 'Remover foto', icone: 'lixeira', desabilitado: alterandoFoto, aoEscolher: aoRemoverFoto },
              // #2185: bloquear é da gerência (o servidor devolve 403 à atendente).
              podeBloquear && {
                chave: 'bloqueio', rotulo: bloqueada ? 'Desbloquear cliente' : 'Bloquear cliente', icone: 'bloqueio', abreJanela: true,
                desabilitado: Boolean(motivoSemBloqueio), motivo: motivoSemBloqueio,
                aoEscolher: () => setModal(bloqueada ? 'desbloquear' : 'bloquear'),
              },
            ]}
          />
        </div>

        {/* #2780: cadastro desativado não some da conversa; a Ficha diz e leva ao cadastro para reativar. */}
        {conversa.cliente?.inativo && conversa.clienteId && (
          <p className={css.avisoInativo} role="status" data-aviso-inativo>
            <Icone nome="alerta" tamanho={16} />
            <span><strong>Cadastro desativado.</strong> Não aparece nas listas de clientes ativos. <a href={hashDoCadastroDoCliente(conversa.clienteId)}>Abrir o cadastro para reativar</a></span>
          </p>
        )}
        {/* Sinal forte de bloqueio: ícone, palavra e motivo. A cor sozinha não
            informa nada, então o texto diz tudo o que o vermelho sugeriria. */}
        {bloqueada && (
          <div className={css.avisoBloqueio}>
            <p className={css.tituloBloqueio}>
              <Icone nome="bloqueio" />
              <strong>Cadastro bloqueado</strong>
              <span className={css.alcanceBloqueio}>vale em todos os canais</span>
            </p>
            <p className={css.motivoBloqueio}>{bloqueio.motivo}</p>
            <p className={css.rodapeBloco}>{resumoDoBloqueio(bloqueio)}</p>
          </div>
        )}
      </SecaoCliente>

      {resumoIa && <section data-resumo-cliente aria-label="Resumo da ficha">

        <div><h3>Apontamentos</h3><p>{resumoIa}</p></div>
      </section>}

      {/* #1643 (item 6): o contato informado pelo visitante pede confirmação; a seção nasce aberta com
          ele e, recolhida, o resumo diz que ele está ali. */}
      <SecaoCliente integrado={integrado} titulo="Contato e endereço" chave="contato" recolhidoDePadrao={recolhidas.contato && !avisoEndereco && !informado}
        resumo={resumoDoContato(cliente, informado)}>
        {informado && !cadastroForcado && (
          <div data-campo-ficha="cadastro" className={css.contents}>
          <ContatoInformado
            key={conversa.id}
            conversa={fonteApi ? conversa : undefined}
            contato={informado}
            aoApertar={nomeQueNaoGrava ? (e) => e.preventDefault() : undefined}
            aoConfirmar={(opcoes, identidade) => (nomeQueNaoGrava ? levarAoNome() : salvarCadastroRapido(conversa.id, {
              nome: nomeNoLapis ?? nomeConhecidoDoLead(conversa) ?? conversa.nome, telefone: informado.telefone, email: informado.email, endereco: null, ...opcoes,
            }, agora, identidade))}
          />
          </div>
        )}

        {precisaCadastro ? (
          formulario
        ) : (
          <div className={css.dadosCliente} data-dados-cliente>
            <div data-campo-ficha="telefone cadastro" className={css.linhaDado}>
              <span className={`${css.azulejo} ${css.azVerde}`} aria-hidden="true"><Icone nome="phone" tamanho={16} /></span>
              <span className={css.rotuloDado}>{ROTULOS.CELULAR}</span>
              <CampoEmLinha key={chaveCadastro} chaveRascunho={`${chaveCadastro}:telefone`} conversa={fonteApi ? conversa : undefined} rotulo={ROTULOS.CELULAR} aoMudarSujo={sujoEmLinha.telefone} valor={cliente.telefone}
                vazio="Adicionar telefone" tipo="telefone"
                validar={validarTelefone} aoSalvar={(v, identidade) => editarDadoCliente(conversa.id, 'telefone', v, agora, identidade)} />
            </div>
            <div
              data-campo-ficha="endereco"
              className={`${css.linhaDado} ${enderecoPendente ? css.linhaDadoPendente : ''}`}
            >
              <span className={`${css.azulejo} ${css.azAzul}`} aria-hidden="true"><Icone nome="map-pin" tamanho={16} /></span>
              <span className={css.rotuloDado}>Endereço</span>
              <CampoEmLinha key={chaveCadastro} chaveRascunho={`${chaveCadastro}:endereco`} conversa={fonteApi ? conversa : undefined} rotulo="Endereço" aoMudarSujo={sujoEmLinha.endereco} valor={cliente.endereco}
                vazio={enderecoPendente ? 'Aguardando confirmação acima' : 'Adicionar endereço'}
                validar={fonteApi ? recusaDoEndereco : undefined}
                aoSalvar={aoSalvarEndereco} />
            </div>
            {cliente.email && <div className={css.linhaDado}>
              <span className={css.rotuloDado}>E-mail</span>
              <span className={css.valorCanal}>{cliente.email}</span>
            </div>}
            {/* #1761 (L22): o canal já está no cabeçalho da conversa; aqui só o que ele não diz, o usuário. */}
            {cliente.usuario && (
              <div className={css.linhaDado}>
                <span className={`${css.azulejo} ${css['az_' + canal.icone] ?? css.azCinza}`} aria-hidden="true"><Icone nome={canal.icone} tamanho={16} /></span>
                <span className={css.rotuloDado}>Canal</span>
                <span className={css.valorCanal}>{canal.nome} · @{cliente.usuario}</span>
              </div>
            )}
            {/* Canais de aviso: e-mail e SMS (AvisosDoCliente.jsx, que no modo API
                grava o consentimento do cadastro, F02). */}
            <div className={css.linhaDado}>
              <span className={css.rotuloDado}>Avisos</span>
              <span className={css.avisosCanais}>
                <AvisosDoCliente conversa={conversa} />
              </span>
            </div>

            {avisoEndereco === 'perguntar' && (
              <p className={css.avisoEmLinha}>
                Mudar também a entrega do pedido {numeroCurto(conversa.pedido.numero)}?
                <Botao variante="secundario" onClick={() => { mudarEnderecoDoPedido(conversa.id, agora); setAvisoEndereco(null) }}>
                  Mudar entrega
                </Botao>
                <Botao variante="texto" onClick={() => setAvisoEndereco(null)}>Só o cadastro</Botao>
              </p>
            )}
            {avisoEndereco === 'aviso' && (
              <p className={css.avisoEmLinha}>
                {indiceDoPasso(conversa.pedido.estado) < indiceDoPasso('entrega')
                  ? `O cadastro mudou; o pedido ${numeroCurto(conversa.pedido.numero)} segue com o endereço antigo.`
                  : `Pedido ${numeroCurto(conversa.pedido.numero)} já saiu com o endereço antigo.`}
              </p>
            )}
          </div>
        )}

        {domicilio && (
          <p className={css.mesmoDomicilio}>
            Mesmo endereço de{' '}
            <button type="button" className={css.linkDomicilio} onClick={() => selecionar(domicilio.id)}>
              {domicilio.nome}
            </button>
          </p>
        )}
      </SecaoCliente>

      <SecaoCliente integrado={integrado} titulo="Tags" chave="tags" recolhidoDePadrao={recolhidas.tags} resumo={resumoTags}>
        <TagsDoCliente conversa={conversa} />

        {/* #1441: as notas internas mais recentes como post-its, ao lado da conversa. */}
        {!integrado && cliente.notas.length > 0 && (
          <ul className={css.postIts} aria-label="Notas internas">
            {notasRecentes(cliente.notas).map((nota) => (
              <li key={nota.id ?? nota.em + nota.texto.slice(0, 12)} className={css.ultimaNota}>
                <span className={css.rotuloNota}>Nota · {nota.em.slice(0, 5)}{nota.autor ? ` · ${nota.autor}` : ''}</span>
                <span className={css.textoNota}>{nota.texto}</span>
              </li>
            ))}
          </ul>
        )}
      </SecaoCliente>

      {/* #1761 (L22): sem pedido e sem pontos, o Histórico não tem o que abrir. */}
      {!integrado && mostraHistorico({ pedidos: cliente.pedidos, fonteApi, resgataPontos }) && (
      <Bloco titulo="Histórico" chave="historico" recolhidoDePadrao={recolhidas.historico} resumo={resumoHistorico}>
        {!lead && cliente.pedidos > 0 && (
          <div className={css.numerosCliente}>
            <span>
              <b>{cliente.pedidos}</b>
              <i>{cliente.pedidos === 1 ? 'pedido' : 'pedidos'}</i>
            </span>
            {/* Sem histórico carregado não há soma: "R$ 0,00" dizia um valor falso. */}
            {financeiro.total > 0 && (
              <span>
                <b>{moeda(financeiro.total)}</b>
                <i>valor total</i>
              </span>
            )}
            {financeiro.ultimoEm && (
              <span>
                <b>{dataCurta(financeiro.ultimoEm)}</b>
                <i>último pedido</i>
              </span>
            )}
          </div>
        )}

        {/* Selo discreto de fidelidade (pedido do Felipe: "sem sujar a UX
            atual"): só saldo e o botão de resgate, o catálogo mora na Gestão. */}
        {resgataPontos && (
          <div className={css.linhaFidelidade}>
            <span className={css.seloPontos}>
              <Icone nome="estrela" tamanho={16} /> {saldoPontos} {saldoPontos === 1 ? 'ponto' : 'pontos'}
            </span>
            <Botao variante="texto" onClick={() => setModal('fidelidade')}>Resgatar</Botao>
          </div>
        )}

        <Botao largo icone="historico" onClick={() => setModal('historico')}>
          Histórico · {cliente.pedidos}
        </Botao>
      </Bloco>
      )}

        {modal === 'bloquear' && (
          <ModalBloqueio
            nome={conversa.nome}
            canais={nomesDeCanal}
            quantasConversas={doCadastro}
            motivos={motivosBloqueio}
            aoFechar={() => setModal(null)}
            aoConfirmar={(motivo) => { bloquearCliente(conversa.nome, motivo, conversa.id); setModal(null) }}
          />
        )}

        {modal === 'desbloquear' && (
          <ModalDesbloqueio
            nome={conversa.nome}
            aoFechar={() => setModal(null)}
            aoConfirmar={() => { desbloquearCliente(conversa.nome, conversa.id); setModal(null) }}
          />
        )}

        {modal === 'historico' && (
          <ModalHistorico
            conversa={conversa}
            historico={historico}
            agora={agora}
            aoFechar={() => setModal(null)}
          />
        )}

        {modal === 'fidelidade' && (
          <ModalFidelidade
            nome={conversa.nome}
            saldo={saldoPontos}
            recompensas={fidelidade.recompensas}
            sorteios={fidelidade.sorteios}
            aoResgatar={(recompensa) => resgatarRecompensa(
              conversa.cadastroId, conversa.nome, recompensa.id, saldoPontos, agora,
            )}
            aoFechar={() => setModal(null)}
          />
        )}
    </>
  )
}
