// Frente Anexos (rodada 7, pedido do dono 24/09/2026 04h12: "poder enviar
// arquivos também anexar, enviar áudio, receber áudio" e "cadastro de fotos
// crud também interativo com nome e descrição"). Domínio puro: nenhum import
// fora de `dominio`, nada de DOM/File/Blob/Buffer aqui dentro, tudo chega e
// sai como número, string ou array (ferramentas/verificar-camadas.mjs e a
// regra de portabilidade Node+navegador do gerador de áudio simulado).

// --- Arquivo anexado (imagem ou PDF) ----------------------------------------

export const TIPOS_IMAGEM_ACEITOS = ['image/jpeg', 'image/png', 'image/webp', 'image/gif']
export const TIPO_PDF = 'application/pdf'
export const LIMITE_ARQUIVO_BYTES = 8 * 1024 * 1024
// #2280: a foto que sai pela API do EasyStok tem teto de 6 MB no servidor; recusar na escolha poupa o envio perdido.
export const LIMITE_IMAGEM_ENVIO_BYTES = 6 * 1024 * 1024

// 'imagem' reaproveita a bolha que a carta de cardápio já usa (miniatura com
// legenda); 'pdf' vira o cartão do arquivo (seção B da pesquisa: "Prévia com
// miniatura, nome do arquivo, badge de tipo"). Fora dessas duas, a casa não
// promete formato que não sabe mostrar.
export function tipoDeArquivo(mime) {
  if (TIPOS_IMAGEM_ACEITOS.includes(mime)) return 'imagem'
  if (mime === TIPO_PDF) return 'pdf'
  return null
}

// #1587: no modo API o EasyStok só envia foto (`soImagem`). PDF é recusado ao escolher o arquivo,
// em vez de entrar na prévia e só avisar no rodapé depois de limpar anexo e legenda.
export const SO_FOTO_NO_EASYSTOK = 'Por aqui sai só foto (JPG, PNG, WEBP ou GIF). PDF ainda não é enviado pelo EasyStok.'

export function validarArquivo({ tipo, tamanho, soImagem = false }) {
  const reconhecido = tipoDeArquivo(tipo)
  if (soImagem && reconhecido !== 'imagem') return { aceito: false, motivo: SO_FOTO_NO_EASYSTOK }
  if (!reconhecido) return { aceito: false, motivo: 'Envie uma imagem (JPG, PNG, WEBP, GIF) ou um PDF.' }
  if (tamanho <= 0) return { aceito: false, motivo: 'Arquivo vazio.' }
  if (soImagem && tamanho > LIMITE_IMAGEM_ENVIO_BYTES) return { aceito: false, motivo: 'Foto muito grande. O limite é 6 MB.' }
  if (tamanho > LIMITE_ARQUIVO_BYTES) return { aceito: false, motivo: 'Arquivo muito grande. O limite é 8 MB.' }
  return { aceito: true, motivo: null }
}

// "482 KB", "1,2 MB": vírgula decimal (pt-BR), sem casa decimal em KB porque
// ninguém lê "482,3 KB" num cartão de anexo.
export function formatarTamanho(bytes) {
  if (bytes < 1024) return `${bytes} B`
  if (bytes < 1024 * 1024) return `${Math.round(bytes / 1024)} KB`
  return `${(bytes / (1024 * 1024)).toFixed(1).replace('.', ',')} MB`
}

// --- Áudio -------------------------------------------------------------------

export const LIMITE_AUDIO_MS = 120000

export const duracaoExcedida = (ms) => ms > LIMITE_AUDIO_MS

// Relógio de gravação e player, "0:07", "1:32": diferente de `formato.js:duracao`
// (que arredonda para "8 min", pensado para "há quanto tempo", não para o
// cronômetro de um áudio de poucos segundos).
export function formatarDuracao(ms) {
  const segundosTotais = Math.max(0, Math.round(ms / 1000))
  const minutos = Math.floor(segundosTotais / 60)
  const segundos = segundosTotais % 60
  return `${minutos}:${String(segundos).padStart(2, '0')}`
}

// Fração tocada (0 a 1) para a barra de progresso. Guardado contra áudio sem
// metadado carregado ainda (`duracaoTotal` 0 ou NaN não pode virar Infinity).
export function fracaoTocada(atualMs, duracaoTotalMs) {
  if (!duracaoTotalMs || Number.isNaN(duracaoTotalMs)) return 0
  return Math.min(1, Math.max(0, atualMs / duracaoTotalMs))
}

// Amplitude simulada da onda enquanto grava (seção B da pesquisa: "pode ser
// simulada, não precisa FFT real no protótipo"). Determinística por posição
// (sem Math.random em domínio puro): soma de duas ondas primas entre si para
// não repetir período curto, sempre entre 0.15 e 1.
export function amplitudeSimulada(indice) {
  const a = Math.sin(indice * 0.9) * 0.5 + 0.5
  const b = Math.sin(indice * 2.3 + 1) * 0.5 + 0.5
  return 0.15 + 0.85 * ((a + b) / 2)
}

// --- Peças da galeria (cadastro de fotos, US do dono: "cadastro de fotos crud
// também interativo com nome e descrição") -----------------------------------
// Uma peça é uma foto pronta para enviar na conversa: prato do cardápio,
// "Horário de funcionamento", ou qualquer outra que a dona cadastrar. CRUD
// simples (id, nome, descrição, foto), sem ligação viva com `catalogo.cardapio`
// depois de criada: editar o preço do prato não deveria mudar, sozinho, uma
// legenda que a dona escreveu à mão.

// Cada problema carrega o campo (para marcar e focar) e a frase curta que
// aparece junto dele (nunca clique sem resposta). Ordem = ordem visual do
// formulário (foto, nome, descrição): "o primeiro campo vazio" é o primeiro
// nessa ordem, não a ordem de checagem.
export function validarPeca({ nome, descricao, foto }) {
  const problemas = []
  if (!foto) problemas.push({ campo: 'foto', mensagem: 'Escolha uma foto do computador.' })
  if (!nome?.trim()) problemas.push({ campo: 'nome', mensagem: 'Dê um nome para a peça.' })
  if (!descricao?.trim()) problemas.push({ campo: 'descricao', mensagem: 'Escreva uma descrição curta.' })
  return problemas
}

// Id gerado do nome (mesmo método de `dominio/cardapio.js:gerarSkuNovoItem`):
// quem cadastra pensa em "Torta de limão", não digita id nenhum, e nenhuma
// camada acima (features não importa infra) precisa gerar identificador.
function gerarIdDaPeca(pecas, nome) {
  const base = 'peca-' + (nome
    .normalize('NFD').replace(/[̀-ͯ]/g, '')
    .toLowerCase().replace(/[^a-z0-9 ]/g, '')
    .trim().replace(/\s+/g, '-') || 'nova')
  let id = base
  let n = 2
  while (pecas.some((p) => p.id === id)) { id = `${base}-${n}`; n += 1 }
  return id
}

export function incluirPeca(pecas, dados, agora) {
  const peca = {
    id: gerarIdDaPeca(pecas, dados.nome),
    nome: dados.nome.trim(),
    descricao: dados.descricao.trim(),
    foto: dados.foto,
    criadoEm: new Date(agora).toISOString(),
  }
  return [...pecas, peca]
}

export function editarPeca(pecas, id, dados) {
  return pecas.map((p) => (p.id === id
    ? { ...p, nome: dados.nome.trim(), descricao: dados.descricao.trim(), foto: dados.foto ?? p.foto }
    : p))
}

export const tirarPeca = (pecas, id) => pecas.filter((p) => p.id !== id)

// --- Moldes de mensagem -------------------------------------------------------
// Cada um devolve exatamente os campos extras que `comMensagem` (reducer)
// espalha na mensagem gravada, além de `dir`/`status` que quem despacha já
// resolve. Ponto único: Composer, a galeria e a prévia do Balcão concordam no
// mesmo formato de mensagem sem duplicar a forma em três lugares.

export function mensagemDeImagemAnexada({ nomeArquivo, dataUrl, legenda }) {
  // `nomeArquivo` e `legenda` separados (F06): no modo API a foto sobe com o nome e
  // a legenda vai só se ela escreveu, nunca o nome do arquivo no lugar.
  return {
    formato: 'imagem', arte: dataUrl, texto: legenda?.trim() || nomeArquivo, nomeArquivo, legenda: legenda?.trim() ?? '',
  }
}

export function mensagemDeArquivoAnexado({ nomeArquivo, tamanho, dataUrl }) {
  return {
    formato: 'arquivo', arte: dataUrl, texto: nomeArquivo, nomeArquivo, tamanhoArquivo: tamanho,
  }
}

export function mensagemDeAudio({ dataUrl, duracaoMs }) {
  return { formato: 'audio', arte: dataUrl, duracaoMs, texto: 'Mensagem de áudio' }
}

// #1587: foto que não saiu pela galeria ou pelo cardápio. Fica escrita ao lado do botão, com a
// mesma frase do áudio no composer: o balão "não enviada" da conversa tem o motivo.
export const FOTO_NAO_ENVIADA = 'A foto não foi enviada. O motivo está no balão da conversa.'

// Peça do cardápio (#1437) leva o id do item e o índice da foto: o EasyStok envia pelo id.
export function mensagemDePeca({ nome, descricao, legenda, foto, cardapioItemId, indice }) {
  return {
    formato: 'peca', arte: foto, nome, descricao, texto: nome,
    // #1474: peça do cardápio traz a legenda pronta para o cliente (sem "Foto N").
    ...(legenda ? { legenda } : {}),
    ...(cardapioItemId ? { cardapioItemId, indice } : {}),
  }
}
