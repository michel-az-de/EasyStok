// #4043: regras puras da busca de endereço no Novo endereço da ficha do cliente. Sem React, sem rede.
// O que é CEP, quando buscar, como ler o número digitado, como comparar uma rua com a da consulta de
// conferência, e a conta do mapa (azulejo do OpenStreetMap e posição do pino) ficam aqui.
import { mascaraCep, soDigitos } from './formato.js'

export const MINIMO_DA_BUSCA = 3
export const TAMANHO_AZULEJO = 256
export const ZOOM_DO_MAPA = 16

const SO_DIGITOS_E_SEPARADORES = /^[\d\s.-]+$/

const semAcento = (texto) => String(texto ?? '').normalize('NFD').replace(/\p{M}/gu, '').toLowerCase()
const aparado = (texto) => String(texto ?? '').trim()

export const ehCep = (texto) => { const t = aparado(texto); return SO_DIGITOS_E_SEPARADORES.test(t) && soDigitos(t).length === 8 }

// CEP parcial (só dígitos, menos de 8) não busca: espera o oitavo dígito.
export function podeBuscar(texto) {
  const t = aparado(texto)
  if (ehCep(t)) return true
  if (SO_DIGITOS_E_SEPARADORES.test(t)) return false
  return t.length >= MINIMO_DA_BUSCA
}

export const mascaraDaBusca = (texto) => {
  const t = aparado(texto)
  if (ehCep(t)) return mascaraCep(soDigitos(t))
  // O texto cru, não o aparado: "25 " começa "25 de março", e mascarar comeria o espaço (#4091).
  return /^\d+$/.test(texto) ? mascaraCep(texto) : texto
}


const numeroFinal = (texto) => aparado(texto).match(/[A-Za-zÀ-ÿ][\s,]+(\d{1,6})$/)?.[1] ?? ''

export function textoDaRua(texto) {
  const t = aparado(texto)
  return numeroFinal(t) ? t.replace(/[\s,]+\d{1,6}$/, '') : t
}

// O texto digitado só vira 'Rua ou avenida' com 3 letras ou mais e sem começar por 5 dígitos (cara de CEP).
export const pareceRua = (texto) => { const t = aparado(texto); return (t.match(/\p{L}/gu) ?? []).length >= 3 && !/^\d{5}/.test(t) }

// 'Preencher à mão': o texto da busca vai para a rua, menos o número depois de vírgula no fim.
export const ruaParaOFormulario = (texto) => (pareceRua(texto) ? aparado(texto).replace(/,\s*\d+$/, '') : '')

// Sem logradouro (cidade de CEP único), a sugestão se nomeia pelo CEP.
export const rotuloDaSugestao = (s) => (s.logradouro
  ? [s.logradouro, s.numero].filter(Boolean).join(', ')
  : `CEP ${mascaraCep(s.cep ?? '')}`)

export function linhaDeApoio(s) {
  const cidadeUf = s.cidade && s.estado ? `${s.cidade} - ${s.estado}` : (s.cidade || s.estado || null)
  if (!s.logradouro) return cidadeUf ?? ''
  return [s.bairro, cidadeUf, s.cep ? mascaraCep(s.cep) : null].filter(Boolean).join(' · ')
}

// Cada letra normalizada aponta para a posição original, para o destaque sair do texto da rua como veio.
export function trechoEmDestaque(rotulo, termo) {
  const alvo = semAcento(aparado(termo))
  const origem = [...String(rotulo)]
  const normal = []
  const posicao = []
  origem.forEach((letra, i) => { for (const c of semAcento(letra)) { normal.push(c); posicao.push(i) } })
  const inicio = alvo ? normal.join('').indexOf(alvo) : -1
  if (inicio < 0) return [{ texto: String(rotulo), destaque: false }]
  const de = posicao[inicio]
  const ate = posicao[inicio + alvo.length - 1] + 1
  return [
    { texto: origem.slice(0, de).join(''), destaque: false },
    { texto: origem.slice(de, ate).join(''), destaque: true },
    { texto: origem.slice(ate).join(''), destaque: false },
  ].filter(trecho => trecho.texto)
}

// A sugestão de origem "busca" não traz o CEP ao formulário: ele só entra depois da conferência.
export function paraOForm(s) {
  return {
    logradouro: s.logradouro ?? '',
    numero: s.numero ?? '',
    complemento: '',
    bairro: s.bairro ?? '',
    cidade: s.cidade ?? '',
    estado: s.estado ?? '',
    cep: s.origem === 'cep' && s.cep ? s.cep : '',
    referencia: '',
  }
}

const ABREVIATURAS = {
  av: 'avenida', r: 'rua', al: 'alameda', tv: 'travessa', trav: 'travessa', pc: 'praca', pca: 'praca',
  est: 'estrada', estr: 'estrada', rod: 'rodovia', jd: 'jardim', lg: 'largo',
}
const forma = (rua) => semAcento(rua).replace(/[.,]/g, ' ').split(/\s+/).filter(Boolean).map(p => ABREVIATURAS[p] ?? p).join(' ')
export const logradourosIguais = (a, b) => forma(a) === forma(b)

// Confere o CEP da sugestão de origem "busca" com a segunda consulta (pelo CEP): mesma rua e mesma cidade.
const mesmaCidade = (a, b) => semAcento(a).trim() === semAcento(b).trim()
export const mesmaRuaECidade = (a, b) => logradourosIguais(a.logradouro, b.logradouro) && mesmaCidade(a.cidade, b.cidade)
export function cepConferido(sugestao, resultados) {
  const bate = (resultados ?? []).some(r => mesmaRuaECidade(r, sugestao))
  return bate ? (sugestao.cep || null) : null
}

// Web Mercator, o mesmo esquema dos azulejos do OpenStreetMap.
const fracaoX = (lng, z) => ((lng + 180) / 360) * 2 ** z
const fracaoY = (lat, z) => {
  const r = (lat * Math.PI) / 180
  return (1 - Math.log(Math.tan(r) + 1 / Math.cos(r)) / Math.PI) / 2 * 2 ** z
}

export function azulejoDoPonto(lat, lng, z = ZOOM_DO_MAPA) {
  const n = 2 ** z
  const limite = (v) => Math.min(n - 1, Math.max(0, v))
  return { x: limite(Math.floor(fracaoX(lng, z))), y: limite(Math.floor(fracaoY(lat, z))) }
}

// Grade de azulejos que cobre o cartão, com o ponto exato no centro. `left` e `top` são em pixels do cartão.
export function mapaDoPonto(lat, lng, { z = ZOOM_DO_MAPA, largura, altura }) {
  const n = 2 ** z
  const px = fracaoX(lng, z) * TAMANHO_AZULEJO
  const py = fracaoY(lat, z) * TAMANHO_AZULEJO
  const esquerda = px - largura / 2
  const topo = py - altura / 2
  const tiles = []
  for (let ty = Math.floor(topo / TAMANHO_AZULEJO); ty <= Math.floor((topo + altura - 1) / TAMANHO_AZULEJO); ty += 1) {
    if (ty < 0 || ty >= n) continue
    for (let tx = Math.floor(esquerda / TAMANHO_AZULEJO); tx <= Math.floor((esquerda + largura - 1) / TAMANHO_AZULEJO); tx += 1) {
      tiles.push({ x: ((tx % n) + n) % n, y: ty, left: tx * TAMANHO_AZULEJO - esquerda, top: ty * TAMANHO_AZULEJO - topo })
    }
  }
  return { tiles, pino: { left: largura / 2, top: altura / 2 } }
}

// Cinco selos de completude: acendem quando o dado entra.
export function selosDeCompletude(form = {}) {
  const preenchido = (valor) => String(valor ?? '').trim() !== ''
  return [
    { chave: 'rua', rotulo: 'Rua', preenchido: preenchido(form.logradouro) },
    { chave: 'bairro', rotulo: 'Bairro', preenchido: preenchido(form.bairro) },
    { chave: 'cidade', rotulo: 'Cidade', preenchido: preenchido(form.cidade) },
    { chave: 'cep', rotulo: 'CEP', preenchido: soDigitos(form.cep).length === 8 },
    { chave: 'numero', rotulo: 'Número', preenchido: preenchido(form.numero) },
  ]
}

export const resumoDeCompletude = (selos) => `${selos.filter(s => s.preenchido).length} de ${selos.length} dados preenchidos`
