// Prova do redesenho de "Horários e mensagens" (#3677): a dona decide por grupos, lê linguagem de loja,
// vê a prévia da mensagem e tem um único Salvar com estado. Os contratos que outras provas leem continuam
// nos mesmos rótulos (ver o plano D15 e prova-1653-configuracoes.mjs).
import assert from 'node:assert/strict'
import { readFileSync } from 'node:fs'

const ler = (caminho) => readFileSync(new URL(`../${caminho}`, import.meta.url), 'utf8')
const jsx = ler('src/features/gestao/atendimento/AbaAtendimento.jsx')
const css = ler('src/features/gestao/atendimento/abaAtendimento.module.css')

// Grupos pelo que a dona decide, na ordem em que ela decide.
for (const grupo of ['Assistente ligado', 'Como ele fala', 'Quanto ele oferece', 'Quando chama você', 'Horários e preparo']) {
  assert.match(jsx, new RegExp(`>${grupo}<|'${grupo}'|"${grupo}"`), `grupo ausente: ${grupo}`)
}

// Prévia do que o cliente lê, montada como SaudacaoAtendimento.Montar no primeiro contato: {nome} sai vazio,
// {link} vira o link, e nem {dona} nem "a equipe" são trocados (o servidor não troca, revisão da PR #3679).
assert.match(jsx, /Prévia/, 'falta a prévia da mensagem')
assert.match(jsx, /replaceAll\('\{nome\}', ''\)/, 'a prévia deve tirar {nome} como o servidor faz no primeiro contato')
assert.match(jsx, /replaceAll\('\{link\}'/, 'a prévia deve trocar {link}')
assert.equal(/replaceAll\('\{dona\}'|replaceAll\('a equipe'/.test(jsx), false, 'a prévia não pode trocar o que o servidor não troca')
assert.match(jsx, /FRASE_ESPERA_PADRAO/, 'a prévia deve anexar só a frase de espera escrita pela loja')
// A constante do Console é a mesma do servidor: mudar uma sem a outra quebra a prévia.
const dominio = readFileSync(new URL('../../EasyStock.Domain/Entities/Atendimento/ConfiguracaoAtendimento.cs', import.meta.url), 'utf8')
const padraoServidor = dominio.match(/FraseEsperaPadrao = "([^"]+)"/)?.[1]
assert.ok(padraoServidor && jsx.includes(`FRASE_ESPERA_PADRAO = '${padraoServidor}'`), 'FRASE_ESPERA_PADRAO difere de ConfiguracaoAtendimento.FraseEsperaPadrao')
// {dona} só vale nas mensagens de escalada e encaminhamento (MoldeMensagemContato); a dica não pode mandar usar na saudação.
assert.equal(/nas mensagens abaixo, escreva \{dona\}/.test(jsx), false, 'dica de {dona} induz uso na saudação, que não troca {dona}')

// Linguagem sem termo técnico nas dicas e rótulos novos. Exceção conhecida e visível: o rótulo "Modelo de
// retomada (WhatsApp)" e o `pattern` do campo são contrato da prova-1653-configuracoes (props.rotulo e
// props.pattern); trocar o rótulo pede mudar aquela prova junto, fora desta PR.
const visivel = jsx
  .replace('rotulo="Modelo de retomada (WhatsApp)"', '')
  .replace('pattern="[a-z0-9_]+"', '')
for (const termo of ['modelo de retomada', 'regex', 'sublinhado']) {
  assert.equal(visivel.includes(termo), false, `termo técnico visível: ${termo}`)
}
assert.equal(visivel.includes('Modelo de retomada (WhatsApp)'), false, 'rótulo técnico fora do contrato')

// Um único botão de salvar para a tela de configuração.
assert.equal((jsx.match(/Salvar configuração/g) ?? []).length, 1, 'deve haver um único Salvar configuração')

// Nada de borda lateral de destaque (regra fixa do Felipe).
assert.equal(/border-left\s*:\s*(?!0)/.test(css), false, 'border-left de destaque proibido')

// #3680: o servidor tira a frase de espera quando o cliente só cumprimenta (#2885) e manda a mensagem de loja
// fechada fora do horário. A prévia mostra os dois casos de saudação e avisa do horário, sem prometer mais.
assert.match(jsx, /Se o cliente só cumprimenta/, 'falta o caso da saudação sozinha, sem a frase de espera')
assert.match(jsx, /Se o cliente já pergunta algo/, 'falta o caso da saudação com a frase de espera')
assert.match(jsx, /const previaSoCumprimento = saudacaoMontada\.trim\(\)/, 'a saudação sozinha não pode levar a frase de espera')
assert.match(jsx, /const separaCumprimento = form\.ativo/, 'com o Assistente desligado o oi também leva a frase de espera (portões)')
assert.match(jsx, /Fora do horário ou com a loja fechada, vai a mensagem de Quando a loja não atende/, 'a prévia deve avisar que fora do horário vai outra mensagem')
