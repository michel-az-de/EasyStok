/* eslint-disable no-console */
// Prova da #2543 (Q13 da auditoria QA de 13/11, `docs/dev/revisoes/2026-11-13-qa-console-web.md`, pacote 5).
//
// O chip do motivo no cartão da lista cortava em 28 letras qualquer motivo que a API gravou: "Contato
// encaminhado à…", "Contato da equipe que recebe…". Agora cada motivo fixo da API tem rótulo curto,
// sem reticências; a frase inteira continua na barra da conversa. A prova liga as pontas: cada caso
// confere que o trecho ainda existe no C#, e a contagem de pontos de escalada falha quando nasce um novo.
//
//   node ferramentas/prova-2543-chip-do-motivo.mjs

import { readFileSync } from 'node:fs'
import { registerHooks } from 'node:module'
import assert from 'node:assert/strict'

registerHooks({
  resolve(especificador, contexto, proximo) {
    if (especificador.startsWith('.') && !/\.[a-z]+$/i.test(especificador)) {
      try { return proximo(especificador + '.js', contexto) } catch { /* cai no original */ }
    }
    return proximo(especificador, contexto)
  },
})

let ok = 0
const falhas = []
const caso = (nome, fn) => {
  try { fn(); ok++; console.log(`ok  ${nome}`) } catch (erro) { falhas.push(nome); console.log(`FALHA  ${nome}\n      ${String(erro.message).split('\n')[0]}`) }
}

const { origemDaPassagem } = await import('../src/dominio/passagem.js')
const { motivoDeEscalada } = await import('../src/dominio/motivoDeEscalada.js')

const raiz = new URL('../../', import.meta.url)
const cs = (caminho) => readFileSync(new URL(caminho, raiz), 'utf8')
// Mesmo caminho do modo API: `traducaoConversas` passa o motivo por `motivoDeEscalada` antes da passagem.
const chip = (gravado) => origemDaPassagem({ origem: 'agente', motivo: motivoDeEscalada(gravado) }).chip

const APP = 'EasyStock.Application/'
const ATD = `${APP}Services/Atendimento/`
const UC = `${APP}UseCases/Atendimento/`

// [arquivo C#, trecho que precisa existir nele, motivo como a API grava, chip esperado]
const MOTIVOS = [
  [`${UC}EscalarConversaUseCase.cs`, '$"cliente bloqueado: {cliente.MotivoBloqueio}"',
    'cliente bloqueado: não pagou o último pedido', 'Cliente bloqueado'],
  [`${UC}Webhook/ProcessarEventoWhatsAppUseCase.cs`, '"Telefone compartilhado: confira a pessoa',
    'Telefone compartilhado: confira a pessoa e escolha o cadastro antes de continuar.', 'Telefone compartilhado'],
  [`${UC}Comanda/ComandaClienteUseCase.cs`, '"Endereço pendente. Peça o endereço',
    'Endereço pendente. Peça o endereço ao cliente e combine a entrega e o frete.', 'Endereço pendente'],
  [`${UC}Comanda/ComandaClienteUseCase.cs`, '"Entrega e frete a combinar.',
    'Entrega e frete a combinar. Confira o endereço e a seleção da comanda.', 'Entrega e frete a combinar'],
  [`${UC}Comanda/ComandaClienteUseCase.cs`, '"Cliente pediu ajuda pela comanda.',
    'Cliente pediu ajuda pela comanda. Confira a conversa e a seleção antes de continuar.', 'Ajuda no pedido'],
  [`${UC}Ocorrencias/AbrirOcorrenciaUseCase.cs`, '$"ocorrência aberta ({OcorrenciaDto.Snake(',
    'ocorrência aberta (atraso): o bolo não chegou', 'Ocorrência aberta'],
  ['EasyStock.Domain/Entities/Atendimento/Conversa.cs', '"Conversa reaberta para atendimento."',
    'Conversa reaberta para atendimento.', 'Conversa reaberta'],
  [`${UC}ChatSite/ChatSiteUseCases.cs`, '"Telefone do formulário do site já tem cadastro:',
    'Telefone do formulário do site já tem cadastro: confira a pessoa antes de atender.', 'Conferir cadastro'],
  [`${UC}Comanda/ConfirmarAlteracaoComandaUseCase.cs`, '"A alteração da comanda gerou um Pix novo',
    'A alteração da comanda gerou um Pix novo na chave da loja. Copie o código na Ficha e mande ao cliente: o anterior cobra o valor antigo.', 'Mandar o Pix novo'],
  [`${UC}Comanda/ConfirmarAlteracaoComandaUseCase.cs`, '$"A cobrança da alteração da comanda não saiu:',
    'A cobrança da alteração da comanda não saiu: faltam R$ 25,00. Use Link de pagamento na Ficha.', 'Cobrar a alteração'],
  [`${UC}Comanda/ConfirmarAlteracaoComandaUseCase.cs`, '"A alteração da comanda foi aplicada, mas o pedido foi encerrado',
    'A alteração da comanda foi aplicada, mas o pedido foi encerrado antes da cobrança. Confira o pedido na Ficha.', 'Conferir o pedido'],
  [`${UC}Comanda/ConfirmarAlteracaoComandaUseCase.cs`, '$"A loja está sem chave Pix cadastrada:',
    'A loja está sem chave Pix cadastrada: o Pix direto da alteração da comanda foi cancelado e R$ 25,00 ficam para receber na entrega.', 'Loja sem chave Pix'],
  [`${UC}Comanda/ConfirmarAlteracaoComandaUseCase.cs`, '$"Link do Mercado Pago indisponível na alteração da comanda:',
    'Link do Mercado Pago indisponível na alteração da comanda: R$ 25,00 ficam para receber na entrega.', 'Link não saiu'],
  // #3900: a assistente chama a equipe por um ponto só (`EscaladaDaAssistente`); todo motivo dela começa por "Assistente: ".
  [`${UC}Assistente/ExecutarTurnoAssistenteUseCase.cs`, '"Assistente: não consegui responder"',
    'Assistente: não consegui responder', 'Assistente'],
  [`${ATD}Assistente/FerramentasAssistenteSombra.cs`, '$"Assistente: {motivo}"',
    'Assistente: cliente pediu uma pessoa. Quer mudar a data da entrega', 'Assistente'],
]

for (const [arquivo, trecho, gravado, esperado] of MOTIVOS) {
  caso(`${esperado} ← ${gravado.slice(0, 48)}`, () => {
    assert.ok(cs(arquivo).includes(trecho), `o trecho ${trecho} sumiu de ${arquivo}: atualize o mapa em motivoDeEscalada.js`)
    const rotulo = chip(gravado)
    assert.equal(rotulo, esperado)
    assert.ok(rotulo.length <= 28 && !rotulo.includes('…'), `chip longo ou cortado: ${rotulo}`)
  })
}

caso('motivo livre gravado antes (ferramenta de escalar) segue o corte em 28 letras', () => {
  assert.equal(chip('Restrição alimentar, cliente celíaca'), 'Restrição alimentar')
  assert.equal(chip('cliente quer mudar o sabor do bolo de aniversário da filha'), 'Cliente quer mudar o sabor…')
})

// Ponto de escalada novo na API = motivo novo sem rótulo. Conte e mapeie antes de mudar o número.
caso('nenhum ponto de escalada novo na API sem rótulo curto', () => {
  const { execSync } = process.getBuiltinModule('node:child_process')
  const saida = execSync('git grep -c -E "EscalarAsync\\(|\\.Escalar\\(" -- "EasyStock.Application/*.cs" "EasyStock.Domain/*.cs"',
    { cwd: new URL(raiz).pathname.replace(/^\/([A-Za-z]:)/, '$1'), encoding: 'utf8' })
  const total = saida.trim().split('\n').reduce((soma, linha) => soma + Number(linha.split(':').pop()), 0)
  // 11: a declaração e a implementação de EscalarAsync, a fila do chat do site, os dois pontos da comanda, o aviso da
  // alteração que entrou sozinha, a ocorrência, o webhook e o ponto único da assistente (#3900).
  assert.equal(total, 11, 'mudou o número de chamadas de escalada: mapeie o motivo novo em motivoDeEscalada.js e ajuste este número')
})

console.log(`\n${ok} ok, ${falhas.length} falha(s)`)
if (falhas.length) process.exit(1)
