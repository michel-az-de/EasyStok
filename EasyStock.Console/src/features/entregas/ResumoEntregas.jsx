import { Botao } from '../../componentes/Botao'
import { BotaoIcone } from '../../componentes/BotaoIcone'
import { Icone } from '../../componentes/Icone'
import { Pilula } from '../../componentes/Pilula'
import { useAtendimento, useCatalogo } from '../../aplicacao/contextos'
import { ocupacaoDeHoje, resumoDeHoje } from '../../dominio/entrega'
import css from './entregas.module.css'

// Resumo do topo: "12h30: 2 de 4". A capacidade da operação é a coisa que ela
// mais teme estourar (áudio 05, D9), e informação que só existe depois de dois
// cliques é informação que não existe numa cozinha.
//
// Em tela estreita as pílulas somem por CSS e sobra o botão: o topo não pode virar
// parede de texto na tela pequena.
export function ResumoEntregas({ aoAbrir, noTrilho = false, classeItem, classeSelo }) {
  const { conversas, agora } = useAtendimento()
  const { janelas, cardapio } = useCatalogo()

  const ocupacoes = ocupacaoDeHoje(janelas, conversas, agora, null, cardapio)
  // Só entra na barra a janela que aperta. Listar as quatro faixas fazia o topo
  // quebrar em duas linhas, e capacidade folgada não muda decisão nenhuma.
  const apertadas = resumoDeHoje(ocupacoes).filter((j) => j.estourou || j.chave === 'cheia')

  // No trilho lateral (desktop), a janela estourada vira selo vermelho no
  // próprio ícone de Entregas: continua visível sem clique, como a seção pede.
  if (noTrilho) {
    const texto = apertadas.map((j) => j.texto).join(', ')
    return (
      <Botao variante="texto" className={classeItem} onClick={aoAbrir} title={texto ? `Entregas, ${texto}` : 'Entregas'}>
        <Icone nome="moto" tamanho={24} />
        <span>Entregas</span>
        {apertadas.length > 0 && <Pilula contagem={apertadas[0].texto.split('·').pop().trim()} tom="perigo" className={classeSelo} aria-hidden="true" />}
      </Botao>
    )
  }

  return (
    <div className={css.resumo}>
      {/* Ocupação é número, não estado que pede ação: sai em texto, e só a
          janela estourada ganha peso e cor. */}
      {apertadas.length > 0 && <span className={css.chips}>
        {apertadas.map((janela) => (
          <span key={janela.id} className={css.chipCheio}>{janela.texto}</span>
        ))}
      </span>}
      <BotaoIcone rotulo="Entregas" icone="bicicleta" onClick={aoAbrir} />
    </div>
  )
}
