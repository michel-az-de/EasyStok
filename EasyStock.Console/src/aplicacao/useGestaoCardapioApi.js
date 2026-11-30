import { useCallback, useEffect, useMemo, useState } from 'react'
import { lojaDesligada } from './planoDeSincronizacao'
import { criarGestaoCardapio, lerAlergenos, lerGestao, pedirDicaDoPrato } from './gestaoCardapio'

// Lista de gestão do cardápio lida da API (M1.1, #1481). Nada fica no reducer: a lista é da tela
// de gestão, e o cardápio da comanda continua vindo da sincronização.
//
// estado: carregando | ok | erro
export function useGestaoCardapioApi() {
  const [carga, setCarga] = useState({ estado: 'carregando', itens: [], erro: null, semLoja: false, aviso: null })

  const recarregar = useCallback(() => lerGestao()
    .then((itens) => setCarga((atual) => ({ ...atual, estado: 'ok', itens, erro: null, semLoja: false })))
    .catch((erro) => setCarga((atual) => ({ ...atual, estado: 'erro', erro: erro.message, semLoja: lojaDesligada(erro) }))), [])

  useEffect(() => {
    let vivo = true
    lerGestao()
      .then((itens) => { if (vivo) setCarga((atual) => ({ ...atual, estado: 'ok', itens, erro: null, semLoja: false })) })
      .catch((erro) => { if (vivo) setCarga((atual) => ({ ...atual, estado: 'erro', erro: erro.message, semLoja: lojaDesligada(erro) })) })
    return () => { vivo = false }
  }, [])

  // #3510: os alérgenos são relidos a cada lista nova; o valor anterior fica na tela até a releitura acabar.
  const [leitura, setLeitura] = useState({ lista: null, alergenos: {}, erro: null })
  useEffect(() => {
    let vivo = true
    const lista = carga.itens
    lerAlergenos(lista, { vivo: () => vivo })
      .then((alergenos) => { if (vivo) setLeitura({ lista, alergenos, erro: null }) })
      .catch((erro) => { if (vivo) setLeitura({ lista, alergenos: {}, erro: erro.message }) })
    return () => { vivo = false }
  }, [carga.itens])

  const itens = useMemo(() => carga.itens.map((i) => (i.sku in leitura.alergenos ? { ...i, alergenos: leitura.alergenos[i.sku] } : i)),
    [carga.itens, leitura.alergenos])
  const erroDosAlergenos = leitura.lista === carga.itens ? leitura.erro : null
  const acoes = useMemo(() => criarGestaoCardapio({
    obterItens: () => itens,
    recarregar,
    aoErro: (mensagem) => setCarga((atual) => ({ ...atual, aviso: mensagem })),
  }), [itens, recarregar])

  const fecharAviso = useCallback(() => setCarga((atual) => ({ ...atual, aviso: null })), [])
  return { ...carga, itens, erroDosAlergenos, recarregar, fecharAviso, dicaDoPrato: pedirDicaDoPrato, ...acoes }
}
