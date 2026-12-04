// #3627: ZIP sem compressão (método STORE). O .xlsx é um ZIP de partes XML, e o Excel abre parte guardada
// sem compressão. Sem dependência: CRC-32, cabeçalho local de cada parte, diretório central e o fim dele.
const TABELA_CRC = (() => {
  const tabela = new Uint32Array(256)
  for (let n = 0; n < 256; n++) {
    let c = n
    for (let k = 0; k < 8; k++) c = c & 1 ? 0xEDB88320 ^ (c >>> 1) : c >>> 1
    tabela[n] = c >>> 0
  }
  return tabela
})()

export function crc32(bytes) {
  let c = 0xFFFFFFFF
  for (const b of bytes) c = TABELA_CRC[(c ^ b) & 0xFF] ^ (c >>> 8)
  return (c ^ 0xFFFFFFFF) >>> 0
}

// Data fixa (01/01/1980, o zero do DOS): o mesmo conteúdo gera os mesmos bytes.
const DATA_DOS = (1 << 5) | 1
const UTF8 = 0x0800

// `arquivos`: [{ nome, conteudo }] com conteúdo em texto (vai em UTF-8) ou Uint8Array.
export function criarZip(arquivos) {
  const codificador = new TextEncoder()
  const partes = arquivos.map(({ nome, conteudo }) => {
    const dado = typeof conteudo === 'string' ? codificador.encode(conteudo) : conteudo
    return { nome: codificador.encode(nome), dado, crc: crc32(dado) }
  })
  const tamanhoLocal = partes.reduce((soma, p) => soma + 30 + p.nome.length + p.dado.length, 0)
  const tamanhoCentral = partes.reduce((soma, p) => soma + 46 + p.nome.length, 0)
  const saida = new Uint8Array(tamanhoLocal + tamanhoCentral + 22)
  const dv = new DataView(saida.buffer)
  const u16 = (pos, v) => dv.setUint16(pos, v, true)
  const u32 = (pos, v) => dv.setUint32(pos, v, true)

  let pos = 0
  const inicios = partes.map((p) => {
    const inicio = pos
    u32(pos, 0x04034b50); u16(pos + 4, 20); u16(pos + 6, UTF8); u16(pos + 8, 0); u16(pos + 10, 0); u16(pos + 12, DATA_DOS)
    u32(pos + 14, p.crc); u32(pos + 18, p.dado.length); u32(pos + 22, p.dado.length); u16(pos + 26, p.nome.length); u16(pos + 28, 0)
    saida.set(p.nome, pos + 30)
    saida.set(p.dado, pos + 30 + p.nome.length)
    pos += 30 + p.nome.length + p.dado.length
    return inicio
  })

  const inicioCentral = pos
  partes.forEach((p, i) => {
    u32(pos, 0x02014b50); u16(pos + 4, 20); u16(pos + 6, 20); u16(pos + 8, UTF8); u16(pos + 10, 0); u16(pos + 12, 0); u16(pos + 14, DATA_DOS)
    u32(pos + 16, p.crc); u32(pos + 20, p.dado.length); u32(pos + 24, p.dado.length); u16(pos + 28, p.nome.length)
    u16(pos + 30, 0); u16(pos + 32, 0); u16(pos + 34, 0); u16(pos + 36, 0); u32(pos + 38, 0); u32(pos + 42, inicios[i])
    saida.set(p.nome, pos + 46)
    pos += 46 + p.nome.length
  })

  u32(pos, 0x06054b50); u16(pos + 4, 0); u16(pos + 6, 0); u16(pos + 8, partes.length); u16(pos + 10, partes.length)
  u32(pos + 12, pos - inicioCentral); u32(pos + 16, inicioCentral); u16(pos + 20, 0)
  return saida
}
