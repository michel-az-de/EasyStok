import { useEffect, useRef, useState } from 'react'
import * as api from '../infra/api/cadastrosApi'
import { contextoVisualEsquecidoAoSair, mesmoCadastroGravado } from '../dominio/cadastros'
import { colherPaginas } from './colherPaginas'
export { sugerirEnderecos } from '../infra/api/cadastrosApi'
export { adicionarEnderecoCliente, adicionarNotaCadastro, adicionarTagCadastro, adicionarTelefoneCliente, alternarAtividadeCadastro, obterRelacionamentoCliente, removerTagCadastro, removerEnderecoCliente, removerTelefoneCliente, atualizarCategoriaCadastro, buscarClientesParecidos, contextoCadastro, criarCategoriaCadastro, excluirCategoriaCadastro, obterCadastro, listarCategoriasCadastro, salvarCadastro, ativarMetodoCadastro, previaModeloCadastro, variaveisDoModeloCadastro, aprovarModeloCadastro, definirEtiquetaPadrao, duplicarEtiquetaCadastro, editarEtiquetaCadastro } from '../infra/api/cadastrosApi'

// #4168: a edição salva sem resposta volta com 409 na repetição, e a "outra edição" é a da própria pessoa. Relê: se já
// está como na tela, é a salva; se está como no envio sem resposta, o que mudou depois vai por cima.
// A releitura que cai leva `enviados` junto: o envio recusado agora não vira o "sem resposta" da próxima repetição.
export async function repetirEdicaoDoCliente(dados, enviados, contexto) {
  try {
    return await api.salvarCadastro('clientes', dados, contexto)
  } catch (e) {
    // `CONCURRENCY_CONFLICT`: o primeiro envio ainda gravava quando a repetição chegou.
    if (!['CLIENTE_ALTERADO', 'CONCURRENCY_CONFLICT'].includes(e.codigo)) throw e
    const lido = await api.obterCadastro('clientes', dados.id, contexto).catch((falha) => { throw Object.assign(falha, { enviados }) })
    if (mesmoCadastroGravado(dados, lido)) return lido
    if (mesmoCadastroGravado(enviados, lido)) return api.salvarCadastro('clientes', { ...dados, revisao: lido.revisao }, contexto)
    throw e
  }
}

// Preferências visuais da visita, sem entidades nem dados para persistir. Não contam como formulário sujo.
const contextosVisuais = new Map()
export function useContextoVisualCadastro(chave, identidade, inicial) {
  const escopo = `${identidade}:${chave}`
  const [valor, definir] = useState(() => contextosVisuais.get(escopo)?.valor ?? inicial)
  return [valor, proximo => {
    contextosVisuais.set(escopo, { chave, valor: proximo })
    if (contextosVisuais.size > 100) contextosVisuais.delete(contextosVisuais.keys().next().value)
    definir(proximo)
  }]
}

// #2870: quem sai do módulo Cadastros volta para listas limpas. Chamado na troca de rota, depois que a tela saiu.
export function useEsquecerCadastrosAoSair(moduloId) {
  const anterior = useRef(moduloId)
  useEffect(() => {
    if (anterior.current === 'cadastros' && moduloId !== 'cadastros') {
      for (const [escopo, { chave }] of contextosVisuais) if (contextoVisualEsquecidoAoSair(chave)) contextosVisuais.delete(escopo)
    }
    anterior.current = moduloId
  }, [moduloId])
}

// #2495 (S4): a árvore de categorias de produto. Ao recarregar, a lista atual fica na tela até a nova chegar.
export function useCategoriasCadastro(contexto) {
  const [resultado, definir] = useState({ itens: [], carregando: true, erro: null, revisao: 0 })
  const { empresaId, identidade } = contexto
  const { revisao } = resultado
  useEffect(() => {
    const abortar = new AbortController()
    api.listarCategoriasCadastro({ empresaId, identidade }, abortar.signal).then(
      itens => { if (!abortar.signal.aborted) definir(r => ({ ...r, itens: itens ?? [], carregando: false, erro: null })) },
      e => { if (!abortar.signal.aborted) definir(r => ({ ...r, carregando: false, erro: e.message })) },
    )
    return () => abortar.abort()
  }, [empresaId, identidade, revisao])
  return { ...resultado, recarregar: () => definir(r => ({ ...r, carregando: true, erro: null, revisao: r.revisao + 1 })) }
}

// #2734: relacionamento do cliente no editor (notas, tags, bloqueio e conversas do dossiê). Sem cliente, não lê.
// Reler mantém o que está na tela; a releitura que falha depois de uma gravação confirmada não apaga a lista local nem vira
// alerta. #4124: sem resposta, `conferir` relê e, se também falhar, `desatualizado` traz o erro até uma leitura chegar.
export function useRelacionamentoCliente(clienteId, contexto) {
  const { empresaId, identidade } = contexto
  const chave = `${clienteId}:${empresaId}:${identidade}`
  const [estado, definir] = useState({ chave: null, dados: null, erro: null, lida: -1 })
  const [revisao, reler] = useState(0)
  // #4124: a gravação sem resposta deixa estas notas em dúvida até uma releitura valer. Guarda a chave: a dúvida é desta pessoa.
  const [duvida, duvidar] = useState(null)
  useEffect(() => {
    if (!clienteId) return undefined
    const abortar = new AbortController()
    api.obterRelacionamentoCliente(clienteId, { empresaId, identidade }, abortar.signal).then(
      dados => { if (abortar.signal.aborted) return; duvidar(null); definir({ chave, dados, erro: null, lida: revisao }) },
      e => { if (!abortar.signal.aborted) definir(atual => ({ chave, dados: atual.chave === chave ? atual.dados : null, erro: e, lida: revisao })) },
    )
    return () => abortar.abort()
  }, [chave, clienteId, empresaId, identidade, revisao])
  const atual = estado.chave === chave
  const dados = atual ? estado.dados : null
  const lida = atual && estado.lida === revisao
  const emDuvida = Boolean(dados) && duvida === chave
  return {
    dados, carregando: Boolean(clienteId) && !lida, erro: lida && !dados ? estado.erro : null,
    conferindo: emDuvida && !lida, desatualizado: emDuvida && lida ? estado.erro : null,
    recarregar: () => reler(r => r + 1),
    conferir: () => { duvidar(chave); reler(r => r + 1) },
    aplicar: mudanca => definir(a => (a.chave === chave && a.dados ? { ...a, dados: mudanca(a.dados) } : a)),
  }
}

// #4133: quem salvou pode ter saído da tela e voltado antes da resposta. A lista que está à vista é outra, e também relê.
const releituras = new EventTarget()
export const relerListas = (tela) => releituras.dispatchEvent(new Event(tela))
export function useListaCadastros(tela, filtros, contexto, habilitada = true) {
  const [resultado, definir] = useState({ itens: [], total: 0, carregando: true, erro: null })
  const [revisao, reler] = useState(0)
  const { busca, pagina, filtro, relacionamento, ordem = '', atencao = '' } = filtros
  useEffect(() => {
    const ouvir = () => reler(r => r + 1)
    releituras.addEventListener(tela, ouvir)
    return () => releituras.removeEventListener(tela, ouvir)
  }, [tela])
  useEffect(() => {
    if (!habilitada) { definir({ itens: [], total: 0, carregando: false, erro: null }); return undefined }
    const abortar = new AbortController()
    // #2734 (A12): a lista que está na tela fica até a nova chegar; zerar a cada busca fazia a tabela piscar.
    definir(r => ({ ...r, carregando: true, erro: null, falha: null }))
    const timer = setTimeout(() => api.listarCadastro(tela, { busca, pagina, filtro, relacionamento, ordem, atencao }, contexto, abortar.signal).then(
      r => { if (!abortar.signal.aborted) definir({ ...r, carregando: false, erro: null }) },
      e => { if (!abortar.signal.aborted) definir({ itens: [], total: 0, carregando: false, erro: e.message, falha: e }) },
    ), busca ? 250 : 0)
    return () => { clearTimeout(timer); abortar.abort() }
  }, [tela, busca, pagina, filtro, relacionamento, ordem, atencao, contexto.empresaId, contexto.identidade, revisao, habilitada])
  return { ...resultado, revisao, recarregar: () => reler(r => r + 1) }
}

// #3299: o desempenho acompanha a lista de produtos e recarrega com ela (`revisao`). Falha só nos números: a lista segue.
export function useDesempenhoDosProdutos(contexto, revisao, habilitado = true) {
  // O número guardado é da empresa em `chave`: trocar de empresa nunca mostra o da anterior, nem quando a nova falha.
  const chave = `${contexto.empresaId ?? ''}|${contexto.identidade ?? ''}`
  const [resultado, definir] = useState({ chave, desempenho: null, carregando: habilitado, erro: null })
  const [tentativa, tentar] = useState(0)
  useEffect(() => {
    if (!habilitado) return undefined
    const abortar = new AbortController()
    definir(r => ({ chave, desempenho: r.chave === chave ? r.desempenho : null, carregando: true, erro: null }))
    api.obterDesempenhoDosProdutos(contexto, abortar.signal).then(
      desempenho => { if (!abortar.signal.aborted) definir({ chave, desempenho, carregando: false, erro: null }) },
      e => { if (!abortar.signal.aborted) definir(r => ({ chave, desempenho: r.chave === chave ? r.desempenho : null, carregando: false, erro: e.message || 'Os números dos produtos não carregaram.' })) },
    )
    return () => abortar.abort()
  }, [chave, revisao, tentativa, habilitado])
  const daEmpresa = resultado.chave === chave
  return { desempenho: daEmpresa ? resultado.desempenho : null, carregando: daEmpresa ? resultado.carregando : habilitado, erro: daEmpresa ? resultado.erro : null, tentar: () => tentar(n => n + 1) }
}

// #3627: todos os cadastros do filtro da tela (sem a página), para a planilha do Excel.
export const todosOsCadastros = (tela, filtros, contexto) =>
  colherPaginas((pagina, tamanhoPagina) => api.listarCadastro(tela, { ...filtros, pagina, tamanhoPagina }, contexto))
