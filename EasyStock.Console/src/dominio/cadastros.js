import { falhaDeEscrita } from './falha.js'
import { mascaraTelefone } from './formato.js'
const texto = (v) => typeof v === 'string' ? v.trim() || null : v ?? null
const campos = (dados, nomes) => Object.fromEntries(nomes.map(nome => [nome, texto(dados[nome])]))
export const normalizarBuscaCadastro = (valor) => String(valor ?? '').normalize('NFD').replace(/[\u0300-\u036f]/g, '').toLocaleLowerCase('pt-BR')
export const termoBuscaCadastro = (valor) => /^[+\d\s().-]+$/.test(String(valor).trim()) ? String(valor).replace(/\D/g, '') : String(valor).trim()
export const chaveContextoCadastro = (tela, conversaId) => `cadastros:${tela}:${conversaId ?? 'geral'}`
// #2870 (teste da Tatiana): a busca, o filtro e a página das listas de Cadastros valem enquanto a pessoa está no módulo
// (abrir a ficha e voltar, trocar de tela); ao sair dele, a próxima visita começa limpa. Pedidos (chave `pedidos`)
// guarda os filtros de propósito: abre a conversa do pedido e volta para a mesma lista (#2478).
export const contextoVisualEsquecidoAoSair = (chave) => String(chave).startsWith('cadastros:')
export const telefoneCadastro = (c) => c.telefone || c.contatoInformado?.telefone || c.cliente?.telefoneCanal || (['WhatsApp', 'SMS'].includes(c.canal) ? c.contato : null)
export const emailCadastro = (c) => c.email || c.contatoInformado?.email || (c.canal === 'E-mail' ? c.contato : null)
export const filtrarSemCadastro = (conversas, busca) => {
  const termo = normalizarBuscaCadastro(termoBuscaCadastro(busca))
  return conversas.filter(c => !c.clienteId && (normalizarBuscaCadastro([c.nome, telefoneCadastro(c), emailCadastro(c), c.canal].join(' ')).includes(termo)
    || String(telefoneCadastro(c) ?? '').replace(/\D/g, '').includes(termo)))
}
// #2446 (M4): o `requestId` nasce ao abrir o editor e vale para a abertura inteira. Trocá-lo a cada tecla fazia a
// conta bancária duplicar quando a dona editava e salvava de novo depois de um timeout que tinha gravado.
// #2495 (S3): "Sem subcategoria" chega como '' do seletor e grava null.
export const mudarDadosCadastro = (tela, dados, campo, valor) => ({ ...dados, [campo]: campo === 'subcategoriaId' && valor === '' ? null : valor,
  ...(tela === 'produtos' && campo === 'categoriaId' && valor !== dados.categoriaId ? { subcategoriaId: null } : {}) })
export const abrirEdicaoCadastro = (tela, item, novaOperacao = () => crypto.randomUUID()) =>
  tela === 'bancos' ? { ...item, requestId: novaOperacao() } : item
// #2462 (M5): criar cadastro manda o `requestId` da abertura como Idempotency-Key. Repetir depois de um timeout
// devolve o cadastro já gravado; se os dados mudaram no meio (422), a dona confere a lista antes de repetir.
const CRIACAO_IDEMPOTENTE = ['clientes', 'fornecedores', 'produtos', 'modelos']
export const chaveDeCriacaoCadastro = (tela, dados) =>
  CRIACAO_IDEMPOTENTE.includes(tela) && !(dados.id ?? dados.produtoId) ? dados.requestId ?? null : null
export const bloqueiaRepeticaoDoCadastro = (tela, dados, erro) => {
  if (dados.id ?? dados.produtoId) return false
  if (erro?.codigo === 'IDEMPOTENCY_PAYLOAD_MISMATCH') return true
  const semResposta = erro?.status === 0 || erro?.status >= 500
  return semResposta && tela !== 'bancos' && !chaveDeCriacaoCadastro(tela, dados)
}
export const MENSAGEM_CADASTRO_REPETIDO = 'Este cadastro já foi enviado com outros dados. Confira a lista antes de salvar de novo.'
// #4124: o que cada índice único da API recusa (DUPLICATE_RESOURCE).
const JA_EXISTE = {
  clientes: 'Já existe um cliente com este telefone. Confira o cadastro dele antes de salvar.',
  produtos: 'Já existe um produto com este nome ou código. Confira a lista antes de salvar.',
}
export const mensagemDoQueJaExiste = (tela) => JA_EXISTE[tela] ?? 'Já existe um cadastro com estes dados. Confira a lista antes de salvar.'
export const novoModeloCadastro = (novaOperacao = () => crypto.randomUUID()) =>
  ({ nome: '', codigo: '', canal: 'Email', tipoEvento: 'ReembolsoEfetuado', assuntoTemplate: '', corpoTemplate: '', requestId: novaOperacao() })
export const relacionamentoCadastro = (cliente) => !Number.isInteger(cliente.orderCount) || cliente.orderCount < 0 ? 'Histórico não informado' : cliente.orderCount === 0 ? 'Sem pedido' : 'Cliente'

export function corpoCliente(dados, empresaId) {
  if (dados.id && (!Number.isInteger(dados.revisao) || dados.revisao < 0)) throw new Error('Reabra o cadastro para conferir a versão antes de salvar.')
  return { ...campos(dados, ['nome', 'apt', 'endereco', 'telefone', 'email', 'documento', 'observacoes', 'nomeFantasia', 'inscricaoEstadual']), telefone: telefoneParaApi(dados.telefone), documento: documentoParaApi(dados.documento), empresaId,
    ...(dados.id ? { id: dados.id, revisao: dados.revisao } : {}), pessoaJuridica: dados.tipoPessoa === 'juridica', origem: 'console' }
}
// #4168: o que o envio grava. A API apaga os dados de empresa de quem não é empresa e tira a pontuação do telefone (Telefone.cs).
function comoGrava(dados) {
  const corpo = corpoCliente(dados)
  delete corpo.revisao
  corpo.telefone = corpo.telefone?.replace(/[\s()./-]/g, '')
  if (!corpo.pessoaJuridica) { delete corpo.nomeFantasia; delete corpo.inscricaoEstadual }
  return JSON.stringify(corpo)
}
export const mesmoCadastroGravado = (um, outro) => comoGrava(um) === comoGrava(outro)
export const CAMPOS_CLIENTE = { nome: 'Nome', tipoPessoa: 'Tipo de pessoa', telefone: 'Telefone', email: 'E-mail', documento: 'Documento', nomeFantasia: 'Nome fantasia', inscricaoEstadual: 'Inscrição estadual', endereco: 'Endereço', apt: 'Complemento', observacoes: 'Observações' }
export function reconferirCadastroCliente(editor, atual) {
  if (!editor.dados.id || atual?.id !== editor.dados.id || !Number.isInteger(atual.revisao) || atual.revisao < 0)
    throw new Error('Não foi possível conferir a versão deste cadastro. Tente carregar novamente.')
  const alterados = Object.keys(CAMPOS_CLIENTE).filter(campo => texto(editor.dados[campo]) !== texto(editor.inicial[campo]))
  return { ...editor, inicial: atual, dados: { ...atual, ...Object.fromEntries(alterados.map(campo => [campo, editor.dados[campo]])) }, conflito: false, reconferido: true }
}
export function corpoFornecedor(dados, empresaId) {
  return { ...campos(dados, ['nome', 'documento', 'email', 'telefone', 'contato', 'categoria', 'tipo', 'siteUrl', 'pedidoMinimo', 'fretePadrao', 'observacoes']), telefone: telefoneParaApi(dados.telefone), documento: documentoParaApi(dados.documento),
    empresaId, ...(dados.id ? { fornecedorId: dados.id } : {}), leadTimeEstimadoDias: dados.leadTimeEstimadoDias === '' ? null : dados.leadTimeEstimadoDias ?? null, origem: 'console' }
}
export function corpoProduto(dados, empresaId) {
  return { ...campos(dados, ['nome', 'descricaoBase', 'marca', 'skuBase', 'codigoBarras', 'atributosJson', 'observacaoInterna']), empresaId,
    produtoId: dados.produtoId ?? dados.id, categoriaId: dados.categoriaId, subcategoriaId: dados.subcategoriaId ?? null,
    tipo: dados.tipo ?? 'Alimento', status: dados.status ?? 'Inativo', controlaValidade: dados.controlaValidade === true,
    dimensoes: dados.dimensoes ?? null, custoReferencia: dados.custoReferencia ?? null, precoReferencia: dados.precoReferencia ?? null,
    margemEstimada: dados.margemEstimada ?? null, tipoEmbalagem: dados.tipoEmbalagem ?? 'Avulso',
    // O contrato interpreta coleções não nulas como substituição integral. Cadastro não recria IDs com estoque.
    caracteristicas: null, embalagens: null, variacoes: null }
}

// #2457 (U2): a tela mostra "(11) 98225-4398"; a API recebe só os dígitos, como recebia antes da máscara. O DDI
// nunca é inventado: um telefone gravado sem "+" volta sem "+" (revisão da #2460). Com "+", segue E.164.
// Número de outro país (DDI que não é 55) fica como foi digitado; o que não parece telefone vai cru e a API diz o motivo.
const BRASIL_COM_DDI = /^55\d{10,11}$/
// #2734: a máscara e a validação leem o telefone do mesmo jeito, para a tela não recusar o que ela mesma deixou
// digitar. `deFora`: tem "+" antes do número e o DDI não é 55. `nacional`: os dígitos do Brasil, já sem o DDI.
// #4133: o "+" vale também depois de um parêntese ou de um caractere invisível colado junto: "(+51) 987 654 321".
// O zero antes do DDD ("011 ...") e o 55 não fazem parte do número: a mesma leitura da API (`TelefoneE164.NacionalBr`).
export const semZeroNemDdi = (digitos) => digitos.replace(/^0/, '').replace(/^55(?=\d{10,11}$)/, '')
export function partesDoTelefone(valor) {
  const bruto = String(valor ?? '').trim()
  const digitos = bruto.replace(/\D/g, '')
  const comMais = /^\D*\+/.test(bruto)
  const deFora = comMais && !digitos.startsWith('55')
  // O texto que já está na máscara "(DD)" não tem DDI. Sem isto, um dígito a mais num telefone de DDD 55
  // parecia "55 + número" e a tela trocava o DDD de quem estava digitando.
  const comDdi = !deFora && (comMais || (!bruto.startsWith('(') && BRASIL_COM_DDI.test(digitos)))
  return { bruto, digitos, deFora, nacional: comDdi ? digitos.slice(2) : digitos }
}
export function telefoneNaTela(valor) {
  const { bruto, digitos, deFora, nacional } = partesDoTelefone(valor)
  if (!digitos) return bruto.startsWith('+') ? bruto : ''
  if (deFora || !nacional) return bruto
  return nacional.length > 11 ? bruto : mascaraTelefone(nacional)
}
// #4133: o número copiado do WhatsApp traz caractere invisível e hífen de outro tipo, que a API não tira (Telefone.cs).
export const telefoneLimpo = (valor) => String(valor ?? '').replace(/\p{Cf}/gu, '').replace(/\p{Pd}/gu, '-').trim()
export function telefoneParaApi(valor) {
  const bruto = telefoneLimpo(valor)
  if (!bruto) return null
  const digitos = bruto.replace(/\D/g, '')
  if (bruto.startsWith('+')) return `+${digitos}`
  return digitos && /^[\d\s().-]+$/.test(bruto) ? digitos : bruto
}

// #2476 (U2): CPF "123.456.789-00" e CNPJ "12.345.678/0001-99" na tela. Só com 11 ou 14 dígitos, os que a API
// já normaliza (`Cnpj.TryFrom`): RG ou passaporte gravado (com letra, ou numérico de outro tamanho) fica como foi
// escrito e volta à API igual, para salvar outro campo não regravar o documento.
const SO_NUMERO_DE_DOCUMENTO = /^[\d\s./-]+$/
const juntarPartes = (partes, separadores) => partes.filter(Boolean).map((parte, i) => (i ? separadores[i - 1] : '') + parte).join('')
export function documentoNaTela(valor) {
  const bruto = String(valor ?? '').trim()
  const d = bruto.replace(/\D/g, '')
  if (!SO_NUMERO_DE_DOCUMENTO.test(bruto) || (d.length !== 11 && d.length !== 14)) return bruto
  if (d.length === 11) return juntarPartes([d.slice(0, 3), d.slice(3, 6), d.slice(6, 9), d.slice(9)], ['.', '.', '-'])
  return juntarPartes([d.slice(0, 2), d.slice(2, 5), d.slice(5, 8), d.slice(8, 12), d.slice(12)], ['.', '.', '/', '-'])
}
export function documentoParaApi(valor) {
  const bruto = String(valor ?? '').trim()
  const d = bruto.replace(/\D/g, '')
  if (!bruto || (!d && SO_NUMERO_DE_DOCUMENTO.test(bruto))) return null
  return SO_NUMERO_DE_DOCUMENTO.test(bruto) && (d.length === 11 || d.length === 14) ? d : bruto
}

// #2476 (U6): a pílula é só do estado que pede ação (Pilula.module.css): o contato sem cadastro e quem
// ainda não comprou. Ativo, Inativo e Cliente são texto.
export const emAtividadeCadastro = (item) => item.ativo !== false && item.status !== 'Inativo' && item.status !== 1
// #2495 (S2, I1): inativar e reativar pelo editor. Só cliente e fornecedor usam DELETE e /reativar; produto tem
// a Situação no formulário e conta bancária a caixa Conta ativa.
const SINGULAR_ATIVIDADE = { clientes: 'cliente', fornecedores: 'fornecedor' }
export const temAtividadeNoEditor = (tela, dados) => Boolean(SINGULAR_ATIVIDADE[tela] && dados?.id)
export function confirmacaoDeAtividade(tela, item) {
  const ativar = !emAtividadeCadastro(item)
  const nome = item.nome || `este ${SINGULAR_ATIVIDADE[tela]}`
  const verbo = ativar ? 'Reativar' : 'Inativar'
  return {
    ativar,
    titulo: `${verbo} ${nome}?`,
    texto: ativar ? `${nome} volta para a lista de ativos.`
      : `${nome} deixa de aparecer entre os ativos. O histórico e os pedidos ficam guardados, e dá para reativar depois.`,
    botao: `${verbo} ${SINGULAR_ATIVIDADE[tela]}`,
    sucesso: `${item.nome ? `O cadastro de ${item.nome}` : 'O cadastro'} foi ${ativar ? 'reativado' : 'inativado'}.`,
  }
}
// A API responde sem acento e o 403 chega sem corpo: a frase diz o que fazer.
export function mensagemDeAtividade(tela, ativar, erro) {
  const oQue = `O ${SINGULAR_ATIVIDADE[tela]} não foi ${ativar ? 'reativado' : 'inativado'}.`
  if (tela === 'fornecedores' && !ativar && /pedido aberto/i.test(erro?.message ?? ''))
    return falhaDeEscrita(oQue, { status: erro.status, message: 'Este fornecedor tem pedido de compra aberto ou em trânsito. Conclua ou cancele o pedido antes de inativar.' })
  return falhaDeEscrita(oQue, erro)
}
// #2849: os dados de contato da ficha em leitura. Telefone, e-mail e documento aparecem sempre (vazio vira
// null e a tela diz "Não informado"); o resto só entra preenchido. Com endereço na lista do cadastro, o
// campo plano não aparece: seriam dois endereços para a mesma pessoa (#2776).
export function dadosDeContato(dados) {
  const texto = valor => String(valor ?? '').trim() || null
  const juridica = dados.tipoPessoa === 'juridica'
  const temLista = (dados.detalhe?.enderecos ?? []).length > 0
  const endereco = temLista ? null : [texto(dados.endereco), texto(dados.apt)].filter(Boolean).join(', ') || null
  return [
    { rotulo: 'Telefone', valor: texto(dados.telefone) && telefoneNaTela(dados.telefone) },
    { rotulo: 'E-mail', valor: texto(dados.email) },
    { rotulo: juridica ? 'CNPJ' : 'CPF ou documento', valor: texto(dados.documento) && documentoNaTela(dados.documento) },
    ...[
      { rotulo: 'Nome fantasia', valor: juridica ? texto(dados.nomeFantasia) : null },
      { rotulo: 'Inscrição estadual', valor: juridica ? texto(dados.inscricaoEstadual) : null },
      { rotulo: 'Endereço', valor: endereco },
      { rotulo: 'Observações', valor: texto(dados.observacoes) },
    ].filter(dado => dado.valor),
  ]
}
export function situacaoDaLinha(tela, item, soLeads) {
  if (soLeads) return { texto: 'Sem cadastro', tom: 'aviso' }
  if (!emAtividadeCadastro(item)) return { texto: 'Inativo', tom: null }
  if (tela !== 'clientes') return { texto: 'Ativo', tom: null }
  const relacao = relacionamentoCadastro(item)
  return relacao === 'Sem pedido' ? { texto: relacao, rotulo: 'Sem pedido ainda', tom: 'marca', titulo: 'Pessoa cadastrada que ainda não fez nenhum pedido.' } : { texto: relacao, tom: null }
}

// #2476 (A4): um tamanho de página para o pedido à API e para o "Próxima" das listas.
export const TAMANHO_PAGINA_CADASTRO = 20
export const temProximaPagina = (pagina, total) => pagina * TAMANHO_PAGINA_CADASTRO < total

// #2495 (S1, I6): ordens que a API aceita em cada lista (Cliente/Fornecedor/ProdutoRepository). A primeira, de
// valor vazio, é a padrão da rota e não manda `sort`: a lista abre como sempre abriu. "Último pedido" só no
// crescente, porque o Postgres põe NULL primeiro no DESC e a lista abriria com quem nunca comprou.
const NOME_AZ = { valor: 'nome-az', rotulo: 'Nome (A a Z)', sort: 'nome', order: 'asc' }
const NOME_ZA = { valor: 'nome-za', rotulo: 'Nome (Z a A)', sort: 'nome', order: 'desc' }
const MAIS_ANTIGOS = { valor: 'antigos', rotulo: 'Cadastrados primeiro', sort: 'criadoem', order: 'asc' }
export const ORDENS_CADASTRO = {
  clientes: [
    { valor: '', rotulo: 'Nome (A a Z)', sort: 'nome', order: 'asc' }, NOME_ZA,
    { valor: 'recentes', rotulo: 'Mais recentes', sort: 'criadoem', order: 'desc' }, MAIS_ANTIGOS,
    { valor: 'mais-pedidos', rotulo: 'Mais pedidos', sort: 'ordercount', order: 'desc' },
    { valor: 'sem-comprar', rotulo: 'Sem comprar há mais tempo', sort: 'lastorderat', order: 'asc' },
  ],
  fornecedores: [{ valor: '', rotulo: 'Mais recentes', sort: 'criadoem', order: 'desc' }, MAIS_ANTIGOS, NOME_AZ, NOME_ZA],
  produtos: [
    { valor: '', rotulo: 'Mais recentes', sort: 'criadoem', order: 'desc' }, MAIS_ANTIGOS,
    { valor: 'alterados', rotulo: 'Alterados há pouco', sort: 'alteradoem', order: 'desc' }, NOME_AZ, NOME_ZA,
    // #3303: ordens que dependem das vendas; o servidor calcula com a mesma regra da faixa.
    { valor: 'maior-receita', rotulo: 'Maior receita (90 dias)', sort: 'receita90', order: 'desc' },
    { valor: 'sem-vender', rotulo: 'Sem vender há mais tempo', sort: 'semvender', order: 'asc' },
  ],
}
// #3303: os contadores da faixa que filtram a lista de produtos (valor = sinal da API) e como a tela os diz.
export const ATENCAO_DE_PRODUTOS = { Parado: 'parados', NuncaVendeu: 'que nunca venderam', AbaixoDaTabela: 'vendidos abaixo da tabela', SemCusto: 'sem custo' }
const ORDENS_POR_VENDAS = ['receita90', 'semvender']
// A rota das vendas é de Operador: sem ela, as ordens por vendas somem da escolha (e uma guardada vira a padrão).
export const ordemPorVendas = (tela, valor) => ORDENS_POR_VENDAS.includes(ordemEscolhida(tela, valor)?.sort)
export const ordensDaTela = (tela, comVendas) => (comVendas ? ORDENS_CADASTRO[tela] : ORDENS_CADASTRO[tela]?.filter(o => !ORDENS_POR_VENDAS.includes(o.sort)))
export const listaPorVendas = (tela, ordem, atencao) => tela === 'produtos' && (Boolean(ATENCAO_DE_PRODUTOS[atencao]) || ORDENS_POR_VENDAS.includes(ordemEscolhida(tela, ordem)?.sort))
const ordemEscolhida = (tela, valor) => ORDENS_CADASTRO[tela]?.find((o) => o.valor === valor) ?? ORDENS_CADASTRO[tela]?.[0] ?? null
export function parametrosDaOrdem(tela, valor) {
  const ordem = ordemEscolhida(tela, valor)
  return ordem?.valor ? { sort: ordem.sort, order: ordem.order } : {}
}
// Cabeçalho Nome: o estado para `aria-sort` e a ordem do próximo clique (A a Z, depois Z a A).
export function sortDoNome(tela, valor) {
  const ordem = ordemEscolhida(tela, valor)
  return ordem?.sort !== 'nome' ? 'none' : ordem.order === 'desc' ? 'descending' : 'ascending'
}
export function ordemDoCabecalhoNome(tela, valor) {
  const az = ORDENS_CADASTRO[tela]?.find((o) => o.sort === 'nome' && o.order === 'asc')?.valor
  const za = ORDENS_CADASTRO[tela]?.find((o) => o.sort === 'nome' && o.order === 'desc')?.valor
  return sortDoNome(tela, valor) === 'ascending' ? za : az
}

// #2457 (U3): o limite de cada coluna vira erro no próprio campo, com o tamanho atual. `maxLength` cortava o
// texto colado sem avisar (direção visual, seção 2). Fornecedor: e-mail com 150, o tamanho da coluna (B2).
// #2734 (A11, C-13): a coluna Cliente.Nome tem 150 no servidor (ClienteConfiguration); Ficha e Cadastros usam o mesmo número.
export const LIMITE_DO_NOME_DO_CLIENTE = 150
const LIMITES_CADASTRO = {
  clientes: { nome: LIMITE_DO_NOME_DO_CLIENTE, telefone: 32, email: 255, documento: 30, nomeFantasia: 150, inscricaoEstadual: 20, endereco: 255, apt: 32 },
  fornecedores: { nome: 150, contato: 150, telefone: 20, email: 150, documento: 30, categoria: 120, tipo: 60, siteUrl: 255, pedidoMinimo: 120, fretePadrao: 120 },
  produtos: { nome: 180 },
  bancos: { nome: 150 },
}
// #2495 (S3, I2): GET /api/categorias devolve as raízes com as filhas de um nível. O produto oferece só as filhas
// da categoria escolhida; sem filhas, o seletor some.
export const categoriasRaiz = (categorias) => (categorias ?? []).filter(c => !c.categoriaPaiId).map(c => ({ valor: c.id, rotulo: c.nome }))
export function subcategoriasDe(categorias, categoriaId) {
  const filhas = (categorias ?? []).find(c => c.id === categoriaId)?.subCategorias ?? []
  return filhas.length ? [{ valor: '', rotulo: 'Sem subcategoria' }, ...filhas.map(s => ({ valor: s.id, rotulo: s.nome }))] : []
}
export const OBRIGATORIOS_CADASTRO = { clientes: ['nome'], fornecedores: ['nome'], produtos: ['nome', 'categoriaId'], bancos: ['nome'] }
// #3152: o Salvar de um cadastro novo e vazio diz o que falta, não só "preencha". Nome do campo como a pessoa lê.
const CAMPO_OBRIGATORIO = { nome: 'o nome', categoriaId: 'a categoria' }
export function motivoDoCadastroVazio(tela) {
  const faltam = (OBRIGATORIOS_CADASTRO[tela] ?? []).map(c => CAMPO_OBRIGATORIO[c]).filter(Boolean)
  if (faltam.length === 0) return 'Preencha o cadastro para salvar.'
  return `Informe ${faltam.length === 1 ? faltam[0] : `${faltam.slice(0, -1).join(', ')} e ${faltam.at(-1)}`} para salvar.`
}
export function errosDoFormularioCadastro(tela, dados) {
  const erros = {}
  for (const [campo, limite] of Object.entries(LIMITES_CADASTRO[tela] ?? {})) {
    const tamanho = String(dados[campo] ?? '').trim().length
    if (tamanho > limite) erros[campo] = `Use até ${limite} caracteres. Agora tem ${tamanho}.`
  }
  if (!String(dados.nome ?? '').trim()) erros.nome = 'Informe o nome.'
  if (tela === 'produtos' && !dados.categoriaId) erros.categoriaId = 'Escolha uma categoria.'
  if (tela === 'produtos' && dados.id && dados.status === 'Ativo' && !(dados.precoReferencia > 0)) erros.precoReferencia = 'Informe o preço para ativar o produto.'
  return erros
}

// #2679 (K1): leitura falha é estado próprio. Sem ler a lista, a tela não afirma vazio nem conta zero.
// A aba "Sem cadastro" lista conversas já carregadas, não a API de cadastros.
export const leituraDaLista = ({ carregando, erro } = {}, soLeads = false) =>
  soLeads ? 'pronta' : carregando ? 'carregando' : erro ? 'falhou' : 'pronta'

// #2457 (U5): textos de cada lista. Conta bancária não tem telefone nem documento para buscar.
export const TEXTOS_CADASTRO = {
  clientes: { busca: 'Nome, telefone ou documento', novo: 'Novo cliente', itens: 'cadastros', semItens: 'Nenhuma pessoa cadastrada', vazio: 'Cadastre a primeira pessoa ou traga um contato do Atendimento.' },
  produtos: { busca: 'Nome, marca, código ou SKU', novo: 'Novo produto', itens: 'produtos', semItens: 'Nenhum produto cadastrado', vazio: 'Cadastre o primeiro produto para usar no cardápio e no estoque.' },
  fornecedores: { busca: 'Nome, telefone ou documento', novo: 'Novo fornecedor', itens: 'fornecedores', semItens: 'Nenhum fornecedor cadastrado', vazio: 'Cadastre o primeiro fornecedor para registrar compras.' },
  bancos: { busca: 'Nome ou instituição', novo: 'Nova conta', itens: 'contas', semItens: 'Nenhuma conta cadastrada', vazio: 'Cadastre a conta que recebe os pagamentos da loja.' },
}

export const TITULOS_CADASTROS = { clientes: 'Clientes', produtos: 'Produtos', categorias: 'Categorias de produto', fornecedores: 'Fornecedores', bancos: 'Contas bancárias', pagamentos: 'Formas de pagamento', modelos: 'Modelos' }
export const NOMES_CANAIS_MODELO = { Email: 'E-mail', Sms: 'SMS', WhatsApp: 'WhatsApp', 1: 'E-mail', 2: 'SMS', 3: 'WhatsApp' }
export const EVENTOS_MODELO = [
  ['ReembolsoEfetuado', 'Reembolso efetuado'], ['CampanhaMarketing', 'Campanha'],
  ['ProdutoVencendo', 'Produto próximo do vencimento'], ['AlertaEstoqueCritico', 'Estoque crítico'], ['ContaPagarVencendo', 'Conta a pagar vencendo'],
  ['ContaReceberVencendo', 'Conta a receber vencendo'],
].map(([valor, rotulo]) => ({ valor, rotulo }))
