/* eslint-disable no-console */
// Prova da #4100: os textos de tela que a guarda `termoProibido` não lê (arquivo .js, atributo `titulo` ou
// `rotulo`, crase e ternário) usam o termo aprovado: foto, imagem e sistema. A guarda cobre o texto entre
// tags; aqui fica a lista fechada do resto, para o termo interno não voltar por onde ela não olha. Sem navegador.
//   node ferramentas/prova-4100-termos-internos.mjs
import assert from 'node:assert/strict'
import { readFileSync } from 'node:fs'
import { fileURLToPath } from 'node:url'

const ler = (arquivo) => readFileSync(fileURLToPath(new URL(`../src/${arquivo}`, import.meta.url)), 'utf8')

// [arquivo, o que a tela diz, o que não pode voltar]
const CASOS = [
  ['features/anexos/PainelGaleria.jsx', ["'Nova foto'", 'titulo="Fotos"', "'Nenhuma foto cadastrada'"], ['Nova peça', 'Fotos e peças', 'Nenhuma peça cadastrada']],
  ['dominio/anexos.js', ['Dê um nome para a foto.'], ['nome para a peça']],
  ['features/gestao/acervo/AbaAcervo.jsx', ["classificar: 'Classificar imagem'"], ['Classificar imagem ou peça']],
  ['features/atendimento/ModalProgramarMensagem.jsx', ['mesmo com o sistema fechado.'], ['console fechado']],
]

let falhas = 0
for (const [arquivo, diz, naoVolta] of CASOS) {
  try {
    const texto = ler(arquivo)
    for (const trecho of diz) assert.ok(texto.includes(trecho), `falta o texto aprovado: ${trecho}`)
    for (const trecho of naoVolta) assert.ok(!texto.includes(trecho), `voltou o termo interno: ${trecho}`)
    console.log(`ok  ${arquivo}`)
  } catch (erro) {
    falhas++
    console.error(`FALHA  ${arquivo}\n  ${erro.message}`)
  }
}
if (falhas) { console.error(`\n${falhas} de ${CASOS.length} arquivo(s) com termo interno`); process.exit(1) }
console.log(`\n${CASOS.length} arquivos: termo aprovado nos textos que a guarda não lê`)
