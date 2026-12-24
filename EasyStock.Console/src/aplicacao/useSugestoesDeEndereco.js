import { useEffect, useState } from 'react'
import { cepConferido, ehCep, podeBuscar } from '../dominio/buscaDeEndereco.js'
import { soDigitos } from '../dominio/formato.js'
import { sugerirEnderecos } from '../infra/api/cadastrosApi'

// #4043: sugestões do Novo endereço. Espera 300 ms de digitação, cancela a consulta anterior e ignora resposta
// velha. Resultado e carregamento são derivados da chave da busca, sem setState síncrono no efeito. Erro não fica
// guardado: quem limpa a busca esquece o termo, e "Tentar de novo" repete a mesma consulta.
const ATRASO_DA_BUSCA = 300
const TETO_DA_CONFERENCIA = 4000
const SERVICO_INDISPONIVEL = 'Serviço indisponível'

export function useSugestoesDeEndereco(texto, contexto) {
  const { empresaId, identidade } = contexto
  const termo = podeBuscar(texto) ? texto.trim() : ''
  const [pronto, definirPronto] = useState('')
  const [tentativa, novaTentativa] = useState(0)
  const [estado, definir] = useState({ chave: null, tentativa: 0, itens: [], erro: null })
  if (!termo && (pronto || estado.chave)) {
    definirPronto('')
    definir({ chave: null, tentativa: 0, itens: [], erro: null })
  }
  useEffect(() => {
    if (!termo) return undefined
    const relogio = setTimeout(() => definirPronto(termo), ATRASO_DA_BUSCA)
    return () => clearTimeout(relogio)
  }, [termo])
  useEffect(() => {
    if (!pronto) return undefined
    const abortar = new AbortController()
    sugerirEnderecos(ehCep(pronto) ? soDigitos(pronto) : pronto, { empresaId, identidade }, abortar.signal).then(
      ({ itens, indisponivel }) => {
        if (!abortar.signal.aborted) definir({ chave: pronto, tentativa, itens, erro: indisponivel && !itens.length ? SERVICO_INDISPONIVEL : null })
      },
      e => { if (!abortar.signal.aborted) definir({ chave: pronto, tentativa, itens: [], erro: e.message || SERVICO_INDISPONIVEL }) },
    )
    return () => abortar.abort()
  }, [pronto, tentativa, empresaId, identidade])
  const atual = Boolean(termo) && estado.chave === termo && estado.tentativa === tentativa
  return {
    termo,
    itens: atual ? estado.itens : [],
    erro: atual ? estado.erro : null,
    carregando: Boolean(termo) && !atual,
    tentarDeNovo: () => novaTentativa(n => n + 1),
  }
}

// Confere o CEP de uma sugestão de origem "busca" com uma segunda consulta pelo CEP. Origem "cep" já nasce conferida.
// Sem resposta em 4 s, libera com "não conferido": o operador segue, com o aviso.
export function useConferenciaDeCep(sugestao, contexto) {
  const { empresaId, identidade } = contexto
  const [feita, definir] = useState({ alvo: null, cep: null })
  const precisaConferir = Boolean(sugestao && sugestao.origem === 'busca' && sugestao.cep)
  useEffect(() => {
    if (!precisaConferir) return undefined
    const abortar = new AbortController()
    const teto = setTimeout(() => { abortar.abort(); definir({ alvo: sugestao, cep: null }) }, TETO_DA_CONFERENCIA)
    sugerirEnderecos(sugestao.cep, { empresaId, identidade }, abortar.signal, { semCoordenada: true }).then(
      ({ itens }) => { if (!abortar.signal.aborted) { clearTimeout(teto); definir({ alvo: sugestao, cep: cepConferido(sugestao, itens) }) } },
      () => { if (!abortar.signal.aborted) { clearTimeout(teto); definir({ alvo: sugestao, cep: null }) } },
    )
    return () => { clearTimeout(teto); abortar.abort() }
  }, [sugestao, precisaConferir, empresaId, identidade])
  if (!sugestao) return { estado: 'nao', cep: null }
  if (sugestao.origem === 'cep' || !sugestao.cep) return sugestao.cep ? { estado: 'conferido', cep: sugestao.cep } : { estado: 'nao', cep: null }
  if (feita.alvo !== sugestao) return { estado: 'conferindo', cep: null }
  return feita.cep ? { estado: 'conferido', cep: feita.cep } : { estado: 'nao', cep: null }
}
