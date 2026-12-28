// Módulos do ERP da Casa da Baba (ADR-0056, plano docs/plan/erp-casa-da-baba/), na
// ordem e com a numeração do plano. O hall (#1447, homologação de 07/10) mostra
// os oito, menos os congelados pela rodada de estabilização (`congelados.js`, #1891);
// cada módulo tem o próprio menu (as `telas`) e o módulo ativo vem da rota, nunca de
// estado guardado (ADR-0046 D1).
//
// Tela de `operacao` é a tela de trabalho de hoje (Balcão, fila da Cozinha,
// painel de Entregas) e abre sem moldura, como sempre abriu. Tela de `ajuste`
// abre dentro da moldura do módulo e monta uma aba da antiga Gestão (`aba`).
// `soApi`: só existe no modo API (no modo demonstração não há o que gravar).
//
// `apoio`: a frase curta ao lado do título, na barra do topo (some onde não cabe).
//
// Módulo sem tela no console aparece "Em breve" e não navega. Quem decide se o
// perfil pode abrir o módulo é a API (M0.3): este catálogo descreve telas,
// e o shell filtra a lista usando a matriz devolvida pelo servidor.

import { moduloCongelado, telaCongelada } from './congelados'
import { podeAjustarEntrega } from './acessoModulos'
import { FUSO } from './formato'

// #2258 (auditoria de UX, dicionário de nomes): um nome por conceito, em constante única. A tela
// inicial é "Início" em todo lugar; as respostas prontas são "Respostas prontas".
export const NOME_INICIO = 'Início'
export const NOME_RESPOSTAS = 'Respostas prontas'
// A tela de regras do Atendimento não pode se chamar "Avisos", como o sino do cabeçalho.
export const NOME_REGRAS_DE_AVISO = 'Regras de aviso'

// #2258 (A2): a ordem dos módulos segue o caminho do pedido e vale na home, na Ajuda, no Menu e na
// Busca. A lista `MODULOS` guarda a numeração do plano (ADR-0056) e não muda; quem lista ordena por aqui.
export const ORDEM_DOS_MODULOS = ['atendimento', 'cozinha', 'entregas', 'cardapio', 'producao', 'financeiro', 'cadastros', 'configuracoes', 'campanhas']
const posicaoNaOrdem = (id) => {
  const posicao = ORDEM_DOS_MODULOS.indexOf(id)
  return posicao < 0 ? ORDEM_DOS_MODULOS.length : posicao
}
export const emOrdemDosModulos = (modulos) => [...modulos].sort((a, b) => posicaoNaOrdem(a.id) - posicaoNaOrdem(b.id))

export const TELA_OPERACAO = 'operacao'
export const TELA_AJUSTE = 'ajuste'

export const MODULOS = [
  {
    numero: 9, id: 'cadastros', nome: 'Cadastros', icone: 'usuarios',
    resumo: 'Leads, clientes e dados da operação',
    telas: [
      { id: 'clientes', rotulo: 'Leads e clientes', apoio: 'Contatos, compras e histórico', tipo: TELA_AJUSTE, aba: 'cadastros-clientes', soApi: true },
      // #2478: todos os pedidos, de qualquer canal e dia; a API libera pela policy de `GET api/pedidos`.
      { id: 'pedidos', rotulo: 'Pedidos', apoio: 'De qualquer canal e de qualquer dia', tipo: TELA_AJUSTE, aba: 'cadastros-pedidos', soApi: true, acao: 'verPedidos' },
      { id: 'produtos', rotulo: 'Produtos', apoio: 'O que a loja compra, produz e vende', tipo: TELA_AJUSTE, aba: 'cadastros-produtos', soApi: true, acao: 'verCadastrosProdutos' },
      // #2495 (S4): a API de categorias não tem policy própria; a tela segue o acesso de produtos.
      // #3393: cadastros e arquivo do Financeiro ficam sob o subtítulo "Ajustes" do menu (mesma rota e aba).
      { id: 'categorias', rotulo: 'Categorias de produto', apoio: 'Como os produtos são agrupados', tipo: TELA_AJUSTE, aba: 'cadastros-categorias', soApi: true, acao: 'verCadastrosProdutos' },
      { id: 'fornecedores', rotulo: 'Fornecedores', apoio: 'De quem a loja compra', tipo: TELA_AJUSTE, aba: 'cadastros-fornecedores', soApi: true, acao: 'verCadastrosFornecedores' },
      { id: 'bancos', rotulo: 'Contas bancárias', apoio: 'Onde o dinheiro da loja fica', tipo: TELA_AJUSTE, aba: 'cadastros-bancos', soApi: true, acao: 'verCadastrosFinanceiros' },
      { id: 'pagamentos', rotulo: 'Formas de pagamento', apoio: 'O que a loja aceita', tipo: TELA_AJUSTE, aba: 'cadastros-pagamentos', soApi: true, acao: 'verCadastrosFinanceiros' },
      { id: 'modelos', rotulo: 'Modelos', apoio: 'Textos, etiquetas e impressos', tipo: TELA_AJUSTE, aba: 'cadastros-modelos', soApi: true },
    ],
  },
  {
    numero: 1, id: 'cardapio', nome: 'Cardápio', icone: 'cardapio',
    resumo: 'Pratos, preços, combos e fotos',
    // M1.1 (#1481): a gestão do cardápio lê e grava no EasyStok; no modo demonstração o
    // cardápio continua no Gerir do balcão.
    telas: [
      // #3154: quem busca a loja online desligada chega aqui, onde a tela diz quem liga.
      { id: 'itens', rotulo: 'Itens do cardápio', apoio: 'Pratos, preços e fotos', tipo: TELA_AJUSTE, aba: 'cardapio', soApi: true, palavras: ['loja online', 'vitrine'] },
      // M1.3 (#1483): as categorias (seções) que o cliente vê.
      { id: 'categorias', rotulo: 'Categorias', apoio: 'A ordem dos pratos no site e no pedido', tipo: TELA_AJUSTE, aba: 'categorias', soApi: true },
      // #3637: a API do acervo é da policy Gerente; o Operador via o link e levava 403.
      { id: 'imagens', rotulo: 'Banco de imagens', apoio: 'Fotos dos pratos e artes da loja', tipo: TELA_AJUSTE, aba: 'acervo', soApi: true, acao: 'editarCardapio' },
    ],
  },
  {
    numero: 2, id: 'producao', nome: 'Produção', icone: 'flask-conical',
    resumo: 'Insumos, fichas técnicas e perdas',
    // M2.1 (#1490): o estoque do dia lê do EasyStok; na demonstração segue a aba da Cozinha.
    telas: [
      { id: 'estoque', rotulo: 'Estoque do dia', apoio: 'O que há pronto para vender', tipo: TELA_AJUSTE, aba: 'estoque-do-dia', soApi: true },
      // M2.2 (#1491): lançar a produção do dia por prato, com as etiquetas.
      { id: 'producao', rotulo: 'Produção do dia', apoio: 'O que a cozinha fez hoje', tipo: TELA_AJUSTE, aba: 'producao-do-dia', soApi: true },
      // M2.3 (#1496): insumos (intermediário e embalagem), com o que comprar.
      { id: 'insumos', rotulo: 'Insumos', apoio: 'Saldo, mínimo e uso nas receitas', tipo: TELA_AJUSTE, aba: 'insumos', soApi: true },
      // M2.4a (#1498): a receita de cada prato, com o custo por porção.
      { id: 'receitas', rotulo: 'Receitas', apoio: 'Ingredientes e custo por porção', tipo: TELA_AJUSTE, aba: 'receitas', soApi: true },
      { id: 'calculadora', rotulo: 'Calculadora', apoio: 'Quanto leva de cada insumo', tipo: TELA_AJUSTE, aba: 'calculadora-producao', soApi: true },
      // M2.5 (#1502): quanto produzir, insumos, faltas e lista de compras.
      { id: 'planejamento', rotulo: 'Planejamento', apoio: 'Quanto produzir e o que comprar', tipo: TELA_AJUSTE, aba: 'planejamento', soApi: true },
      // M2.6 (#1511): perdas com motivo, resumo do período e vencidos sugeridos.
      { id: 'perdas', rotulo: 'Perdas', apoio: 'O que foi descartado e por quê', tipo: TELA_AJUSTE, aba: 'perdas', soApi: true },
    ],
  },
  {
    numero: 3, id: 'atendimento', nome: 'Atendimento', icone: 'conversa',
    resumo: 'Conversas, pedidos e clientes',
    telas: [
      // #3419: o lugar se chama Atendimento (título da aba, link de volta e menu do módulo).
      { id: 'balcao', rotulo: 'Atendimento', tipo: TELA_OPERACAO },
      { id: 'horarios', rotulo: 'Horários e mensagens', apoio: 'Quando a loja atende e o que responde', tipo: TELA_AJUSTE, aba: 'atendimento', soApi: true },
      // #2096: o que chama a dona e o gerente (aparelho, e-mail e sino); mesma permissão do módulo.
      { id: 'avisos', rotulo: NOME_REGRAS_DE_AVISO, apoio: 'O que chama a equipe', tipo: TELA_AJUSTE, aba: 'avisos', soApi: true },
      { id: 'respostas', rotulo: NOME_RESPOSTAS, apoio: 'Textos para usar na conversa', tipo: TELA_AJUSTE, aba: 'respostas' },
    ],
  },
  {
    numero: 4, id: 'cozinha', nome: 'Cozinha', icone: 'cooking-pot',
    resumo: 'Fila de preparo e produção do dia',
    telas: [
      { id: 'fila', rotulo: 'Fila de preparo', tipo: TELA_OPERACAO },
      { id: 'producao', rotulo: 'Produção e cardápio do dia', tipo: TELA_AJUSTE, aba: 'producao', indisponivelNaApi: true },
    ],
  },
  {
    numero: 5, id: 'financeiro', nome: 'Financeiro', icone: 'dollar-sign',
    resumo: 'Caixa, contas a pagar e receber, extrato e relatórios',
    telas: [
      { id: 'caixa', rotulo: 'Caixa do dia', apoio: 'O que entrou e saiu hoje', tipo: TELA_AJUSTE, aba: 'caixa' },
      // #2095 (F17): o Operador abre o Financeiro pelo Caixa do dia, mas a API recusa o gerencial;
      // cada tela pede a ação que a API exige, e quem não tem vê só o Caixa.
      { id: 'visao-geral', rotulo: 'Visão geral', apoio: 'O que vence e o saldo previsto', tipo: TELA_AJUSTE, aba: 'financeiro-resumo', soApi: true, acao: 'verContas' },
      { id: 'pagar', rotulo: 'Contas a pagar', apoio: 'O que a loja deve', tipo: TELA_AJUSTE, aba: 'financeiro-pagar', soApi: true, acao: 'verContasPagar' },
      { id: 'receber', rotulo: 'Contas a receber', apoio: 'O que a loja tem a receber', tipo: TELA_AJUSTE, aba: 'financeiro-receber', soApi: true, acao: 'verContasReceber' },
      { id: 'extrato', rotulo: 'Extrato', apoio: 'Tudo que entrou e saiu', tipo: TELA_AJUSTE, aba: 'financeiro-extrato', soApi: true, acao: 'verContas' },
      { id: 'relatorios', rotulo: 'Relatórios', apoio: 'Fluxo de caixa e pedidos por anúncio', tipo: TELA_AJUSTE, aba: 'financeiro-relatorios', soApi: true, acao: 'verContas' },
      { id: 'categorias', rotulo: 'Categorias financeiras', apoio: 'Como as contas são agrupadas', tipo: TELA_AJUSTE, aba: 'financeiro-categorias', soApi: true, acao: 'verCategoriasFinanceiras', grupo: 'ajustes' },
      { id: 'centros-custo', rotulo: 'Centros de custo', apoio: 'Em que área o dinheiro é gasto', tipo: TELA_AJUSTE, aba: 'financeiro-centros', soApi: true, acao: 'verCentrosCusto', grupo: 'ajustes' },
      // #2813: fechamentos de caixa do aparelho antigo, só leitura (arquivo histórico; o aparelho nunca mais envia fechamento, #2030).
      // A API é da policy Gerente: o Operador abre o Financeiro pelo Caixa do dia e levaria 403, então a tela pede a ação.
      { id: 'fechamentos-legados', rotulo: 'Fechamentos do aparelho', apoio: 'Arquivo do aparelho antigo, só leitura', tipo: TELA_AJUSTE, aba: 'fechamentos-legados', soApi: true, acao: 'verFechamentosLegados', grupo: 'ajustes' },
    ],
  },
  {
    numero: 6, id: 'campanhas', nome: 'Campanhas', icone: 'presente',
    resumo: 'Fidelidade, cupons e promoções',
    telas: [
      { id: 'fidelidade', rotulo: 'Fidelidade e cupons', tipo: TELA_AJUSTE, aba: 'fidelidade', indisponivelNaApi: true },
    ],
  },
  {
    numero: 7, id: 'configuracoes', nome: 'Configurações', icone: 'settings',
    resumo: 'Usuários, canais e integrações da loja',
    telas: [
      { id: 'canais', rotulo: 'Canais', apoio: 'Por onde a loja conversa', tipo: TELA_AJUSTE, aba: 'canais', soApi: true },
      { id: 'integracoes', rotulo: 'Integrações', apoio: 'Serviços ligados à loja', tipo: TELA_AJUSTE, aba: 'integracoes' },
      // #1632: logo da loja e papel padrão dos impressos em HTML da API (só modo API).
      { id: 'impressao', rotulo: 'Impressão', apoio: 'Papel, logo e o que sai sozinho', tipo: TELA_AJUSTE, aba: 'impressao', soApi: true },
      // #1753 (M7.2): quem tem acesso à casa e o histórico de acesso (só modo API, só a dona).
      { id: 'usuarios', rotulo: 'Usuários', apoio: 'Quem tem acesso à loja', tipo: TELA_AJUSTE, aba: 'usuarios', soApi: true },
      { id: 'auditoria', rotulo: 'Histórico de acesso', apoio: 'Quem fez o quê, e quando', tipo: TELA_AJUSTE, aba: 'auditoria', soApi: true },
      // #3717: estado de sincronismo de cada aparelho, só leitura. `GET api/mobile/devices` é da policy Gerente.
      { id: 'aparelhos', rotulo: 'Aparelhos', apoio: 'Celulares e tablets da loja', tipo: TELA_AJUSTE, aba: 'aparelhos', soApi: true, acao: 'verAparelhos' },
    ],
  },
  {
    numero: 8, id: 'entregas', nome: 'Entregas', icone: 'moto',
    resumo: 'Janelas, entregadores e viagens',
    telas: [
      // `curto` é o que cabe na aba do celular; tem de ser o começo do rótulo.
      { id: 'painel', rotulo: 'Painel de entregas', curto: 'Painel', tipo: TELA_OPERACAO },
      { id: 'agenda', rotulo: 'Agenda de encomendas', curto: 'Agenda', tipo: TELA_OPERACAO, soApi: true },
      // #1921: o cadastro de janelas é da policy Admin da API; quem não pode não vê a tela.
      { id: 'janelas', rotulo: 'Janelas de entrega', curto: 'Janelas', apoio: 'Dias, horários e vagas', tipo: TELA_AJUSTE, aba: 'janelas', acao: 'ajustarEntrega' },
    ],
  },
]

export const moduloPorId = (id) => MODULOS.find((m) => m.id === id) ?? null

export const hashDoModulo = (moduloId, telaId) => `#/m/${moduloId}${telaId ? '/' + telaId : ''}`

// Menu do módulo no modo atual: tela só da API some no modo demonstração. Congelado (#1891)
// some nos dois modos: módulo congelado não tem menu (sai do trilho e da Gestão) e tela
// congelada sai do menu do módulo vivo.
// #1921: tela com `acao` só aparece no modo API para quem a matriz libera (`podeNaTela`); sem a matriz
// (`acoes` ausente: demonstração, catálogo do guia) a tela fica.
const verContas = (acoes) => acoes?.visualizarContasPagar === true || acoes?.visualizarContasReceber === true
const PODE_NA_TELA = {
  editarCardapio: (acoes) => acoes?.editarCardapio === true,
  verCadastrosProdutos: (acoes) => acoes?.verCadastrosProdutos === true,
  verCadastrosFornecedores: (acoes) => acoes?.verCadastrosFornecedores === true,
  verCadastrosFinanceiros: (acoes) => acoes?.verCadastrosFinanceiros === true,
  verPedidos: (acoes) => acoes?.verPedidos === true,
  ajustarEntrega: podeAjustarEntrega,
  verContas,
  verContasPagar: (acoes) => acoes?.visualizarContasPagar === true,
  verContasReceber: (acoes) => acoes?.visualizarContasReceber === true,
  // O GET de categorias e de centros exige visualizar contas (a pagar ou a receber); só gerenciar não lista (#2105, achado 8).
  verCategoriasFinanceiras: verContas,
  verCentrosCusto: verContas,
  // #2813: `GET api/mobile/legacy-import/fechamentos` é da policy Gerente e não tem módulo (ModulosConvention). Até o servidor
  // mandar `verFechamentosLegados`, vale a gerência da loja (`controlarLoja`, mesmo nível Gerente).
  // #3717: `GET api/mobile/devices` também é da policy Gerente: mesma regra, até o servidor mandar `verAparelhos`.
  verAparelhos: (acoes) => (acoes?.verAparelhos ?? acoes?.controlarLoja) === true,
  verFechamentosLegados: (acoes) => (acoes?.verFechamentosLegados ?? acoes?.controlarLoja) === true,
}
const podeNaTela = (tela, { fonteApi, acoes }) => !tela.acao || !fonteApi || !acoes || PODE_NA_TELA[tela.acao]?.(acoes) === true
export const telasDoMenu = (modulo, { fonteApi = false, acoes = null } = {}) =>
  moduloCongelado(modulo?.id) ? [] : (modulo?.telas ?? []).filter((t) => (fonteApi || !t.soApi) && !telaCongelada(modulo.id, t.id)
    && podeNaTela(t, { fonteApi, acoes }))

// #3393: o menu lateral em seções; as telas sem grupo vêm primeiro e o grupo só aparece com alguma tela dentro.
const ROTULOS_DE_GRUPO = { ajustes: 'Ajustes' }
export function secoesDoMenu(telas) {
  const soltas = telas.filter((t) => !t.grupo)
  const grupos = [...new Set(telas.filter((t) => t.grupo).map((t) => t.grupo))]
  return [
    ...(soltas.length ? [{ rotulo: null, telas: soltas }] : []),
    ...grupos.map((g) => ({ rotulo: ROTULOS_DE_GRUPO[g] ?? g, telas: telas.filter((t) => t.grupo === g) })),
  ]
}

// Cartões do hall: disponível = tem pelo menos uma tela no modo atual. Módulo congelado
// (#1891) não vira cartão; `MODULOS` segue inteiro para quem precisa do catálogo.
export function modulosDoHall({ fonteApi = false, acoes = null } = {}) {
  return emOrdemDosModulos(MODULOS.filter((modulo) => !moduloCongelado(modulo.id))).map((modulo) => {
    const telas = telasDoMenu(modulo, { fonteApi, acoes })
    const disponivel = telas.length > 0
    return {
      ...modulo,
      telas,
      disponivel,
      href: disponivel ? hashDoModulo(modulo.id) : null,
    }
  })
}

// #2870 (teste da Tatiana, 19/11): Clientes e Pedidos são o trabalho de toda hora do atendimento e moravam só no menu
// de Cadastros. O atalho leva direto à tela, no Início e nos dois trilhos. Aparece só onde a tela aparece: mesmo modo,
// mesma matriz de ações e o módulo liberado para o perfil.
const ATALHOS_DIRETOS = [
  { id: 'clientes', nome: 'Clientes', resumo: 'Ficha, histórico e pedidos', moduloId: 'cadastros', telaId: 'clientes' },
  { id: 'pedidos', nome: 'Pedidos', resumo: 'Todos os pedidos da loja', moduloId: 'cadastros', telaId: 'pedidos' },
]
export function atalhosDiretos({ fonteApi = false, acoes = null, permite = () => true } = {}) {
  return ATALHOS_DIRETOS
    .filter((atalho) => permite(atalho.moduloId)
      && telasDoMenu(moduloPorId(atalho.moduloId), { fonteApi, acoes }).some((tela) => tela.id === atalho.telaId))
    .map((atalho) => ({ ...atalho, modulo: moduloPorId(atalho.moduloId), href: hashDoModulo(atalho.moduloId, atalho.telaId) }))
}
export const ehAtalhoDireto = (moduloId, telaId) => ATALHOS_DIRETOS.some((a) => a.moduloId === moduloId && a.telaId === telaId)

// Busca somente no catálogo de navegação, sem consultar dados de clientes.
const textoDeBusca = (valor) => valor.normalize('NFD').replace(/[\u0300-\u036f]/g, '').toLocaleLowerCase('pt-BR').trim()
// #3154: `palavras` são sinônimos que a tela atende sem mostrar no rótulo.
const textoDaTela = (tela) => [tela.rotulo, ...(tela.palavras ?? [])].join(' ')
export function filtrarModulos(modulos, busca) {
  const termos = textoDeBusca(busca).split(/\s+/).filter(Boolean)
  return modulos.filter((modulo) => {
    const texto = textoDeBusca([modulo.nome, modulo.resumo, ...modulo.telas.map(textoDaTela)].join(' '))
    return termos.every((termo) => texto.includes(termo))
  })
}

// Quem chama entrega apenas os módulos e as telas liberados no modo atual.
export function buscarDestinosDoConsole(modulos, busca) {
  const termos = textoDeBusca(busca).split(/\s+/).filter(Boolean)
  if (!termos.length) return []
  return filtrarModulos(modulos, busca).flatMap((modulo) => {
    const correspondentes = modulo.telas.filter((tela) => {
      const texto = textoDeBusca(`${modulo.nome} ${textoDaTela(tela)}`)
      return termos.every((termo) => texto.includes(termo))
    })
    // Uma busca pelo resumo continua útil, oferecendo as telas daquela área.
    return (correspondentes.length ? correspondentes : modulo.telas)
      .map((tela) => ({ modulo, tela, href: hashDoModulo(modulo.id, tela.id) }))
  })
}

// Título do hall (#2859): o dia da loja por extenso, pelo fuso da loja. Saudação genérica não informa nada.
export function tituloDoHall(agora) {
  const dia = new Date(agora).toLocaleDateString('pt-BR', { weekday: 'long', day: 'numeric', month: 'long', timeZone: FUSO })
  return dia.charAt(0).toUpperCase() + dia.slice(1)
}
