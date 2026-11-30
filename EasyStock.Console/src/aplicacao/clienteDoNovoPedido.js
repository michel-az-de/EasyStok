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
  useEffect(() => {
    if (!ativa) return undefined
    let vivo = true
    const espera = setTimeout(() => {
      buscarClientesParaChamar(busca).then(
        (lista) => { if (vivo) guardar({ termo: busca, lista, erro: null }) },
        (e) => { if (vivo) guardar({ termo: busca, lista: [], erro: e.message || 'Não consegui buscar os clientes. Tente de novo.' }) },
      )
    }, ESPERA_DA_DIGITACAO_MS)
    return () => { vivo = false; clearTimeout(espera) }
  }, [ativa, busca, buscarClientesParaChamar])
  const atual = ativa && achados.termo === busca
  return {
    curta: busca.length < MINIMO_DE_LETRAS,
    carregando: ativa && !atual,
    opcoes: atual ? achados.lista.map(opcaoDoCliente) : [],
    erro: atual ? achados.erro : null,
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
  try {
    if (!mesclarCadastro({ visto, tela, detalhe: visto })) return { ok: true }
    const dados = mesclarCadastro({ visto, tela, detalhe: await ler('clientes', visto.id, contexto) })
    await salvar('clientes', dados, contexto)
    return { ok: true, salvo: true }
  } catch (erro) {
    return { erro: motivoDoCadastroNaoSalvo(erro) }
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
      (e) => { if (!controle.signal.aborted) guardar((antes) => ({ visto: antes.visto, erro: e.message || 'Não consegui carregar o cadastro.' })) },
    )
    return () => controle.abort()
  }, [clienteId, leitura])
  const tela = lido.visto ? { ...dadosNaTela(lido.visto), ...mudancas } : null
  const recarregar = () => reler((n) => n + 1)
  return {
    visto: lido.visto, erro: lido.erro, tela, enderecos: lido.visto?.detalhe?.enderecos ?? [], recarregar,
    mudar: (campo, valor) => mudar((antes) => ({ ...antes, [campo]: valor })),
    salvar: async () => {
      const resposta = await salvarCadastroDoNovoPedido({ visto: lido.visto, tela, contexto: contextoCadastro() })
      if (resposta.salvo) recarregar()
      return resposta
    },
  }
}
