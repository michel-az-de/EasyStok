import { useEffect, useState } from 'react'
import { useAcoes } from './contextos'
import { contextoCadastro, obterCadastro, salvarCadastro } from '../infra/api/cadastrosApi'
import { documentoNaTela, telefoneNaTela } from '../dominio/cadastros'
import { mesclarCadastro, motivoDoCadastroNaoSalvo, opcaoDoCliente } from '../dominio/novoPedido'

// #3537: o cliente do Novo pedido. A busca do combo, o cadastro carregado e o que a tela mudou nele.
const MINIMO_DE_LETRAS = 3
const ESPERA_DA_DIGITACAO_MS = 300

// Só os ativos, pela mesma busca do "Novo pedido" de Pedidos. Resposta de outra digitação não aparece.
export function useBuscaDeClientes(termo) {
  const { buscarClientesParaChamar } = useAcoes()
  const busca = termo.trim()
  const ativa = Boolean(buscarClientesParaChamar) && busca.length >= MINIMO_DE_LETRAS
  const [achados, guardar] = useState({ termo: '', lista: [], erro: null })
  const [tentativa, setTentativa] = useState(0)
  useEffect(() => {
    if (!ativa) return undefined
    let vivo = true
    const espera = setTimeout(() => {
      buscarClientesParaChamar(busca).then(
        (lista) => { if (vivo) guardar({ termo: busca, lista, erro: null }) },
        (e) => { if (vivo) guardar({ termo: busca, lista: [], erro: e.message || 'Não consegui buscar os clientes. Tente de novo.', falha: e }) },
      )
    }, ESPERA_DA_DIGITACAO_MS)
    return () => { vivo = false; clearTimeout(espera) }
  }, [ativa, busca, buscarClientesParaChamar, tentativa])
  const atual = ativa && achados.termo === busca
  return {
    curta: busca.length < MINIMO_DE_LETRAS,
    carregando: ativa && !atual,
    opcoes: atual ? achados.lista.map(opcaoDoCliente) : [],
    erro: atual ? achados.erro : null,
    falha: atual ? achados.falha : null,
    repetir: () => { guardar({ termo: '', lista: [], erro: null }); setTentativa((n) => n + 1) },
    vazia: atual && !achados.erro && achados.lista.length === 0,
  }
}

export const dadosNaTela = (cadastro) => ({
  nome: cadastro?.nome ?? '', telefone: telefoneNaTela(cadastro?.telefone) ?? '',
  email: cadastro?.email ?? '', documento: documentoNaTela(cadastro?.documento) ?? '',
})

// Antes de gerar: relê o detalhe, mescla o que mudou na tela e salva. Falhou (inclusive 409), o pedido não sai.
export async function salvarCadastroDoNovoPedido({ visto, tela, contexto, ler = obterCadastro, salvar = salvarCadastro }) {
  if (!visto) return { ok: true }
  let gravando = false
  try {
    if (!mesclarCadastro({ visto, tela, detalhe: visto })) return { ok: true }
    const dados = mesclarCadastro({ visto, tela, detalhe: await ler('clientes', visto.id, contexto) })
    gravando = true
    await salvar('clientes', dados, contexto)
    return { ok: true, salvo: true }
  } catch (erro) {
    return { erro: motivoDoCadastroNaoSalvo(erro, gravando) }
  }
}

// `visto` é o detalhe lido; `mudancas`, só o digitado. Reler (endereço novo, cadastro salvo) não apaga a digitação.
export function useClienteDoNovoPedido(clienteId) {
  const [lido, guardar] = useState({ visto: null, erro: null })
  const [mudancas, mudar] = useState({})
  const [leitura, reler] = useState(0)
  useEffect(() => {
    if (!clienteId) return undefined
    const controle = new AbortController()
    obterCadastro('clientes', clienteId, contextoCadastro(), controle.signal).then(
      (visto) => { if (!controle.signal.aborted) guardar({ visto, erro: null }) },
      (e) => { if (!controle.signal.aborted) guardar((antes) => ({ visto: antes.visto, erro: e.message || 'Não consegui carregar o cadastro.', falha: e })) },
    )
    return () => controle.abort()
  }, [clienteId, leitura])
  const tela = lido.visto ? { ...dadosNaTela(lido.visto), ...mudancas } : null
  const recarregar = () => reler((n) => n + 1)
  return {
    visto: lido.visto, erro: lido.erro, falha: lido.falha, tela, enderecos: lido.visto?.detalhe?.enderecos ?? [], recarregar,
    mudar: (campo, valor) => mudar((antes) => ({ ...antes, [campo]: valor })),
    salvar: async () => {
      const resposta = await salvarCadastroDoNovoPedido({ visto: lido.visto, tela, contexto: contextoCadastro() })
      if (resposta.salvo) recarregar()
      return resposta
    },
  }
}

// #3537 F6b: o selo segue o `ehCliente` da busca (#3538), que o detalhe não traz. Enquanto a busca não volta, sem selo;
// se ela falha ou não acha o cadastro, vale o que o detalhe diz.
export function useCadastroComSelo(visto) {
  const { buscarClientesParaChamar } = useAcoes()
  const [achado, guardar] = useState({ id: null, ehCliente: undefined })
  const id = visto?.id
  const nome = visto?.nome
  const perguntar = Boolean(buscarClientesParaChamar && id) && typeof visto.ehCliente !== 'boolean'
  useEffect(() => {
    if (!perguntar) return undefined
    let vivo = true
    const responder = (ehCliente) => { if (vivo) guardar({ id, ehCliente }) }
    buscarClientesParaChamar(nome).then((lista) => responder(lista.find((c) => c.id === id)?.ehCliente), () => responder(undefined))
    return () => { vivo = false }
  }, [perguntar, id, nome, buscarClientesParaChamar])
  if (!perguntar) return visto
  if (achado.id !== id) return null
  return typeof achado.ehCliente === 'boolean' ? { ...visto, ehCliente: achado.ehCliente } : visto
}
