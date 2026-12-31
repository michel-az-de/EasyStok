// A divisão das provas em partes, uma por máquina no CI, e a guarda que confere depois que todas rodaram (#4156).

// Rodízio sobre a lista agrupada por tipo. A prova de navegador leva uns 28 s, e a de Node, 0,1 s: agrupadas, as duas se
// espalham por igual sem tabela de tempos, e a prova nova entra sozinha.
export const partir = (provas, partes) => Array.from({ length: partes }, (_, parte) =>
  provas.filter((_nome, indice) => indice % partes === parte).sort())

// Um problema por linha. Lista vazia quer dizer que cada prova esperada rodou em uma parte só.
export function conferirPartes(esperadas, entregas) {
  if (entregas.length === 0) return ['nenhuma parte entregou resultado']
  const total = entregas[0].partes
  const semResultado = Array.from({ length: total }, (_, indice) => indice + 1).filter((parte) => !entregas.some((entrega) => entrega.parte === parte))
  if (semResultado.length > 0) return semResultado.map((parte) => `a parte ${parte} de ${total} não entregou resultado`)

  const problemas = []
  const partesDe = new Map(esperadas.map((nome) => [nome, []]))
  for (const { parte, provas } of entregas) for (const { nome } of provas) {
    if (partesDe.has(nome)) partesDe.get(nome).push(parte)
    else problemas.push(`${nome} rodou e não foi descoberta`)
  }
  for (const [nome, partes] of partesDe) {
    if (partes.length === 0) problemas.push(`${nome} ficou de fora`)
    if (partes.length > 1) problemas.push(`${nome} rodou nas partes ${partes.join(' e ')}`)
  }
  return problemas
}
