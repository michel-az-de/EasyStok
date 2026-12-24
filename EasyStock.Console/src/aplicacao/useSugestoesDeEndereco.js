import { useEffect, useState } from 'react'
import { cepConferido, ehCep, podeBuscar } from '../dominio/buscaDeEndereco.js'
import { soDigitos } from '../dominio/formato.js'
import { sugerirEnderecos } from '../infra/api/cadastrosApi'

// #4043: sugestões do Novo endereço. Espera 300 ms de digitação, cancela a consulta anterior e ignora resposta
// velha. Resultado e carregamento são derivados da chave da busca, sem setState síncrono no efeito.
const ATRASO_DA_BUSCA = 300

export function useSugestoesDeEndereco(texto, contexto) {
  const { empresaId, identidade } = contexto
  const termo = podeBuscar(texto) ? texto.trim() : ''
  const [pronto, definirPronto] = useState('')
  const [estado, definir] = useState({ chave: null, itens: [], erro: null })
  useEffect(() => {
    if (!termo) return undefined
    const relogio = setTimeout(() => definirPronto(termo), ATRASO_DA_BUSCA)
    return () => clearTimeout(relogio)
  }, [termo])
  useEffect(() => {
    if (!pronto) return undefined
    const abortar = new AbortController()
    sugerirEnderecos(ehCep(pronto) ? soDigitos(pronto) : pronto, { empresaId, identidade }, abortar.signal).then(
      itens => { if (!abortar.signal.aborted) definir({ chave: pronto, itens, erro: null }) },
      e => { if (!abortar.signal.aborted) definir({ chave: pronto, itens: [], erro: e.message || 'Serviço indisponível' }) },
    )
    return () => abortar.abort()
  }, [pronto, empresaId, identidade])
  const atual = Boolean(termo) && estado.chave === termo
  return { termo, itens: atual ? estado.itens : [], erro: atual ? estado.erro : null, carregando: Boolean(termo) && !atual }
}

// Confere o CEP de uma sugestão de origem "busca" com uma segunda consulta pelo CEP. Origem "cep" já nasce conferida.
export function useConferenciaDeCep(sugestao, contexto) {
  const { empresaId, identidade } = contexto
  const [feita, definir] = useState({ alvo: null, cep: null })
  const precisaConferir = Boolean(sugestao && sugestao.origem === 'busca' && sugestao.cep)
  useEffect(() => {
    if (!precisaConferir) return undefined
    const abortar = new AbortController()
    sugerirEnderecos(sugestao.cep, { empresaId, identidade }, abortar.signal).then(
      resultados => { if (!abortar.signal.aborted) definir({ alvo: sugestao, cep: cepConferido(sugestao, resultados) }) },
      () => { if (!abortar.signal.aborted) definir({ alvo: sugestao, cep: null }) },
    )
    return () => abortar.abort()
  }, [sugestao, precisaConferir, empresaId, identidade])
  if (!sugestao) return { estado: 'nao', cep: null }
  if (sugestao.origem === 'cep' || !sugestao.cep) return sugestao.cep ? { estado: 'conferido', cep: sugestao.cep } : { estado: 'nao', cep: null }
  if (feita.alvo !== sugestao) return { estado: 'conferindo', cep: null }
  return feita.cep ? { estado: 'conferido', cep: feita.cep } : { estado: 'nao', cep: null }
}
