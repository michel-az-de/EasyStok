// Prova de "Horários e mensagens" (#3677), reescrita na #3745: sem o Assistente, a aba fica com dois blocos que a
// dona decide, na ordem em que decide: a loja agora (aberta ou fechada, à mão ou pelo horário) e as mensagens de
// quando a loja não atende. Cada bloco tem um único Salvar, a linguagem é de loja e nada volta do Assistente.
import assert from 'node:assert/strict'
import { readFileSync } from 'node:fs'

const ler = (caminho) => readFileSync(new URL(`../${caminho}`, import.meta.url), 'utf8')
const jsx = ler('src/features/gestao/atendimento/AbaAtendimento.jsx')
const css = ler('src/features/gestao/atendimento/abaAtendimento.module.css')

// Blocos pelo que a dona decide, na ordem em que ela decide.
const blocos = ['Loja agora', 'Quando a loja não atende']
const posicoes = blocos.map((bloco) => jsx.indexOf(`>${bloco}<`))
posicoes.forEach((p, i) => assert.ok(p > 0, `bloco ausente: ${blocos[i]}`))
assert.ok(posicoes[0] < posicoes[1], 'Loja agora vem antes das mensagens')
assert.match(jsx, /<LojaAgora horariosAtendimento=\{horariosAtendimento\} [^>]*\/>\s*\{acoes\.editarAtendimento === true \? <>\s*<MensagemDeLojaFechada [^>]*\/>\s*<OperacaoDoAtendimento \/>/, 'a aba monta Loja agora e, para quem edita, a mensagem e a operação')

// Loja agora: estado em uma palavra, o motivo (manual ou pelo horário) e as ações por permissão.
assert.match(jsx, /\{aberta \? 'Aberta' : 'Fechada'\}/, 'a pílula diz Aberta ou Fechada')
assert.match(jsx, /'Segue os horários da semana\.'/, 'falta dizer quando a loja segue o horário')
assert.match(jsx, /manualmente, sem seguir os horários da semana/, 'falta dizer quando a loja foi mexida à mão')
assert.match(jsx, /acoes\.controlarLoja === true && <Botao/, 'abrir ou fechar a loja exige controlarLoja')
assert.match(jsx, /\{aberta \? 'Fechar loja agora' : 'Abrir loja agora'\}/)
// Polimento das telas: o botão deixou de ficar desligado e só existe com a loja mexida à mão.
assert.match(jsx, /acoes\.editarAtendimento === true && lojaAberta != null && <Botao[^>]*onClick=\{voltarAoHorario\}>\s*Voltar a seguir o horário/, 'voltar ao horário só vale com a loja mexida à mão')
assert.match(jsx, /Peça à administração da loja para alterar horários e mensagem\./, 'quem não edita lê o motivo')

// Quando a loja não atende: só a mensagem que o site mostra com a loja fechada à mão, com limite.
assert.match(jsx, /rotulo="Loja fechada manualmente"/, 'campo ausente: Loja fechada manualmente')
assert.equal((jsx.match(/limite=\{TAMANHO_MENSAGEM\}/g) ?? []).length, 1, 'a mensagem tem limite')
// #3745: a resposta automática de fora do horário saiu, e ninguém mais lê este texto.
assert.doesNotMatch(jsx, /Fora do horário|mensagemForaDoHorario|\{abre\}/, 'voltou a mensagem de fora do horário')

// Um único botão de salvar e um de desfazer.
assert.equal((jsx.match(/Salvar mensagem\b/g) ?? []).length, 1, 'deve haver um único Salvar mensagem')
assert.equal((jsx.match(/Desfazer edição da mensagem\b/g) ?? []).length, 1)

// #3745: o Assistente saiu; nada dele volta nesta aba.
for (const termo of ['Assistente', 'Como ele fala', 'Quanto ele oferece', 'Quando chama você', 'Prévia', 'FRASE_ESPERA_PADRAO']) {
  assert.equal(jsx.includes(termo), false, `voltou do atendimento automático: ${termo}`)
}
// Linguagem sem termo técnico. Exceção conhecida e visível: o rótulo "Modelo de retomada (WhatsApp)".
const visivel = jsx.replace('rotulo="Modelo de retomada (WhatsApp)"', '').toLowerCase()
for (const termo of ['regex', 'sublinhado', 'modelo de retomada', 'template']) {
  assert.equal(visivel.includes(termo), false, `termo técnico visível: ${termo}`)
}

// Nada de borda lateral de destaque (regra fixa do Felipe).
assert.equal(/border-left\s*:\s*(?!0)/.test(css), false, 'border-left de destaque proibido')

console.log('ok  prova-3677-horarios-dona')
