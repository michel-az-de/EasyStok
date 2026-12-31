import { useEffect, useId, useRef, useState } from 'react'
import { flushSync } from 'react-dom'
import { enderecoDeEntregaDoCadastro, erroDoEnderecoDoCadastro, erroDoTelefoneExtra, gravaEnderecoDoCadastro } from '../../../dominio/fichaCliente'
import { CONTINUA_AQUI, falhaDeEscrita, falhaDeLeitura, semConfirmacao as semResposta } from '../../../dominio/falha'
import { avisoDeCelularBr, avisoDoDocumentoDoCadastro, erroDoDocumentoDoCadastro, erroDoEmailDoCadastro } from '../../../dominio/validacaoDoCadastro'
import { adicionarEnderecoCliente, alternarAtividadeCadastro, buscarClientesParecidos, listarCategoriasCadastro, obterCadastro, relerListas, repetirEdicaoDoCliente, salvarCadastro, useRelacionamentoCliente } from '../../../aplicacao/cadastros'
import { useSugestaoCadastro } from '../../../aplicacao/useSugestaoCadastro'
import { useGravacaoDoAjuste } from '../../../aplicacao/rascunhosDosAjustes'
import { CampoArea, CampoTexto } from '../../../componentes/Campo'
import { CampoReais } from '../../../componentes/CampoReais'
import { Combobox } from '../../../componentes/Combobox'
import { Modal, PerguntaNoRodape } from '../../../componentes/Modal'
import { Botao } from '../../../componentes/Botao'
import { FichaCliente } from './FichaCliente'
import { ResumoDoCliente } from './ResumoDoCliente'
import { RelacionamentoCliente } from './RelacionamentoCliente'
import { LeituraDoCliente } from './LeituraDoCliente'
import { FalhasDaFicha } from './FalhasDaFicha'
import { AvisoQueRepete } from '../../../componentes/AvisoQueRepete'
import { useFalhasDaFicha, useRelatarFalha } from './useFalhasDaFicha'
import { lerMoeda } from '../../../dominio/formato'
import { nomeExibido } from '../../../dominio/nomeDoContato'
import { avisoDeDuplicado, duplicadosDoCliente, recusaDeTelefoneRepetido, termoDeDuplicado } from '../../../dominio/clienteDuplicado'
import { bloqueiaRepeticaoDoCadastro, CAMPOS_CLIENTE, categoriasRaiz, subcategoriasDe, confirmacaoDeAtividade, emAtividadeCadastro, telefoneCadastro, mensagemDeAtividade, temAtividadeNoEditor, errosDoFormularioCadastro, MENSAGEM_CADASTRO_REPETIDO, mensagemDoQueJaExiste, motivoDoCadastroVazio, mudarDadosCadastro, OBRIGATORIOS_CADASTRO, reconferirCadastroCliente, documentoNaTela, telefoneNaTela } from '../../../dominio/cadastros'
import css from './cadastros.module.css'
import perfil from './perfilDoCliente.module.css'

const pessoa = [{ valor: 'fisica', rotulo: 'Pessoa física' }, { valor: 'juridica', rotulo: 'Pessoa jurídica' }]
const tiposProduto = [{ valor: 'Alimento', rotulo: 'Alimento' }, { valor: 'Fisico', rotulo: 'Produto físico' }, { valor: 'Servico', rotulo: 'Serviço' }]
const tiposConta = [{ valor: 'corrente', rotulo: 'Conta corrente' }, { valor: 'poupanca', rotulo: 'Poupança' }, { valor: 'pagamento', rotulo: 'Conta de pagamento' }]
// #4133: o salvar espera a busca de duplicado por este prazo; passado ele, grava como sem resposta.
const PRAZO_DA_BUSCA = 4000
const comPrazo = (promessa) => Promise.race([promessa, new Promise(resolver => setTimeout(resolver, PRAZO_DA_BUSCA, null))])
const opcoesStatus = [{ valor: 'Inativo', rotulo: 'Inativo' }, { valor: 'Ativo', rotulo: 'Ativo' }]

export function EditorCadastro({ tela, editor, aoMudar, contexto, conversa, podeEditar, aoFechar, aoSalvo, aoAlternarAtividade, aoAbrirCadastro, conversasNoAtendimento, aoAbrirConversa, aoGravarRelacionamento, aoRascunharRelacionamento, restricoes, editarAoAbrir = false, complemento, novoPedido = null }) {
  const idForm = useId()
  const formRef = useRef(null)
  const { dados, inicial } = editor
  const id = dados.id ?? dados.produtoId
  // #2734: cliente já cadastrado mostra o mesmo relacionamento da Ficha do Atendimento (notas, tags, bloqueio).
  const comRelacionamento = tela === 'clientes' && Boolean(id && dados.detalhe)
  const relacionamento = useRelacionamentoCliente(comRelacionamento ? id : null, contexto)
  const { falhas, relatar, repetirTodas } = useFalhasDaFicha()
  useRelatarFalha(relatar, 'compras', relacionamento.dados ? null : relacionamento.erro, relacionamento.carregando && !relacionamento.dados, relacionamento.recarregar, id)
  // #2734 (A21): o primeiro campo recusado recebe o foco; o erro embaixo dele não fica fora da tela.
  const focarPrimeiroErro = () => requestAnimationFrame(() => formRef.current?.querySelector('[aria-invalid="true"]')?.focus())
  const [erro, falhar] = useState(null)
  // #4168: só a gravação sem resposta ou com 5xx ganha "Tentar de novo"; vale enquanto a faixa mostrar a mesma frase.
  const [repetivel, marcarRepetivel] = useState(null)
  const [erros, definirErros] = useState({})
  const [categorias, definirCategorias] = useState([])
  const [erroCategorias, falharCategorias] = useState(null)
  const [relerCategorias, recarregarCategorias] = useState(0)
  const [revisaoManual, revisarFormulario] = useState(0)
  const [versaoAtual, definirVersaoAtual] = useState(null)
  const [conferindo, conferirVersao] = useState(false)
  const leituraAtual = useRef(null)
  const [salvando, iniciar] = useGravacaoDoAjuste(`cadastros:${tela}:${id ?? dados.requestId}`)
  const alterado = JSON.stringify(dados) !== JSON.stringify(inicial)
  const montado = useRef(true)
  // #2849: cliente já cadastrado abre como ficha, em leitura; o formulário só aparece em "Editar dados".
  // Rascunho restaurado ou conflito pendente abre direto no formulário: nada digitado fica escondido.
  const ehFicha = tela === 'clientes' && Boolean(id)
  const [editando, editar] = useState(editarAoAbrir)
  const formularioAberto = !ehFicha || editando || alterado || Boolean(editor.conflito || editor.semConfirmacao)
  // O foco vai ao primeiro campo no mesmo clique: quem digita em seguida não perde tecla para um foco atrasado.
  const abrirFormulario = () => { flushSync(() => editar(true)); formRef.current?.querySelector('[data-foco-inicial]')?.focus() }
  // #2495 (S2, I1): confirmação de inativar ou reativar; o erro fica no Modal e nada fecha.
  const [atividade, confirmarAtividade] = useState(null)
  const [alternando, alternar] = useState(false)
  const [erroAtividade, falharAtividade] = useState(null)
  const atividadeEmVoo = useRef(false)
  // #2495 (S5, B6): ao sair de Telefone ou Documento, avisa quem já tem os mesmos dígitos. Salvar segue liberado.
  // #4133: telefone e documento têm cada um o seu dono e a sua busca.
  const [donos, definirDonos] = useState({ telefone: null, documento: null })
  const buscas = useRef({})
  const [pergunta, perguntar] = useState(null)
  const [donoRecusado, definirDonoRecusado] = useState(null)
  const refDoAviso = useRef(null)
  const [abrirOutro, confirmarAbrirOutro] = useState(null)
  const [avisoDoTelefoneLiberado, liberarAvisoDoTelefone] = useState(false)
  // #3192: o erro de e-mail e de documento fica escondido só enquanto a pessoa digita no campo (da primeira tecla até sair; focar sem digitar mantém o erro); valor que entra sem digitação
  // (rascunho, "Usar este dado", autopreenchimento) mostra o erro na hora, e o Salvar só liga/desliga junto com ele.
  const [campoEmFoco, focarCampo] = useState(null)
  useEffect(() => { montado.current = true; return () => { montado.current = false; leituraAtual.current?.abort(); Object.values(buscas.current).forEach(b => b.controlador.abort()); buscas.current = {} } }, [])
  // #4133: a janela rola até o aviso do salvar; erro de campo tem preferência no foco.
  useEffect(() => {
    if ((erro || donoRecusado || editor.semConfirmacao) && !formRef.current?.querySelector('[aria-invalid="true"]')) refDoAviso.current?.focus()
  }, [erro, donoRecusado, editor.semConfirmacao])
  const esquecerBusca = (chave) => { buscas.current[chave]?.controlador.abort(); delete buscas.current[chave] }
  const mudar = (campo, valor, manual = true) => {
    aoMudar({ ...editor, dados: mudarDadosCadastro(tela, dados, campo, valor) })
    definirErros(anteriores => ({ ...anteriores, [campo]: null }))
    if (campo === 'telefone') liberarAvisoDoTelefone(false)
    // Mudar o campo tira o aviso e cancela a busca em voo: resposta velha não avisa.
    if (campo === 'telefone' || campo === 'documento') {
      // #4168: com outro telefone ou documento, o "Cadastrar mesmo assim" de antes não vale mais.
      marcarRepetivel(atual => atual && { ...atual, mesmoAssim: false })
      esquecerBusca(campo); definirDonos(atual => ({ ...atual, [campo]: null }))
      if (pergunta?.campo === campo || pergunta?.outro) perguntar(null)
      if (campo === 'telefone') definirDonoRecusado(null)
    }
    if (manual) revisarFormulario(r => r + 1)
  }
  const sugestao = useSugestaoCadastro({ conversa, revisaoFormulario: `${id ?? 'novo'}:${revisaoManual}`, conversaId: conversa?.id, clienteId: conversa?.clienteId, vinculoRevisao: conversa?.vinculoRevisao, aoAplicar: (campo, valor) => mudar(campo, valor, false) })
  useEffect(() => {
    if (tela !== 'produtos') return undefined
    const controlador = new AbortController()
    listarCategoriasCadastro(contexto, controlador.signal).then(
      itens => { if (!controlador.signal.aborted) { definirCategorias(itens ?? []); falharCategorias(null) } },
      e => { if (!controlador.signal.aborted) falharCategorias(e.message) },
    )
    return () => controlador.abort()
  }, [tela, contexto.identidade, relerCategorias])
  // #2457: o limite aparece enquanto a pessoa digita (U3); o obrigatório leva * no rótulo (U4).
  const limites = errosDoFormularioCadastro(tela, { ...dados, nome: dados.nome || '-', categoriaId: dados.categoriaId || '-' })
  const obrigatorio = (chave) => (OBRIGATORIOS_CADASTRO[tela] ?? []).includes(chave)
  const erroDo = (chave) => erros[chave] ?? limites[chave]
  const campo = (chave, rotulo, extras = {}) => <CampoTexto key={chave} rotulo={rotulo} obrigatorio={obrigatorio(chave)} value={dados[chave] ?? ''} onChange={e => { mudar(chave, e.target.value); if (chave === 'email' && e.target === document.activeElement) focarCampo('email') }} onBlur={chave === 'email' ? () => focarCampo(null) : undefined} erro={erroDo(chave) ?? (chave === 'email' ? erroDoEmailNaTela : undefined)} {...extras} />
  // #2457 (U2): o conflito mostra o telefone como a pessoa digitou, não o E.164 gravado.
  // Voltar ao mesmo número não conta como alteração nem entra no conflito (revisão da #2460).
  const mesmoTelefone = (valor) => telefoneNaTela(valor) === telefoneNaTela(inicial.telefone)
  // #2476 (U2): CPF e CNPJ na máscara; digitar o mesmo número de volta não conta como mudança.
  const mesmoDocumento = (valor) => documentoNaTela(valor) === documentoNaTela(inicial.documento)
  // #3155: o telefone que mudou passa pela regra da rota (a do telefone extra: Telefone.cs); o gravado não trava outro campo.
  // Só em clientes: fornecedores usam o mesmo campo. O aviso diz quando o número não recebe Novo pedido, sem bloquear.
  const erroDoTelefoneNovo = tela === 'clientes' && String(dados.telefone ?? '').trim() && dados.telefone !== inicial.telefone ? erroDoTelefoneExtra(dados.telefone) : null
  // O aviso do número que mudou espera a pessoa sair do campo: digitando um celular, o 10º dígito parece um fixo.
  const avisoDoTelefone = tela === 'clientes' && !erroDo('telefone') && (avisoDoTelefoneLiberado || dados.telefone === inicial.telefone) ? avisoDeCelularBr(dados.telefone) : null
  // #3157 e #3192: e-mail e documento que mudaram ganham o erro no campo (como o Financeiro) e o motivo no Salvar; o gravado não trava outro campo.
  const erroDoEmailNovo = tela === 'clientes' && dados.email !== inicial.email ? erroDoEmailDoCadastro(dados.email) : null
  const erroDoDocumentoNovo = tela === 'clientes' && dados.documento !== inicial.documento ? erroDoDocumentoDoCadastro(dados.documento) : null
  const erroDoEmailNaTela = campoEmFoco === 'email' ? null : erroDoEmailNovo
  const erroDoDocumentoNaTela = campoEmFoco === 'documento' ? null : erroDoDocumentoNovo
  // "123" e afins não parecem documento, mas o servidor os aceita: avisa, não desliga o Salvar.
  const avisoDoDocumento = tela === 'clientes' && !erroDoDocumentoNaTela && campoEmFoco !== 'documento' && dados.documento !== inicial.documento ? avisoDoDocumentoDoCadastro(dados.documento) : null
  const naTela = (campo, valor) => (campo === 'telefone' ? telefoneNaTela(valor) : campo === 'documento' ? documentoNaTela(valor) : String(valor ?? '')) || 'Vazio'
  const telefone = () => <CampoTexto key="telefone" rotulo="Telefone" tipo="tel" inputMode="tel" autoComplete="tel" value={telefoneNaTela(dados.telefone)} data-campo="telefone" aria-describedby={faixaVisivel('telefone') ? idDaFaixa('telefone') : undefined} onChange={e => { const v = mesmoTelefone(e.target.value) ? inicial.telefone : e.target.value; mudar('telefone', v); conferirDuplicado('telefone', v) }} onBlur={() => { conferirDuplicado('telefone'); liberarAvisoDoTelefone(true); if (erroDoTelefoneNovo) definirErros(a => ({ ...a, telefone: erroDoTelefoneNovo })) }} erro={erroDo('telefone')} aviso={avisoDoTelefone ?? undefined} />
  const documento = (rotulo) => <CampoTexto key="documento" rotulo={rotulo} obrigatorio={obrigatorio('documento')} data-campo="documento" aria-describedby={faixaVisivel('documento') ? idDaFaixa('documento') : undefined} value={documentoNaTela(dados.documento)} onChange={e => { const v = mesmoDocumento(e.target.value) ? inicial.documento : e.target.value; mudar('documento', v); conferirDuplicado('documento', v); if (e.target === document.activeElement) focarCampo('documento') }} onBlur={() => { conferirDuplicado('documento'); focarCampo(null) }} erro={erroDo('documento') ?? erroDoDocumentoNaTela} aviso={avisoDoDocumento ?? undefined} />
  const area = (chave, rotulo) => <div className={css.larguraTotal}><CampoArea rotulo={rotulo} value={dados[chave] ?? ''} onChange={e => mudar(chave, e.target.value)} erro={erroDo(chave)} /></div>
  const selecao = (chave, rotulo, opcoes) => <Combobox rotulo={rotulo} obrigatorio={obrigatorio(chave)} valor={dados[chave]} aoMudar={valor => mudar(chave, valor)} opcoes={opcoes} erro={erros[chave]} disabled={salvando || !podeEditar} />
  const subcategorias = tela === 'produtos' ? subcategoriasDe(categorias, dados.categoriaId) : []
  const dinheiro = (chave, rotulo) => <CampoReais rotulo={rotulo} centavos={dados[chave] == null ? null : Math.round(dados[chave] * 100)} aoMudar={valor => mudar(chave, valor == null ? null : valor / 100)} ler={lerMoeda} erro={erros[chave]} />

  // #3192: também ao digitar (com os dígitos completos): Enter e Salvar não passam pelo blur.
  function conferirDuplicado(chave, digitado = dados[chave]) {
    if (tela !== 'clientes' || !podeEditar) return
    const valor = digitado
    const termo = termoDeDuplicado(chave, valor)
    if (!termo) { esquecerBusca(chave); return }
    // O blur não repete a busca já feita ao digitar o mesmo número.
    if (buscas.current[chave]?.termo === termo) return buscas.current[chave].promessa
    esquecerBusca(chave)
    const controlador = new AbortController()
    const promessa = buscarClientesParecidos(termo, contexto, controlador.signal).then(itens => {
      if (controlador.signal.aborted || !montado.current) return null
      const cliente = duplicadosDoCliente(chave, valor, itens, id)[0] ?? null
      definirDonos(atual => ({ ...atual, [chave]: cliente }))
      return cliente
    }, () => {
      // O aviso é ajuda: se a busca falhar, o cadastro segue normal.
      if (buscas.current[chave]?.controlador === controlador) delete buscas.current[chave]
      return null
    })
    buscas.current[chave] = { termo, controlador, promessa }
    return promessa
  }
  const pedirAbrirOutro = (cliente) => alterado ? confirmarAbrirOutro(cliente) : aoAbrirCadastro(cliente)

  const nomeDe = (cliente) => cliente?.nome?.trim() || 'cliente sem nome'
  const idDaFaixa = (chave) => `${idForm}-repetido-${chave}`
  const faixaVisivel = (chave) => Boolean(donos[chave]) && !pergunta && !(chave === 'telefone' && donoRecusado)
  const faixa = (chave) => faixaVisivel(chave) && <div id={idDaFaixa(chave)} className={css.avisoDuplicado} role="status">
    <p>{avisoDeDuplicado(chave, donos[chave])}</p>
    {aoAbrirCadastro && <Botao onClick={() => pedirAbrirOutro(donos[chave])}>Abrir cadastro de {nomeDe(donos[chave])}</Botao>}
  </div>
  function desfazerPergunta() {
    const { campo } = pergunta
    flushSync(() => perguntar(null))
    formRef.current?.querySelector(`[data-campo="${campo}"]`)?.focus()
  }

  async function carregarVersaoAtual() {
    leituraAtual.current?.abort()
    const controlador = new AbortController(); leituraAtual.current = controlador
    conferirVersao(true); falhar(null)
    try {
      const atual = await obterCadastro('clientes', id, contexto, controlador.signal)
      if (!controlador.signal.aborted) definirVersaoAtual(atual)
    } catch (e) { if (!controlador.signal.aborted) falhar(`${falhaDeLeitura('O cadastro não foi salvo.', e)} ${CONTINUA_AQUI}`) }
    finally { if (!controlador.signal.aborted) conferirVersao(false) }
  }
  function reconferir() {
    try {
      aoMudar(reconferirCadastroCliente(editor, versaoAtual)); definirVersaoAtual(null); falhar(null); revisarFormulario(r => r + 1)
    } catch (e) { falhar(`${falhaDeLeitura('O cadastro não foi salvo.', e)} ${CONTINUA_AQUI}`) }
  }

  async function salvar(evento, mesmoAssim = false, repetindo = false) {
    evento?.preventDefault()
    if (salvando || !podeEditar || editor.semConfirmacao || editor.conflito) return
    const faltas = errosDoFormularioCadastro(tela, dados)
    const recusaDoEndereco = tela === 'clientes' ? erroDoEnderecoDoCadastro(dados, inicial) : null
    if (recusaDoEndereco) faltas.endereco = recusaDoEndereco
    if (erroDoTelefoneNovo) faltas.telefone = erroDoTelefoneNovo
    if (erroDoEmailNovo) faltas.email = erroDoEmailNovo
    if (erroDoDocumentoNovo) faltas.documento = erroDoDocumentoNovo
    if (Object.keys(faltas).length) { definirErros(faltas); focarPrimeiroErro(); return }
    const concluir = iniciar(); if (!concluir) return
    // #4168: na repetição a faixa fica na tela, com o botão desligado.
    if (!repetindo) falhar(null)
    definirDonoRecusado(null); perguntar(null)
    try {
      if (tela === 'clientes' && !id && !mesmoAssim && aoAbrirCadastro) {
        const [porTelefone, porDocumento] = await Promise.all(['telefone', 'documento'].map(chave => comPrazo(conferirDuplicado(chave))))
        if (!montado.current) return
        const outro = porTelefone && porDocumento?.id !== porTelefone.id ? porDocumento : null
        if (porTelefone || porDocumento) { falhar(null); perguntar({ campo: porTelefone ? 'telefone' : 'documento', cliente: porTelefone ?? porDocumento, outro }); return }
      }
      const atual = tela === 'clientes' && id && repetivel ? await repetirEdicaoDoCliente(dados, repetivel.dados, contexto)
        : await salvarCadastro(tela, dados, contexto)
      if (montado.current) falhar(null)
      // #3076 (#2776): o pedido entrega no endereço estruturado; o cadastro já salvo não volta atrás se só este falhar.
      // A Ficha abaixo do formulário pode ter gravado um endereço depois que o editor abriu: relê antes de decidir o Padrão.
      let aviso
      if (tela === 'clientes' && atual?.id && gravaEnderecoDoCadastro(dados, inicial)) {
        try {
          const enderecos = inicial?.id ? (await obterCadastro('clientes', atual.id, contexto)).detalhe?.enderecos : []
          const entrega = enderecoDeEntregaDoCadastro(dados, { empresaId: contexto.empresaId, inicial, enderecos })
          if (entrega) await adicionarEnderecoCliente(atual.id, entrega, contexto)
        } catch (e) {
          aviso = semResposta(e) ? 'Cadastro salvo. Não deu para saber se o endereço de entrega foi gravado. Confira em Endereços, na ficha.'
            : `${falhaDeLeitura('Cadastro salvo. O endereço de entrega não foi gravado.', e)} Adicione em Endereços, na ficha.`
        }
      }
      // #4133: vale também para quem saiu da tela antes da resposta: o que já foi salvo não fica como se faltasse salvar.
      // A pendência do endereço só aparece na lista: fora dela, o rascunho fica, e a pergunta do repetido não diz que nada foi salvo.
      if (montado.current || !aviso) aoSalvo({ anterior: inicial, atual, aviso })
      else { if (!id) aoMudar({ ...editor, envioSemResposta: true }); relerListas(tela) }
    } catch (e) {
      // O cadastro novo pode ter sido gravado sem a resposta chegar: daí em diante o repetido achado pode ser ele mesmo, e
      // "Nada foi salvo." seria mentira. Repetir o envio leva a mesma chave e não grava duas vezes. Mora no rascunho,
      // que continua aqui quando ela sai da tela e volta.
      if (!id && semResposta(e)) aoMudar({ ...editor, envioSemResposta: true })
      if (!montado.current) return
      const semConfirmacao = bloqueiaRepeticaoDoCadastro(tela, dados, e)
      const conflitoCliente = e.status === 409 && tela === 'clientes' && id
      // #2457 (B5): erro de validação da API vai para baixo do campo; o aviso geral só diz para conferir.
      const camposComErro = e.campos ?? {}
      if (Object.keys(camposComErro).length) { definirErros(camposComErro); focarPrimeiroErro() }
      if (tela === 'clientes' && id && aoAbrirCadastro && recusaDeTelefoneRepetido(e)) {
        const dono = donos.telefone ?? await comPrazo(conferirDuplicado('telefone'))
        if (!montado.current) return
        if (dono?.nome?.trim()) { falhar(null); definirDonoRecusado(dono); return }
      }
      const repetido = !id && e.codigo === 'DUPLICATE_RESOURCE'
      const motivo = Object.keys(camposComErro).length ? `Confira os campos destacados: ${Object.values(camposComErro).join(' ')}`
        : repetido ? mensagemDoQueJaExiste(tela) : e.message
      // #4124: sem confirmação num cadastro novo sem chave, o aviso próprio abaixo já conta a falha.
      const frase = e.codigo === 'IDEMPOTENCY_PAYLOAD_MISMATCH' ? MENSAGEM_CADASTRO_REPETIDO
        : semConfirmacao ? null
        : e.status === 409 && id ? conflitoCliente ? 'Este cadastro mudou. O que você digitou continua aqui. Confira a versão atual antes de salvar novamente.' : 'Este cadastro mudou. Feche e abra novamente para conferir a versão atual. O que você digitou continua aqui.'
        : falhaDeEscrita('O cadastro não foi salvo.', { status: e.status, codigo: e.codigo, message: motivo }, { fica: CONTINUA_AQUI, comChave: true })
      falhar(frase)
      marcarRepetivel(semResposta(e) ? { frase, mesmoAssim, dados: e.enviados ?? dados } : null)
      if (conflitoCliente) { aoMudar({ ...editor, conflito: true, reconferido: false }); definirVersaoAtual(null) }
      if (semConfirmacao) aoMudar({ ...editor, semConfirmacao: true })
    } finally { concluir() }
  }
  async function concluirAtividade() {
    if (atividadeEmVoo.current || !atividade) return
    atividadeEmVoo.current = true; alternar(true); falharAtividade(null)
    try {
      await alternarAtividadeCadastro(tela, id, atividade.ativar, contexto)
      if (montado.current) aoAlternarAtividade?.(atividade.sucesso)
    } catch (e) { if (montado.current) falharAtividade(mensagemDeAtividade(tela, atividade.ativar, e)) }
    finally { atividadeEmVoo.current = false; if (montado.current) alternar(false) }
  }
  const mostraAtividade = podeEditar && temAtividadeNoEditor(tela, dados)
  // #3387: a ficha é um perfil em duas colunas; com 880 px a coluna da direita apertava a leitura e as abas.
  const titulo = ehFicha ? 'Ficha do cliente' : `${podeEditar ? id ? 'Editar' : 'Novo' : 'Consultar'} ${({ clientes: 'cliente', produtos: 'produto', fornecedores: 'fornecedor', bancos: 'cadastro bancário' })[tela]}`
  // #4133: com os dois botões travados pela mesma edição, uma frase só vale para ambos.
  const podePedir = Boolean(novoPedido && id && emAtividadeCadastro(dados))
  const trava = mostraAtividade && podePedir
  const travado = alterado || Boolean(editor.conflito || editor.semConfirmacao)
  const idDaTrava = `${idForm}-trava`
  const telefoneDoPedido = telefoneCadastro(dados)
  const faltaCelular = tela !== 'clientes' ? null : !telefoneDoPedido ? 'Para abrir pedido, cadastre um celular do Brasil em Editar dados.'
    : avisoDeCelularBr(telefoneDoPedido) ? 'Para abrir pedido, troque o telefone por um celular do Brasil em Editar dados.' : null
  // #4168: o rodapé já diz o que falta no telefone; a legenda do cartão repetiria.
  const rodapeFalaDoCelular = Boolean(faltaCelular && podePedir && !novoPedido.motivo && !alterado)
  return <Modal titulo={titulo} largura={ehFicha ? 'xl' : 'md'} focarCampo={!ehFicha || editarAoAbrir} aoFechar={pergunta ? desfazerPergunta : salvando ? undefined : aoFechar} segurarFechamento={salvando} confirmarDescarte={alterado && !salvando && !pergunta} rodape={pergunta
    ? <PerguntaNoRodape className={css.perguntaDoRepetido} titulo={avisoDeDuplicado(pergunta.campo, pergunta.cliente)} detalhe={`${pergunta.outro ? `${avisoDeDuplicado('documento', pergunta.outro)} ` : ''}${editor.envioSemResposta ? 'Pode ser o que você acabou de enviar.' : 'Nada foi salvo.'}`}
      voltar={`Abrir cadastro de ${nomeDe(pergunta.cliente)}`} aoVoltar={() => pedirAbrirOutro(pergunta.cliente)}
      confirmar="Cadastrar mesmo assim" varianteDoSim="secundario" aoConfirmar={() => salvar(null, true)} />
    : <>
    {trava && travado && <p id={idDaTrava} className={css.travaDoRodape}>Salve ou cancele para inativar ou abrir pedido.</p>}
    {/* O vermelho fica só na confirmação: aqui o botão é discreto e afastado de Salvar. Com `motivo` sempre
        presente o invólucro não troca e o botão não remonta (#2258). */}
    {mostraAtividade && <span className={css.acaoAtividade}><Botao disabled={salvando || alterado || Boolean(editor.conflito || editor.semConfirmacao)} motivo={trava ? undefined : `Salve ou descarte as alterações antes de ${emAtividadeCadastro(dados) ? 'inativar' : 'reativar'}.`} aria-describedby={trava && travado ? idDaTrava : undefined} onClick={() => { falharAtividade(null); confirmarAtividade(confirmacaoDeAtividade(tela, dados)) }}>{emAtividadeCadastro(dados) ? 'Inativar' : 'Reativar'}</Botao></span>}
    {/* #2871: o pedido que o cliente fez pelo WhatsApp pessoal da dona nasce na conversa dele, no Atendimento. */}
    {/* #3249: na ficha em leitura, o Novo pedido é a ação principal; com o formulário aberto, é o Salvar. */}
    {podePedir && <Botao icone="mais" variante={formularioAberto ? undefined : 'primario'} disabled={salvando || alterado || Boolean(faltaCelular || novoPedido.abrindo || novoPedido.motivo)} motivo={novoPedido.motivo ?? (alterado ? trava ? undefined : 'Salve ou descarte as alterações antes de registrar um pedido.' : faltaCelular ?? undefined)} aria-describedby={trava && alterado ? idDaTrava : undefined} onClick={() => novoPedido.iniciar(id, { nome: dados.nome?.trim() || undefined })}>{novoPedido.abrindo ? 'Abrindo…' : novoPedido.rotulo(id)}</Botao>}
    <Botao onClick={e => e.currentTarget.closest('dialog')?.dispatchEvent(new Event('cancel', { cancelable: true }))} disabled={salvando}>{podeEditar && formularioAberto ? 'Cancelar' : 'Fechar'}</Botao>
    {podeEditar && formularioAberto && <Botao tipo="submit" form={idForm} variante="primario" disabled={salvando || editor.semConfirmacao || editor.conflito || !alterado || Boolean(erroDoEmailNaTela || erroDoDocumentoNaTela)} motivo={editor.conflito ? 'Confira a versão atual antes de salvar novamente.' : editor.semConfirmacao ? 'Confira a lista antes de repetir um cadastro sem confirmação.' : erroDoEmailNaTela ? 'Corrija o e-mail para salvar.' : erroDoDocumentoNaTela ? 'Corrija o documento para salvar.' : !alterado ? id ? 'Nada mudou para salvar.' : motivoDoCadastroVazio(tela) : undefined}>{salvando ? 'Salvando…' : 'Salvar cadastro'}</Botao>}
  </>}>
    {erro && <AvisoQueRepete ref={refDoAviso} texto={erro} ocupado={salvando}
      aoRepetir={repetivel?.frase === erro ? () => salvar(null, repetivel.mesmoAssim, true) : undefined} />}
    {donoRecusado && <div ref={refDoAviso} tabIndex={-1} className={`${css.erro} ${css.avisoDoEditor}`} role="alert">
      <p>O cadastro não foi salvo: este telefone já é de {donoRecusado.nome.trim()}.</p>
      <Botao onClick={() => pedirAbrirOutro(donoRecusado)}>Abrir cadastro de {donoRecusado.nome.trim()}</Botao>
    </div>}
    {novoPedido?.falha && <div ref={novoPedido.refDoErro} tabIndex={-1} className={`${css.erro} ${css.avisoDoEditor}`} role="alert">
      <p>{novoPedido.falha}</p>
      {novoPedido.repetir && <Botao onClick={novoPedido.repetir}>Tentar de novo</Botao>}
    </div>}
    {tela === 'clientes' && editor.conflito && <section className={css.areaIa} aria-label="Conferir versão do cadastro">
      <p>Outra edição foi salva para esta pessoa. Conferir a versão atual não grava nem descarta o que você digitou.</p>
      <Botao disabled={conferindo} onClick={carregarVersaoAtual}>{conferindo ? 'Carregando versão…' : 'Conferir versão atual'}</Botao>
      {versaoAtual && <>
        <p><strong>Versão atual de {versaoAtual.nome}</strong></p>
        <dl>{Object.entries(CAMPOS_CLIENTE).filter(([campo]) => (versaoAtual[campo] ?? '') !== (inicial[campo] ?? '') || (dados[campo] ?? '') !== (inicial[campo] ?? '')).map(([campo, rotulo]) => <div className={css.sugestao} key={campo}><dt>{rotulo}</dt><dd>Atual: {naTela(campo, versaoAtual[campo])}<br />Sua edição: {naTela(campo, dados[campo])}</dd></div>)}</dl>
        <p>Serão mantidos os campos que você alterou. Os demais acompanharão a versão atual. Revise o formulário antes de salvar.</p>
        <Botao disabled={conferindo} onClick={reconferir}>Manter minhas alterações sobre esta versão</Botao>
      </>}
    </section>}
    {editor.reconferido && !editor.conflito && <p role="status">Versão atual conferida. Revise os campos e use Salvar cadastro para confirmar sua edição.</p>}
    {editor.semConfirmacao && <div ref={refDoAviso} tabIndex={-1} className={css.erro} role="alert"><p>A resposta não chegou. O cadastro pode ter sido salvo. Feche e confira a lista antes de criar outro.</p></div>}
    {/* #3249: a ficha é um perfil em duas colunas, o cartão do cliente à esquerda e o resto à direita; os alertas acima
        ficam em largura total. Fora da ficha (cliente novo, produto, fornecedor, conta) os invólucros somem. */}
    {ehFicha && <FalhasDaFicha falhas={falhas} aoRepetir={repetirTodas} />}
    <div className={ehFicha ? perfil.perfil : perfil.semColunas}>
    {ehFicha && <div className={perfil.colunaCartao}><ResumoDoCliente key={`resumo:${id}`} dados={dados} relacionamento={relacionamento.dados} carregando={relacionamento.carregando && !relacionamento.dados}
      erroDasCompras={relacionamento.dados ? null : relacionamento.erro}
      rodapeFalaDoCelular={rodapeFalaDoCelular}
      editando={formularioAberto} aoEditar={podeEditar ? abrirFormulario : undefined}
      aoMudarFoto={podeEditar ? () => { relacionamento.recarregar(); aoGravarRelacionamento?.() } : undefined} /></div>}
    <div className={ehFicha ? perfil.colunaConteudo : perfil.semColunas}>
    {/* #2849: o que só a tela que abriu sabe (no Atendimento: apontamentos, avisos, endereço da conversa). */}
    {ehFicha && complemento}
    {/* `key`: o atalho por endereço troca a pessoa sem desmontar o editor; modal, aviso e notas abertas não passam adiante. */}
    {/* #3344: leitura e o que oferecer abrem a coluna; a linha da lista (editor.relacao) dá estágio e risco. */}
    {comRelacionamento && !formularioAberto && <LeituraDoCliente key={`leitura:${id}`} cliente={dados} relacao={editor.relacao} relacionamento={relacionamento.dados} semDossie={Boolean(relacionamento.erro)} contexto={contexto} restricoes={restricoes} relatar={relatar} />}
    {comRelacionamento && <RelacionamentoCliente key={id} clienteId={id} nome={nomeExibido(inicial)} relacionamento={relacionamento} contexto={contexto} podeEditar={podeEditar} aoGravar={aoGravarRelacionamento} aoRascunhar={aoRascunharRelacionamento} restricoes={restricoes} />}
    {conversa && podeEditar && formularioAberto && <section className={css.areaIa} aria-label="Assistência ao cadastro">
      <div className={css.barra}><strong>Conferir dados da conversa</strong><Botao icone="conversa" disabled={salvando || sugestao.carregando} onClick={sugestao.consultar}>{sugestao.carregando ? 'Consultando…' : 'Consultar com IA'}</Botao></div>
      <p>Usa até 20 mensagens recentes recebidas com texto nesta conversa para sugerir nome, telefone e e-mail.</p>
      {sugestao.erro && <p className={css.erro} role="alert">{sugestao.erro}</p>}
      {sugestao.campos.map(c => <div className={css.sugestao} key={c.campo}><span><strong>{({ nome: 'Nome', telefone: 'Telefone', email: 'E-mail' })[c.campo]}: {c.valor}</strong><q>{c.evidencia}</q></span><Botao disabled={salvando} onClick={() => sugestao.aplicar(c.campo)}>Usar este dado</Botao></div>)}
    </section>}
    <form id={idForm} ref={formRef} onSubmit={salvar} noValidate={tela === 'clientes'} hidden={!formularioAberto}>
      {podeEditar && <p className={css.legenda}>Campos com * são obrigatórios.</p>}
      <fieldset disabled={salvando || !podeEditar} className={css.formulario}>
        {campo('nome', tela === 'bancos' ? 'Nome da conta' : 'Nome', { required: true, 'data-foco-inicial': true })}
        {tela === 'clientes' && <>
          {selecao('tipoPessoa', 'Tipo de pessoa', pessoa)}
          <div className={css.campoComFaixa}>{telefone()}{faixa('telefone')}</div>
          {campo('email', 'E-mail', { tipo: 'email' })}
          <div className={css.campoComFaixa}>{documento(dados.tipoPessoa === 'juridica' ? 'CNPJ' : 'CPF ou documento')}{faixa('documento')}</div>
          {dados.tipoPessoa === 'juridica' && <>{campo('nomeFantasia', 'Nome fantasia')}{campo('inscricaoEstadual', 'Inscrição estadual')}</>}
          {campo('endereco', 'Endereço', tela === 'clientes' ? { placeholder: 'Rua, número, bairro, CEP' } : {})}{campo('apt', 'Complemento')}
          {area('observacoes', 'Observações')}
        </>}
        {tela === 'fornecedores' && <>
          {campo('contato', 'Pessoa de contato')}{telefone()}{campo('email', 'E-mail', { tipo: 'email' })}
          {documento('CNPJ ou CPF')}{campo('categoria', 'Categoria')}
          {campo('tipo', 'Tipo de fornecimento')}{campo('siteUrl', 'Site', { tipo: 'url' })}
          <CampoTexto rotulo="Prazo de entrega (dias)" tipo="number" min="0" value={dados.leadTimeEstimadoDias ?? ''} onChange={e => mudar('leadTimeEstimadoDias', e.target.value === '' ? null : Number(e.target.value))} />
          {campo('pedidoMinimo', 'Pedido mínimo')}{campo('fretePadrao', 'Condição de frete')}
          {area('observacoes', 'Observações')}
        </>}
        {tela === 'produtos' && <>
          {selecao('categoriaId', 'Categoria', categoriasRaiz(categorias))}
          {subcategorias.length > 0 && <Combobox rotulo="Subcategoria" valor={dados.subcategoriaId ?? ''} aoMudar={valor => mudar('subcategoriaId', valor)} opcoes={subcategorias} disabled={salvando || !podeEditar} />}
          {erroCategorias && <div className={css.erro}><p>{erroCategorias}</p><Botao onClick={() => recarregarCategorias(n => n + 1)}>Carregar categorias</Botao></div>}
          {selecao('tipo', 'Tipo de produto', tiposProduto)}{campo('marca', 'Marca')}
          {campo('skuBase', 'Código interno (SKU)')}{campo('codigoBarras', 'Código de barras')}
          {dinheiro('precoReferencia', 'Preço de venda (R$)')}{dinheiro('custoReferencia', 'Custo de referência (R$)')}
          {id ? selecao('status', 'Situação', opcoesStatus) : <p className={css.legenda}>O produto entra ativo quando tem preço de venda. Sem preço, entra inativo.</p>}
          <label className={css.check}><input type="checkbox" checked={dados.controlaValidade === true} onChange={e => mudar('controlaValidade', e.target.checked)} />Controlar validade</label>
          {area('descricaoBase', 'Descrição')}
          {area('observacaoInterna', 'Observação interna')}
        </>}
        {tela === 'bancos' && <>
          {selecao('tipo', 'Tipo de conta', tiposConta)}{campo('instituicao', 'Instituição financeira')}{campo('agencia', 'Agência')}{campo('conta', 'Número da conta')}{campo('titular', 'Titular')}
          <label className={css.check}><input type="checkbox" checked={dados.ativo === true} onChange={e => mudar('ativo', e.target.checked)} />Conta ativa</label>
        </>}
      </fieldset>
    </form>
    {comRelacionamento && <FichaCliente key={`${id}:${dados.revisao ?? ''}`} cliente={dados} detalhe={dados.detalhe} contexto={contexto} podeEditar={podeEditar} aoGravar={aoGravarRelacionamento}
      relacionamento={relacionamento.dados} conversasNoAtendimento={conversasNoAtendimento} aoAbrirConversa={alterado || salvando ? undefined : aoAbrirConversa} relatar={relatar} />}
    {tela === 'clientes' && dados.detalhe?.alteracoes?.length > 0 && <details className={css.historico}><summary>Histórico do cadastro</summary><ul>{dados.detalhe.alteracoes.slice(0, 10).map(a => <li key={a.id}><strong>{a.campo}</strong> · {a.alteradoPorNome || 'Usuário da loja'}<small>{a.valorAntigo || 'Vazio'} → {a.valorNovo || 'Vazio'}</small></li>)}</ul></details>}
    </div>
    </div>
    {atividade && <Modal titulo={atividade.titulo} aoFechar={alternando ? undefined : () => confirmarAtividade(null)} segurarFechamento={alternando}
      rodape={<><Botao disabled={alternando} onClick={() => confirmarAtividade(null)}>Cancelar</Botao><Botao variante={atividade.ativar ? 'primario' : 'perigo'} disabled={alternando} onClick={concluirAtividade}>{alternando ? atividade.ativar ? 'Reativando…' : 'Inativando…' : atividade.botao}</Botao></>}>
      <p>{atividade.texto}</p>
      {erroAtividade && <p className={css.erro} role="alert">{erroAtividade}</p>}
    </Modal>}
    {abrirOutro && <Modal titulo={`Abrir o cadastro de ${abrirOutro.nome?.trim() || 'cliente sem nome'}?`} aoFechar={() => confirmarAbrirOutro(null)}
      rodape={<><Botao onClick={() => confirmarAbrirOutro(null)}>Continuar aqui</Botao><Botao variante="primario" onClick={() => aoAbrirCadastro(abrirOutro)}>Abrir cadastro</Botao></>}>
      <p>O que você digitou aqui não será salvo.</p>
    </Modal>}
  </Modal>
}
