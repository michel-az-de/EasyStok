// #2921: rascunho do "Novo pedido" na janela, um por cliente. Mesmo padrão de `rascunhosDaSessao.js`: sessionStorage,
// chave por empresa e usuário (rascunho de uma conta nunca aparece na outra), some com a aba, no "Sair"
// (`esquecerRascunhos` apaga tudo que começa com `easystok.rascunhos`) e ao Registrar. A conversa por baixo é detalhe
// interno: a chave é o `clienteId`.
const PREFIXO = 'easystok.rascunhos.pedido'

const chaveDe = (sessao) => `${PREFIXO}:${sessao?.empresa?.id ?? '-'}:${sessao?.usuario?.id ?? '-'}`

const lerTodos = (sessao) => {
  try {
    const salvo = JSON.parse(sessionStorage.getItem(chaveDe(sessao)) ?? '{}')
    return salvo && typeof salvo === 'object' && !Array.isArray(salvo) ? salvo : {}
  } catch { return {} }
}

const gravarTodos = (sessao, todos) => {
  try {
    if (Object.keys(todos).length === 0) sessionStorage.removeItem(chaveDe(sessao))
    else sessionStorage.setItem(chaveDe(sessao), JSON.stringify(todos))
    return true
  } catch { return false }
}

// #3537 F11: a montagem sem cliente é a única que guarda escolhas (janela, pagamento, troco) sem itens: `semItens` só vale
// na chave dela, e quem lê sem a opção (o rótulo "Continuar pedido") nunca a enxerga.
const CHAVE_SEM_CLIENTE = 'sem-cliente'
const comEscolhas = (r) => Boolean(r?.janela || r?.meio || r?.trocoPara > 0)
// #3537 F12: as escolhas feitas já com a cliente, antes do primeiro item, ficam na chave `escolhas:<cliente>`, também só com `semItens`.
// #3537 F15: ali o vazio também vale (com `base`): é a escolha desfeita, que a montagem sem cliente não pode trazer de volta.
const vale = (r, clienteId, semItens) => Array.isArray(r?.itens) && (r.itens.length > 0 || (semItens === true && ((clienteId === CHAVE_SEM_CLIENTE && comEscolhas(r)) || (String(clienteId).startsWith('escolhas:') && (comEscolhas(r) || Array.isArray(r.base))))))

export const lerRascunhoDoPedido = (sessao, clienteId, { semItens = false } = {}) => {
  const rascunho = clienteId ? lerTodos(sessao)[clienteId] : null
  return vale(rascunho, clienteId, semItens) ? rascunho : null
}

export const temRascunhoDoPedido = (sessao, clienteId) => lerRascunhoDoPedido(sessao, clienteId) !== null

// Sem itens não há o que guardar: grava vazio apaga.
export function gravarRascunhoDoPedido(sessao, clienteId, rascunho, { semItens = false } = {}) {
  if (!clienteId) return false
  const todos = lerTodos(sessao)
  if (!vale(rascunho, clienteId, semItens)) delete todos[clienteId]
  else todos[clienteId] = rascunho
  return gravarTodos(sessao, todos)
}

export const apagarRascunhoDoPedido = (sessao, clienteId) => gravarRascunhoDoPedido(sessao, clienteId, null)
