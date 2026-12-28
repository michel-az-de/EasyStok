import { gavetaDoDia } from './caixa'
import { colunaDoStatusKds } from './kds'
import { moeda } from './formato'
import { variacaoDoVendido } from './pedidosCadastro'
import { naFilaPrecisaDeVoce } from './grupoDaFila.js'

// Contagens da leitura atual. Não interpreta SLA sem o expediente da loja.
// #4068: a mesma regra da fila; `hubApi` completa com pedido e mensagens só quem a lista não decide.
const precisaDeResposta = (c) => naFilaPrecisaDeVoce(c.conversa, Date.now())
const aguardandoResposta = (dados) => dados.itens.filter(precisaDeResposta).length
// #2055: `colunaDoStatusKds` põe o aprovado pela dona (`aprovado_baba`) em Na fila, como a Cozinha.
const naFila = (dados) => dados.itens.filter((p) => ['aguardando', 'preparando'].includes(colunaDoStatusKds(p.status))).length
const prontos = (dados) => dados.itens.filter((p) => p.status === 'pronto').length
const plural = (n, um, varios, mais = '') => `${n}${mais} ${n === 1 ? um : varios}`

// #2258 (H2/H3): um nome só para o que pede a dona, no cartão, na linha de baixo e no leitor de tela, e
// no número certo ("1 pronto para sair", "6 prontos para sair").
export const ROTULO_PRECISA_DE_VOCE = 'Precisa de você'
export const precisaDeVoce = (n, mais = '') => `${n}${mais} ${n === 1 ? 'precisa' : 'precisam'} de você`
export { plural }

// #3459: o número da linha viva sai à parte, para o cartão mostrar maior; o texto inteiro não muda.
const comNumero = (linha, n, mais = '') => (n ? { ...linha, numero: `${n}${mais}` } : linha)

// #2258 (P1): `href` leva o alerta ao ponto exato do módulo; sem ele o cartão abre o módulo.
// #2677 (H1): os lotes vencidos com saldo estão em Perdas, que lê a mesma fonte (`/perdas/vencidos`); Estoque do
// dia conta outra coisa e mostrava 0 para quem chegava pelo cartão.
export const HASH_LOTES_VENCIDOS = '#/m/producao/perdas'
export const HASH_PRATOS_COM_PENDENCIA = '#/m/cardapio/itens/pendencia'

// #1839 D: a linha viva do cartão de cada módulo. Só módulo com fonte lida tem linha; leitura que
// falhou some do cartão (o contador de cima já avisa). `atencao` pede o olhar da dona.
export function pendenciaDoModulo(id, fontes) {
  const fonte = fontes?.[id === 'cozinha' || id === 'entregas' ? 'pedidos' : id]
  const dados = fonte?.estado === 'erro' ? null : fonte?.dados
  if (!dados) return null
  const mais = dados.parcial ? '+' : ''
  if (id === 'atendimento') {
    const n = aguardandoResposta(dados)
    if (!n && dados.parcial) return null
    return n ? comNumero({ texto: `${plural(n, 'conversa', 'conversas', mais)} ${n === 1 ? 'precisa' : 'precisam'} de você`, atencao: true }, n, mais) : { texto: 'Nenhuma conversa esperando', atencao: false }
  }
  if (id === 'cozinha') {
    const n = naFila(dados)
    if (!n && dados.parcial) return null
    return n ? comNumero({ texto: `${plural(n, 'pedido', 'pedidos', mais)} no preparo`, atencao: true }, n, mais) : { texto: 'Fila de preparo vazia', atencao: false }
  }
  if (id === 'entregas') {
    const n = prontos(dados)
    if (!n && dados.parcial) return null
    return n ? comNumero({ texto: `${plural(n, 'pedido pronto', 'pedidos prontos', mais)} para sair`, atencao: true }, n, mais) : { texto: 'Nada pronto para sair', atencao: false }
  }
  if (id === 'financeiro') {
    if (dados.esquecidoAberto) return { texto: 'Caixa de outro dia aberto', atencao: true }
    // #2078 (B2): a API manda `aberto` também no dia que já fechou; fechado vem primeiro (`caixa.js: linhaDoFluxo`).
    return { texto: dados.fechado ? 'Caixa fechado hoje' : dados.aberto ? 'Caixa aberto' : 'Caixa do dia ainda fechado', atencao: false }
  }
  if (id === 'cardapio' && Array.isArray(dados.itens)) {
    const ativos = dados.itens.filter((item) => !item.arquivado)
    const pendentes = ativos.filter((item) => item.pendencias?.length).length
    if (pendentes) return comNumero({ texto: `${plural(pendentes, 'prato', 'pratos')} com pendência`, atencao: true, href: HASH_PRATOS_COM_PENDENCIA }, pendentes)
    const hoje = ativos.filter((item) => item.hoje).length
    return comNumero({ texto: `${plural(hoje, 'prato', 'pratos')} no cardápio de hoje`, atencao: false }, hoje)
  }
  // #2258 (P1): lotes vencidos são o que a dona precisa tirar do estoque; sem a leitura não há linha.
  if (id === 'producao' && Array.isArray(dados.vencidos)) {
    const n = dados.vencidos.length
    return n ? comNumero({ texto: plural(n, 'lote vencido', 'lotes vencidos'), atencao: true, href: HASH_LOTES_VENCIDOS }, n) : { texto: 'Nenhum lote vencido', atencao: false }
  }
  return null
}

// #3459: rostos da fila do Atendimento, da mesma leitura do número. "Precisa de você" usa a regra do cartão; lead é a
// conversa aberta de quem ainda não tem cadastro (o sentido do Atendimento). Sem nome,
// fica a inicial vazia: o telefone do contato nunca vira rótulo. Falha não mostra rosto velho.
const MAX_ROSTOS = 4
// Identidade em revisão (vínculo com o cadastro não confirmado): sem nome, como no Atendimento; nunca o telefone.
const rosto = (c) => ({ id: c.id, nome: c.vinculoEmRevisao && !c.clienteId ? '' : c.contatoNome || '', foto: c.fotoUrl || null })
// Leitura parcial (mais de 1000 conversas): os totais levam "+", como a linha "N+ conversas".
const fila = (itens, mais) => {
  const resto = itens.length - MAX_ROSTOS
  return { rostos: itens.slice(0, MAX_ROSTOS).map(rosto), total: itens.length, totalTexto: `${itens.length}${mais}`, resto: resto > 0 ? (mais ? `${resto}+` : `+${resto}`) : '' }
}
export function rostosDoAtendimento(fontes) {
  const fonte = fontes?.atendimento
  if (!fonte || fonte.estado === 'erro' || !Array.isArray(fonte.dados?.itens)) return null
  const { itens } = fonte.dados
  const mais = fonte.dados.parcial ? '+' : ''
  const leads = itens.filter((c) => c.situacao !== 'Encerrada' && !c.clienteId).length
  return {
    rotulo: ROTULO_PRECISA_DE_VOCE,
    precisa: fila(itens.filter(precisaDeResposta), mais),
    leads,
    leadsTexto: leads ? `${leads}${mais} ${leads === 1 && !mais ? 'contato' : 'contatos'} sem cadastro` : '',
    parcial: Boolean(fonte.dados.parcial),
  }
}

// #3459: os atalhos Clientes e Pedidos com o número da tela de destino. Clientes: o total da aba Todas e as abas
// "Sem pedido" e "Recompra". Pedidos: o resumo do período Hoje da tela Pedidos (`/api/pedidos/resumo`). Falha ou 403:
// sem número, o cartão volta ao resumo de sempre.
export function resumoDoAtalho(id, fontes) {
  const fonte = fontes?.[id === 'pedidos' ? 'vendas' : id]
  const dados = fonte?.estado === 'erro' ? null : fonte?.dados
  if (!dados) return null
  if (id === 'clientes' && Number.isInteger(dados.total)) {
    const apoio = [Number.isInteger(dados.semPedido) && `${dados.semPedido} sem pedido`, Number.isInteger(dados.recompra) && `${dados.recompra} recompra`].filter(Boolean).join(' · ')
    return { numero: String(dados.total), texto: plural(dados.total, 'cliente', 'clientes'), apoio }
  }
  if (id === 'pedidos' && Number.isInteger(dados.pedidos)) {
    // Resumo rápido: a variação sem o valor de ontem entre parênteses, que fica na faixa da tela Pedidos.
    const variacao = variacaoDoVendido(dados, 'hoje')?.texto.replace(/ \([^)]*\)$/, '')
    const apoio = dados.pedidos ? [`${moeda(dados.vendido ?? 0)} vendidos`, variacao].filter(Boolean).join(' · ') : (variacao ?? '')
    return { numero: String(dados.pedidos), texto: dados.pedidos ? `${plural(dados.pedidos, 'pedido', 'pedidos')} hoje` : 'Nenhum pedido hoje', apoio }
  }
  return null
}

export function indicadoresDoHall(fontes, ids) {
  return ids.map((id) => {
    const fonte = fontes[id === 'cozinha' || id === 'entregas' ? 'pedidos' : id]
    const dados = fonte?.dados
    let valor = null
    let detalhe = ''
    // #1810: o que pede ação e aparece escrito no hall; o detalhe vai só no título do cartão.
    let alerta = null
    let rotulo = null
    if (id === 'atendimento') {
      rotulo = ROTULO_PRECISA_DE_VOCE
      if (dados) valor = aguardandoResposta(dados)
      detalhe = 'Conversas em Aguardando atendimento.'
    } else if (id === 'cozinha') {
      rotulo = 'Em preparo ou na fila'
      if (dados) valor = naFila(dados)
      detalhe = 'Fila de hoje e pendências de ontem.'
    } else if (id === 'entregas') {
      if (dados) valor = prontos(dados)
      rotulo = valor === 1 ? 'Pronto para sair' : 'Prontos para sair'
      detalhe = 'Pedidos prontos na fila de hoje e de ontem.'
    } else {
      // #2078 (B7/E3/D7): o número é o que a tela do Caixa destaca, com o mesmo rótulo: o dinheiro da
      // gaveta (`gavetaDoDia`). O `saldoEsperado` soma Pix e cartão e não é o que ela confere. Sem abrir
      // o caixa ninguém disse quanto havia na gaveta: a tela diz "Em dinheiro", e o Hall também.
      rotulo = dados && !dados.aberto && !dados.fechado ? 'Em dinheiro' : 'Na gaveta (dinheiro)'
      if (Number.isFinite(dados?.saldoEsperado)) valor = gavetaDoDia(dados).naGaveta
      if (dados?.esquecidoAberto) alerta = 'Caixa de outro dia ainda aberto. Confira o fechamento.'
      detalhe = !dados ? '' : dados.esquecidoAberto ? 'Caixa de outro dia ainda aberto. Confira o fechamento.'
        : dados.fechado ? 'Caixa fechado hoje. Dinheiro que ficou na gaveta.'
          : dados.aberto ? 'Dinheiro na gaveta agora. Pix e cartão ficam no Caixa do dia.' : 'Caixa do dia ainda não aberto. Dinheiro que já entrou hoje.'
    }
    const atual = fonte?.estado === 'ok' && valor !== null
    return { id, valor, rotulo, detalhe, alerta, atual, parcial: Boolean(dados?.parcial), estado: fonte?.estado ?? 'carregando', em: fonte?.em, erro: fonte?.erro }
  })
}
