import { normalizarCategoria } from '../../dominio/respostas'

// Respostas prontas entre o console e o EasyStok (S42, #1441).
// O console mostra o atalho sempre com "/" na frente; a API guarda o que a
// dona escreveu, normalizado (minúsculo, sem espaço), e aceita com ou sem "/".

const comBarra = (atalho) => {
  const limpo = String(atalho ?? '').trim()
  return limpo.startsWith('/') ? limpo : `/${limpo}`
}

export const respostaDaApi = (r) => ({
  id: r.id,
  titulo: r.titulo,
  categoria: normalizarCategoria(r.categoria),
  atalho: comBarra(r.atalho),
  texto: r.texto,
  arquivada: Boolean(r.arquivada),
})

export const corpoDaResposta = ({ titulo, atalho, texto, categoria }) => ({
  titulo: String(titulo ?? '').trim(),
  atalho: String(atalho ?? '').trim().replace(/^\/+/, ''),
  texto: String(texto ?? '').trim(),
  // '' limpa de verdade no PUT (a API trata ausente/null como "manter").
  categoria: normalizarCategoria(categoria) ?? '',
})

// Gatilho sem regra na API vem desligado e sem texto: a sugestão é o texto da
// demonstração, que a dona pode aproveitar antes de ligar. #2682 (A1): só o texto que o
// Salvar aceita; com marcador que a API não preenche ({linkCardapio}, {abre}) o editor abre vazio.
