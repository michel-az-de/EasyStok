import { useCallback, useEffect, useState } from 'react'
import { saidaDaFalha } from '../../../dominio/falha'

// #4168: as leituras da ficha relatam aqui, para a faixa de falha ser uma só (`FalhasDaFicha`).
export function useFalhasDaFicha() {
  const [falhas, definir] = useState({})
  // Enquanto busca de novo (sem erro, carregando) a falha anterior fica: a faixa não pisca.
  const relatar = useCallback((parte, erro, carregando, repetir) => definir((atual) => {
    if (erro) return atual[parte]?.erro === erro ? atual : { ...atual, [parte]: { erro, repetir } }
    if (carregando || !atual[parte]) return atual
    const resto = { ...atual }
    delete resto[parte]
    return resto
  }), [])
  const repetirTodas = () => {
    const alvos = Object.keys(falhas).filter((parte) => saidaDaFalha(falhas[parte].erro) === 'repetir')
    definir((atual) => ({ ...atual, ...Object.fromEntries(alvos.map((parte) => [parte, { ...atual[parte], tentando: true }])) }))
    alvos.forEach((parte) => falhas[parte].repetir())
  }
  return { falhas, relatar, repetirTodas }
}

// `dono` troca quando a ficha passa a outra pessoa sem desmontar: a falha da anterior não passa adiante.
export function useRelatarFalha(relatar, parte, erro, carregando, repetir, dono) {
  useEffect(() => { relatar(parte, erro, carregando, repetir) }, [relatar, parte, erro, carregando, dono]) // oxlint-disable-line react-hooks/exhaustive-deps -- `repetir` nasce a cada desenho; vale o de quando a falha chegou.
  useEffect(() => () => relatar(parte, null, false), [relatar, parte, dono])
}
