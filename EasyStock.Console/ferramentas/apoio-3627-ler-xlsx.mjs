// #3627: lê o .xlsx como o Excel lê (diretório central do ZIP, CRC de cada parte) e confere o XML.
// Apoio das provas 3627; não é prova.
import assert from 'node:assert/strict'
import { crc32 } from 'node:zlib'

// Leitor mínimo de ZIP sem compressão, pelo diretório central (o caminho que o Excel usa).
export function lerZip(bytes) {
  const dv = new DataView(bytes.buffer, bytes.byteOffset, bytes.byteLength)
  const fim = bytes.byteLength - 22
  assert.equal(dv.getUint32(fim, true), 0x06054b50, 'fim do diretório central')
  const total = dv.getUint16(fim + 10, true)
  let p = dv.getUint32(fim + 16, true)
  const partes = new Map()
  for (let i = 0; i < total; i++) {
    assert.equal(dv.getUint32(p, true), 0x02014b50, 'entrada do diretório central')
    const crc = dv.getUint32(p + 16, true)
    const tamanho = dv.getUint32(p + 20, true)
    const nomeLen = dv.getUint16(p + 28, true)
    const local = dv.getUint32(p + 42, true)
    const nome = new TextDecoder().decode(bytes.subarray(p + 46, p + 46 + nomeLen))
    assert.equal(dv.getUint32(local, true), 0x04034b50, `cabeçalho local de ${nome}`)
    const inicio = local + 30 + dv.getUint16(local + 26, true) + dv.getUint16(local + 28, true)
    const dado = bytes.subarray(inicio, inicio + tamanho)
    assert.equal(crc32(dado) >>> 0, crc, `CRC de ${nome}`)
    partes.set(nome, new TextDecoder().decode(dado))
    p += 46 + nomeLen + dv.getUint16(p + 30, true) + dv.getUint16(p + 32, true)
  }
  return partes
}

// XML bem formado: toda tag aberta fecha na ordem, sem caractere proibido nem `&` solto.
export function xmlBemFormado(nome, xml) {
  assert.ok(xml.startsWith('<?xml version="1.0" encoding="UTF-8" standalone="yes"?>'), `${nome}: declaração`)
  assert.ok(!/[\u0000-\u0008\u000B\u000C\u000E-\u001F]/.test(xml), `${nome}: caractere de controle`)
  assert.ok(!/&(?!(amp|lt|gt|quot|apos);)/.test(xml), `${nome}: & sem escape`)
  const pilha = []
  for (const [, fecha, tag, auto] of xml.replace(/<\?[^>]*\?>/g, '').matchAll(/<(\/?)([\w:]+)[^>]*?(\/?)>/g)) {
    if (fecha) assert.equal(pilha.pop(), tag, `${nome}: </${tag}> fora de ordem`)
    else if (!auto) pilha.push(tag)
  }
  assert.deepEqual(pilha, [], `${nome}: tags sem fechar`)
}
