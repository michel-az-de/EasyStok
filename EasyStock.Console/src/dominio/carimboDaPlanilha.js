// #3627: nome do arquivo e subtítulo de toda planilha exportada do Console, no mesmo formato.
const doisDigitos = (n) => String(n).padStart(2, '0')

// `contagem`: { mostrados, total, cortado, singular, plural }. Cortado diz quantos ficaram de fora do limite.
export function carimboDaPlanilha(prefixo, agora, { mostrados, total = mostrados, cortado = false, singular, plural }) {
  const [ano, mes, dia] = [agora.getFullYear(), doisDigitos(agora.getMonth() + 1), doisDigitos(agora.getDate())]
  const quando = `${dia}/${mes}/${ano} ${doisDigitos(agora.getHours())}:${doisDigitos(agora.getMinutes())}`
  const quantos = cortado ? `${mostrados} de ${total} ${plural} (limite da planilha)` : `${mostrados} ${mostrados === 1 ? singular : plural}`
  return { nome: `${prefixo}-${ano}-${mes}-${dia}.xlsx`, subtitulo: `Exportado em ${quando} · ${quantos}`, criadoEm: agora }
}
