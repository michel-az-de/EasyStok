import { useRef, useState } from 'react'
import { flushSync } from 'react-dom'
import { gerarFichaClientePdf } from '../../../aplicacao/fichaClientePdf'
import { enviarFotoCliente, removerFotoCliente } from '../../../aplicacao/fotoCliente'
import { useFotoCliente } from '../../../aplicacao/useFotoCliente'
import { useAcessoModulos } from '../../../aplicacao/acessoModulos'
import { estaNoApp } from '../../../componentes/aplicativo'
import { Avatar } from '../../../componentes/Avatar'
import { Botao } from '../../../componentes/Botao'
import { Pilula } from '../../../componentes/Pilula'
import { AvisoQueRepete } from '../../../componentes/AvisoQueRepete'
import { baixarPdf } from '../../../componentes/pdfNoNavegador'
import { dadosDeContato, situacaoDaLinha, telefoneCadastro } from '../../../dominio/cadastros'
import { nomeExibido } from '../../../dominio/nomeDoContato'
import { quadroDoCliente } from '../../../dominio/fichaCliente'
import { falhaDeEscrita, falhaDeLeitura, saidaDaFalha } from '../../../dominio/falha'
import { avisoDeCelularBr } from '../../../dominio/validacaoDoCadastro'
import { mesPorExtenso } from '../../../dominio/formato'
import css from './cadastros.module.css'
import perfil from './perfilDoCliente.module.css'

// #2849: o topo da ficha do cliente, sempre em leitura e sempre na mesma ordem: quem é e a situação, os
// números (com as palavras da Ficha do Atendimento) e os dados de contato. O formulário fica atrás de
// "Editar dados"; quem abre a ficha quer ver a pessoa antes de mexer nela. Foto e PDF, que só existiam no
// modal do Atendimento, são daqui: valem em Cadastros, no Buscar na Casa e no Atendimento.
export function ResumoDoCliente({ dados, relacionamento, carregando, erroDasCompras, rodapeFalaDoCelular, editando, aoEditar, aoMudarFoto }) {
  // Com o relacionamento lido, a foto é a dele: removida lá, não volta pela cópia do cadastro.
  const fotoUrl = relacionamento ? relacionamento.fotoUrl ?? null : dados.fotoUrl ?? dados.detalhe?.fotoUrl ?? null
  const foto = useFotoCliente(fotoUrl)
  const [ocupado, ocupar] = useState(null)
  const [removendoFoto, removerFoto] = useState(false)
  const [erro, falhar] = useState(null)
  const { acoes } = useAcessoModulos()
  const atalhoDosPedidos = acoes.verPedidos === true && dados.orderCount > 0
  const arquivo = useRef(null)
  const refDoPdf = useRef(null)
  const situacao = situacaoDaLinha('clientes', dados, false)
  const quadro = quadroDoCliente(relacionamento)
  const nome = nomeExibido({ nome: dados.nome, telefone: telefoneCadastro(dados) })

  // #4168: na repetição a faixa fica na tela até o resultado.
  async function executar(tipo, acao, descrever, repetindo = false) {
    if (ocupado) return
    ocupar(tipo)
    if (!repetindo) falhar(null)
    try { await acao(); falhar(null) } catch (e) { falhar(descrever(e)) } finally { ocupar(null) }
  }
  const mudarFoto = (escolhido = null) => executar('foto', async () => {
    if (escolhido) await enviarFotoCliente(dados.id, escolhido)
    else await removerFotoCliente(dados.id)
    aoMudarFoto()
  }, (e) => ({ texto: falhaDeEscrita(escolhido ? 'A foto não foi salva.' : 'A foto não foi removida.', e) }))
  const baixar = (repetindo) => executar('pdf', async () => baixarPdf(await gerarFichaClientePdf(dados.id)),
    (e) => ({ texto: falhaDeLeitura('A ficha em PDF não foi baixada.', e), repete: saidaDaFalha(e) === 'repetir' && !estaNoApp() }), repetindo)

  // #4168: o histórico fica bem abaixo no celular; o atalho abre a aba Pedidos, rola até ela e leva o foco.
  function verPedidos(evento) {
    const aba = evento.currentTarget.closest('dialog')?.querySelector('[role="tab"][id$="aba-pedidos"]')
    if (!aba) return
    // Sem o flushSync a rolagem mediria o painel da aba anterior, mais curto.
    flushSync(() => aba.click())
    aba.scrollIntoView({ behavior: window.matchMedia('(prefers-reduced-motion: reduce)').matches ? 'auto' : 'smooth', block: 'start' })
    aba.focus({ preventScroll: true })
  }

  // #3249 (#3155): o principal que o Novo pedido recusa ganha o selo e o motivo no cartão, à vista em qualquer aba.
  const avisoDoTelefone = avisoDeCelularBr(telefoneCadastro(dados) ?? '')
  // #3249: o resumo é o cartão do perfil, na mesma ordem de antes: quem é, foto e PDF, os números em lista e os contatos.
  return <section className={`${css.resumoCliente} ${perfil.cartao}`} aria-label={`Resumo de ${nome}`} data-resumo-do-cliente>
    <header className={css.identidadeCliente}>
      <Avatar nome={dados.nome} foto={foto.url} tamanho="enorme" />
      <div>
        <strong>{nome}</strong>
        {situacao && <Pilula tom={situacao.tom} titulo={situacao.titulo}>{situacao.rotulo ?? situacao.texto}</Pilula>}
        {/* #3387: desde quando compra, pela primeira compra que a API leu; sem ela a linha não aparece. */}
        {relacionamento?.primeiraCompraEm && <small className={perfil.desde}>Cliente desde {mesPorExtenso(relacionamento.primeiraCompraEm)}</small>}
      </div>
    </header>
    {/* #3387: as ações do cartão numa faixa só (editar, foto e PDF), em vez de três linhas empilhadas. */}
    <div className={`${css.acoesDoResumo} ${perfil.acoes}`}>
      {aoEditar && !editando && <Botao variante="texto" icone="lapis" onClick={aoEditar}>Editar dados</Botao>}
      {aoMudarFoto && <>
        <input ref={arquivo} type="file" hidden accept="image/jpeg,image/png,image/webp" aria-label="Foto do cliente"
          onChange={(e) => { const escolhido = e.target.files?.[0]; e.target.value = ''; if (escolhido) mudarFoto(escolhido) }} />
        <Botao variante="texto" icone="camera" disabled={Boolean(ocupado)} onClick={() => arquivo.current?.click()}>{ocupado === 'foto' ? 'Salvando foto…' : fotoUrl ? 'Trocar foto' : 'Adicionar foto'}</Botao>
        {fotoUrl && (removendoFoto
          ? <>
            <Botao variante="perigo" disabled={Boolean(ocupado)} onClick={() => { removerFoto(false); mudarFoto() }}>Confirmar remoção da foto</Botao>
            <Botao variante="texto" onClick={() => removerFoto(false)}>Manter foto</Botao>
          </>
          : <Botao variante="texto" disabled={Boolean(ocupado)} onClick={() => removerFoto(true)}>Remover foto</Botao>)}
      </>}
      <Botao ref={refDoPdf} variante="texto" icone="download" disabled={Boolean(ocupado)} onClick={() => baixar(false)}>{ocupado === 'pdf' ? 'Preparando PDF…' : 'Baixar PDF'}</Botao>
    </div>
    {erro?.repete ? <AvisoQueRepete texto={erro.texto} aoRepetir={() => baixar(true)} focoDepois={refDoPdf} />
      : (erro || foto.erro) && <p role="alert" className={css.erro}>{erro?.texto || foto.erro}</p>}
    {carregando && <p role="status" className={css.legenda}>Carregando os números do cliente…</p>}
    {erroDasCompras && !carregando && <p className={css.legenda}>As compras não carregaram.</p>}
    {quadro.length > 0 && <dl className={`${css.quadroCliente} ${perfil.quadro}`} aria-label="Números do cliente">
      {/* #3387: o total comprado é o número grande do cartão; compras e ticket ficam lado a lado abaixo dele. */}
      {quadro.map(n => <div key={n.rotulo} data-destaque={n.rotulo === 'total comprado' || undefined}><dt>{n.rotulo}</dt><dd>{n.valor}</dd>
        {atalhoDosPedidos && n.rotulo.startsWith('compra') && <dd className={perfil.atalhoDosPedidos}><button type="button" onClick={verPedidos}>Ver pedidos</button></dd>}
      </div>)}
    </dl>}
    {!editando && <dl className={`${css.contatoCliente} ${perfil.contatos}`} aria-label="Dados de contato">
      {dadosDeContato(dados).map(d => <div key={d.rotulo}><dt>{d.rotulo}</dt><dd className={d.valor ? undefined : css.naoInformado}>{d.valor ?? 'Não informado'}</dd>
        {d.rotulo === 'Telefone' && avisoDoTelefone && <dd className={perfil.selo}><Pilula tom="aviso" fina titulo={avisoDoTelefone}>Sem celular para pedido</Pilula></dd>}
      </div>)}
    </dl>}
    {!editando && avisoDoTelefone && !rodapeFalaDoCelular && <p className={css.legenda}>{avisoDoTelefone}</p>}
  </section>
}
