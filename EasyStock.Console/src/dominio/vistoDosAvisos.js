// #4069: abrir o sino marca como visto. Guarda a data do aviso mais novo mostrado, por usuário e empresa, neste aparelho.
const data = (aviso) => String(aviso.createdAt ?? '')

export const chaveDoVisto = (sessao) => (sessao?.usuario?.id && sessao?.empresa?.id
  ? `easystok.avisos-vistos.v1:${encodeURIComponent(sessao.empresa.id)}:${encodeURIComponent(sessao.usuario.id)}`
  : null)

// Nunca volta atrás: ler o aviso mais novo não pode fazer os antigos parecerem novos.
export const maisNovoEntre = (avisos, base = '') => avisos.reduce((maior, aviso) => (data(aviso) > maior ? data(aviso) : maior), base)

// `null`: primeira vez neste aparelho, tudo o que já existe conta como visto.
export const novosDesde = (avisos, vistoAte) => (vistoAte === null ? [] : avisos.filter((aviso) => data(aviso) > vistoAte))

export const contadorDeNovos = (n) => (n > 9 ? '9+' : String(n))
