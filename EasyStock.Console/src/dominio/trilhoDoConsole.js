// Itens do trilho lateral do Console (#3004). Uma definição só, pura, para o Início, o Atendimento e os
// módulos: a mesma lista e a mesma ordem em toda rota. #3419: o trilho só tem lugares e todo item é link que navega;
// os comandos do Atendimento (Loja, Lembretes, Entregas de hoje, Gestão, Disposição, Simular) moram no próprio
// Atendimento, em vez de virar aqui links que levavam ao Balcão sem abrir o que prometiam.
//
// `onde`: 'hall' (Início), 'balcao' ou { moduloId, telaId } da rota do módulo.
// Ajuda, Tema e Sair não são itens: moram no menu da conta, no pé do trilho.
import {
  MODULOS, NOME_INICIO, NOME_RESPOSTAS_AUTOMATICAS, atalhosDiretos, ehAtalhoDireto, emOrdemDosModulos, hashDoModulo,
  moduloPorId, telasDoMenu,
} from './modulos'

export const HASH_INICIO = '#/'
// Teto de itens do trilho (#3419, medido: 12 em modo API e 7 na demonstração, só lugares; era 17 com os comandos do
// Balcão); as provas 3004 e 1839 usam o mesmo número.
export const TETO_ITENS_DO_TRILHO = 12

// "Configurações" mede ~77 px em 12 px sem espaçamento negativo e o item do trilho tem 72: o rótulo do trilho é
// "Ajustes"; o nome acessível e o `title` seguem o nome inteiro do módulo.
const ROTULO_CURTO = { configuracoes: 'Ajustes' }

const doBalcao = (onde) => onde === 'balcao'

export function itensDoTrilho({ permite = () => true, acoes = null, fonteApi = false, onde = 'hall' } = {}) {
  const rota = typeof onde === 'object' && onde ? onde : { moduloId: null, telaId: null }
  const naRespostas = rota.moduloId === 'atendimento' && rota.telaId === 'respostas'
  const noAtalho = naRespostas || ehAtalhoDireto(rota.moduloId, rota.telaId)
  const areaAtual = (id) => (doBalcao(onde) ? id === 'atendimento' : id === rota.moduloId && !noAtalho)
  const areas = emOrdemDosModulos(MODULOS)
    .filter((modulo) => permite(modulo.id) && telasDoMenu(modulo, { fonteApi, acoes }).length)
    .map((modulo) => ({ id: modulo.id, rotulo: ROTULO_CURTO[modulo.id] ?? modulo.nome, nome: modulo.nome, modulo, href: hashDoModulo(modulo.id), atual: areaAtual(modulo.id) }))
  const atalhos = atalhosDiretos({ fonteApi, acoes, permite }).map((atalho) => ({
    id: atalho.id, rotulo: atalho.nome, nome: atalho.nome, modulo: atalho.modulo, telaId: atalho.telaId, href: atalho.href,
    atual: atalho.moduloId === rota.moduloId && atalho.telaId === rota.telaId,
  }))
  const respostas = permite('atendimento') ? [{
    id: 'respostas', rotulo: NOME_RESPOSTAS_AUTOMATICAS, nome: NOME_RESPOSTAS_AUTOMATICAS, modulo: moduloPorId('atendimento'),
    telaId: 'respostas', href: hashDoModulo('atendimento', 'respostas'), atual: naRespostas,
  }] : []
  return [
    { id: 'inicio', rotulo: NOME_INICIO, nome: NOME_INICIO, href: HASH_INICIO, atual: onde === 'hall' },
    ...areas,
    ...atalhos,
    ...respostas,
  ]
}
