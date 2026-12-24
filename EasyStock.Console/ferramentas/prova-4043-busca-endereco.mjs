/* eslint-disable no-console */
// Prova da issue #4043 (busca de endereço no Novo endereço da ficha do cliente): regras puras de
// dominio/buscaDeEndereco.js. Node puro, sem navegador. Escrita antes do código e vista falhar.
//
//   node ferramentas/prova-4043-busca-endereco.mjs

import assert from 'node:assert/strict'
import {
  ehCep, podeBuscar, mascaraDaBusca, numeroDoTexto, textoDaRua, rotuloDaSugestao, linhaDeApoio,
  trechoEmDestaque, paraOForm, logradourosIguais, cepConferido, azulejoDoPonto, mapaDoPonto,
  selosDeCompletude, resumoDeCompletude, TAMANHO_AZULEJO,
} from '../src/dominio/buscaDeEndereco.js'

let passou = 0
const caso = (nome, fn) => { fn(); passou += 1; console.log(`ok  ${nome}`) }

caso('reconhece CEP (com ou sem hífen) e separa do texto', () => {
  assert.equal(ehCep('01310100'), true)
  assert.equal(ehCep('01310-100'), true)
  assert.equal(ehCep('Rua Augusta'), false)
  assert.equal(ehCep('0131010'), false)
  assert.equal(ehCep('1310100a'), false)
})

caso('busca a partir de 3 caracteres de texto ou de 8 dígitos de CEP', () => {
  assert.equal(podeBuscar('ru'), false)
  assert.equal(podeBuscar('  ru '), false)
  assert.equal(podeBuscar('rua'), true)
  assert.equal(podeBuscar('013'), false, 'CEP parcial não busca')
  assert.equal(podeBuscar('01310100'), true)
  assert.equal(podeBuscar('01310-100'), true)
  assert.equal(podeBuscar(''), false)
})

caso('máscara de CEP só quando o texto é só dígito', () => {
  assert.equal(mascaraDaBusca('01310100'), '01310-100')
  assert.equal(mascaraDaBusca('0131'), '0131')
  assert.equal(mascaraDaBusca('Rua 1200'), 'Rua 1200')
})

caso('número extraído do texto digitado, sem tocar no CEP', () => {
  assert.equal(numeroDoTexto('Rua Augusta 1200'), '1200')
  assert.equal(numeroDoTexto('Av. Paulista, 1000'), '1000')
  assert.equal(numeroDoTexto('Rua Augusta'), '')
  assert.equal(numeroDoTexto('01310100'), '')
  assert.equal(textoDaRua('Rua Augusta 1200'), 'Rua Augusta')
  assert.equal(textoDaRua('Av. Paulista, 1000'), 'Av. Paulista')
})

caso('rótulo e linha de apoio da sugestão', () => {
  const s = { logradouro: 'Avenida Paulista', numero: '1000', bairro: 'Bela Vista', cidade: 'São Paulo', estado: 'SP', cep: '01310100' }
  assert.equal(rotuloDaSugestao(s), 'Avenida Paulista, 1000')
  assert.equal(rotuloDaSugestao({ ...s, numero: null }), 'Avenida Paulista')
  assert.equal(linhaDeApoio(s), 'Bela Vista · São Paulo - SP · 01310-100')
  assert.equal(linhaDeApoio({ ...s, bairro: null, cep: null }), 'São Paulo - SP')
})

caso('trecho digitado em destaque, sem acento e sem caixa', () => {
  assert.deepEqual(trechoEmDestaque('Avenida Paulista', 'pauli'), [
    { texto: 'Avenida ', destaque: false }, { texto: 'Pauli', destaque: true }, { texto: 'sta', destaque: false },
  ])
  assert.deepEqual(trechoEmDestaque('Rua São Bento', 'sao'), [
    { texto: 'Rua ', destaque: false }, { texto: 'São', destaque: true }, { texto: ' Bento', destaque: false },
  ])
  assert.deepEqual(trechoEmDestaque('Rua Augusta', 'xyz'), [{ texto: 'Rua Augusta', destaque: false }])
  assert.deepEqual(trechoEmDestaque('Rua Augusta', ''), [{ texto: 'Rua Augusta', destaque: false }])
})

caso('sugestão vira o formulário (número do texto quando a sugestão não traz)', () => {
  const s = { logradouro: 'Rua Augusta', numero: null, bairro: 'Consolação', cidade: 'São Paulo', estado: 'SP', cep: '01305000', origem: 'cep' }
  assert.deepEqual(paraOForm(s, 'Rua Augusta 1200'), {
    logradouro: 'Rua Augusta', numero: '1200', complemento: '', bairro: 'Consolação', cidade: 'São Paulo', estado: 'SP', cep: '01305000', referencia: '',
  })
  assert.equal(paraOForm({ ...s, numero: '50' }, 'Rua Augusta 1200').numero, '50', 'número da sugestão ganha')
  assert.equal(paraOForm({ ...s, origem: 'busca', cep: '01305000' }, 'Rua Augusta').cep, '', 'CEP de busca não entra sem conferir')
})

caso('comparação de logradouro sem acento, caixa e com tipo abreviado', () => {
  assert.equal(logradourosIguais('Av. Paulista', 'Avenida Paulista'), true)
  assert.equal(logradourosIguais('AVENIDA PAULÍSTA', 'avenida paulista'), true, 'sem acento e sem caixa')
  assert.equal(logradourosIguais('Avenida Paulista', 'Avenida Rebouças'), false, 'nome diferente não bate')
  assert.equal(logradourosIguais('Rua São Bento', 'R. Sao Bento'), true)
  assert.equal(logradourosIguais('R. Augusta', 'Rua Augusta'), true)
  assert.equal(logradourosIguais('Av. Paulista', 'Rua Paulista'), false)
})

caso('CEP só confirma se a segunda consulta traz a mesma rua', () => {
  const s = { logradouro: 'Av. Paulista', cep: '01310100' }
  assert.equal(cepConferido(s, [{ logradouro: 'Avenida Paulista', cep: '01310100' }]), '01310100')
  assert.equal(cepConferido(s, [{ logradouro: 'Rua Augusta', cep: '01305000' }]), null)
  assert.equal(cepConferido(s, []), null, 'serviço vazio não confirma')
})

caso('azulejo e pino para uma coordenada conhecida', () => {
  assert.equal(TAMANHO_AZULEJO, 256)
  assert.deepEqual(azulejoDoPonto(0, 0, 16), { x: 32768, y: 32768 })
  assert.deepEqual(azulejoDoPonto(0, 0, 1), { x: 1, y: 1 })
  const { x, y } = azulejoDoPonto(-23.5614, -46.6559, 16)
  assert.equal(x, 24274)
  assert.equal(y, 37183)
  const m = mapaDoPonto(0, 0, { z: 16, largura: 300, altura: 200 })
  assert.deepEqual(m.pino, { left: 150, top: 100 }, 'pino no centro do cartão')
  const centro = m.tiles.find(t => t.x === 32768 && t.y === 32768)
  assert.ok(centro, 'azulejo central presente')
  assert.equal(centro.left, 150, 'coordenada exata no canto do azulejo: o azulejo começa no pino')
  assert.equal(centro.top, 100)
  assert.ok(m.tiles.every(t => t.y >= 0 && t.x >= 0), 'sem azulejo fora do mundo')
})

caso('selos de completude e resumo para leitor de tela', () => {
  const selos = selosDeCompletude({ logradouro: 'Rua Augusta', numero: '1200', bairro: 'Consolação', cidade: 'São Paulo', cep: '' })
  assert.deepEqual(selos.map(s => [s.chave, s.preenchido]), [['rua', true], ['bairro', true], ['cidade', true], ['cep', false], ['numero', true]])
  assert.equal(resumoDeCompletude(selos), '4 de 5 dados preenchidos')
  assert.equal(resumoDeCompletude(selosDeCompletude({})), '0 de 5 dados preenchidos')
})

caso('número sugerido é o que não faz parte da rua escolhida nem vem depois de complemento', () => {
  assert.equal(numeroDoTexto('Avenida 9', 'Avenida 9 de Julho'), '', 'nº 9 é da rua')
  assert.equal(numeroDoTexto('Rua 25', 'Rua 25 de Março'), '', 'nº 25 é da rua')
  assert.equal(numeroDoTexto('Rodovia BR 101', 'Rodovia BR 101'), '', 'nº 101 é da rodovia')
  assert.equal(numeroDoTexto('Rua Augusta 1200 ap 3', 'Rua Augusta'), '1200', 'ap 3 é complemento')
  assert.equal(numeroDoTexto('Rua Augusta ap 3', 'Rua Augusta'), '', 'só complemento não sugere')
  assert.equal(numeroDoTexto('Avenida Paulista 1000', 'Avenida Paulista'), '1000')
  assert.equal(numeroDoTexto('Rua 25 de Março 150', 'Rua 25 de Março'), '150')
  assert.equal(numeroDoTexto('Avenida Paulista, 1578 ap 12', 'Avenida Paulista'), '1578')
  assert.equal(numeroDoTexto('Paulista', 'Avenida Paulista'), '')
  assert.equal(numeroDoTexto('01310100', 'Avenida Paulista'), '', 'CEP não é número da rua')
  assert.equal(paraOForm({ logradouro: 'Avenida 9 de Julho', numero: null, origem: 'busca', cep: null, bairro: '', cidade: '', estado: '' }, 'Avenida 9').numero, '')
})

caso('CEP sem logradouro: título com o CEP e linha com cidade e UF', () => {
  const s = { logradouro: null, numero: null, bairro: null, cidade: 'Cidade Única', estado: 'UF', cep: '01000000' }
  assert.equal(rotuloDaSugestao(s), 'CEP 01000-000')
  assert.equal(linhaDeApoio(s), 'Cidade Única - UF')
})

caso('conferência do CEP compara rua e cidade, sem acento e sem caixa', () => {
  const s = { logradouro: 'Rua São Paulo', cidade: 'Santos', cep: '11000000' }
  assert.equal(cepConferido(s, [{ logradouro: 'Rua São Paulo', cidade: 'Osasco', cep: '06000000' }]), null, 'mesma rua em outra cidade não confirma')
  assert.equal(cepConferido(s, [{ logradouro: 'R. Sao Paulo', cidade: 'SANTOS', cep: '11000000' }]), '11000000')
})

caso('número da casa não vem de nome de rua, complemento, CEP nem sobra ambígua (#4043 revisão 2)', () => {
  assert.equal(numeroDoTexto('Avenida 9 de Julho 1200', 'Avenida Nove de Julho'), '1200', 'nove de julho: 9 é nome da rua')
  assert.equal(numeroDoTexto('Rua 13 de Maio', 'Rua Treze de Maio'), '', '13 seguido de Maio é nome da rua')
  assert.equal(numeroDoTexto('Rua 25 de Março 150', 'Rua Vinte e Cinco de Março'), '150')
  assert.equal(numeroDoTexto('Rodovia BR 101 km 5', 'Rodovia BR-101'), '', '101 é da rodovia e 5 vem após km')
  assert.equal(numeroDoTexto('Rua Augusta apt 3', 'Rua Augusta'), '', 'apt 3 é complemento')
  assert.equal(numeroDoTexto('Rua Augusta torre 2', 'Rua Augusta'), '', 'torre 2 é complemento')
  assert.equal(numeroDoTexto('Rua 1 quadra 5 lote 3', 'Rua 1'), '', 'quadra e lote são complemento')
  assert.equal(numeroDoTexto('Rua Augusta 01305 000', 'Rua Augusta'), '', 'CEP com espaço não é número')
  assert.equal(numeroDoTexto('Rua Augusta 1000A', 'Rua Augusta'), '1000A', 'sufixo de uma letra vale')
  assert.equal(numeroDoTexto('Avenida Paulista 1000', 'Avenida Paulista'), '1000')
  assert.equal(numeroDoTexto('Rua Augusta 1200 ap 3', 'Rua Augusta'), '1200')
  assert.equal(numeroDoTexto('Avenida 9', 'Avenida 9 de Julho'), '')
  assert.equal(numeroDoTexto('Rua 12 e 14', 'Rua Doze'), '', 'dois candidatos sem rua: vazio')
})

console.log(`\n${passou} casos verdes`)
