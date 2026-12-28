import { useState } from 'react'
import { Modal } from '../../../componentes/Modal'
import { Botao } from '../../../componentes/Botao'
import { BotaoIcone } from '../../../componentes/BotaoIcone'
import { Vazio } from '../../../componentes/Vazio'
import { CampoTexto } from '../../../componentes/Campo'
import { EsqueletoDeLista } from '../../../componentes/Esqueleto'
import { Pilula } from '../../../componentes/Pilula'
import { Linha, Linhas } from '../../../componentes/Linhas'
import { MenuDeAcoes } from '../../../componentes/MenuDeAcoes'
import { TopoDaTela } from '../../../componentes/TopoDaTela'
import { Explicacao } from '../../../componentes/Explicacao'
import { useMidia } from '../../../hooks/useMidia'
import { useSecoesCardapioApi } from '../../../aplicacao/useSecoesCardapioApi'
import { resumoCategoriasAntigas } from '../../../aplicacao/gestaoSecoes'
import { useAcessoModulos } from '../../../aplicacao/acessoModulos'
import { algumPassaDoLimite } from '../../../componentes/limiteDoCampo'
// #2792: o limite de 100 (espelha o servidor) avisa no campo e trava o envio, em vez de cortar o texto colado.
import css from './abaCardapio.module.css'
import chave from './gestaoCardapio.module.css'

// M1 › Categorias (M1.3, #1483). As categorias que o cliente vê no site e que agrupam a comanda,
// na ordem que ela define. Renomear, esconder (sem apagar os pratos), subir/descer e excluir só a
// vazia, depois de confirmar (#2656: o Excluir parado diz o motivo e o Ocultar nomeia a categoria). "Converter as categorias antigas" cria uma categoria por texto livre que os pratos já
// tinham e liga cada prato a ela; pode rodar de novo sem duplicar. #1803: enquanto houver prato só
// com o texto antigo, a tela diz quais categorias são e o que a conversão faz (prévia do servidor).
export function LinhaCategoria({ secao, primeira, ultima, gestao }) {
  const [editando, setEditando] = useState(false)
  const [excluindo, setExcluindo] = useState(false)
  const [nome, setNome] = useState(secao.nome)
  const [ocupado, setOcupado] = useState(false)
  const celular = useMidia('(max-width: 759px)')

  const fazer = (acao) => {
    if (ocupado) return Promise.resolve(false)
    setOcupado(true)
    return Promise.resolve(acao()).finally(() => setOcupado(false))
  }

  // No celular a ordem fica no menu da linha: cinco ícones espremiam o nome da categoria.
  const ordem = [
    { chave: 'subir', rotulo: `Subir ${secao.nome}`, icone: 'chevron-up', desabilitado: primeira || ocupado, aoEscolher: () => fazer(() => gestao.mover(secao.id, 'subir')) },
    { chave: 'descer', rotulo: `Descer ${secao.nome}`, icone: 'chevron-down', desabilitado: ultima || ocupado, aoEscolher: () => fazer(() => gestao.mover(secao.id, 'descer')) },
  ]

  const salvar = (evento) => {
    evento.preventDefault()
    fazer(() => gestao.renomear(secao.id, nome)).then((ok) => { if (ok !== false) setEditando(false) })
  }

  return (
    <Linha
      nivel="h3"
      titulo={secao.nome}
      apoio={<>{secao.itens === 1 ? '1 prato' : `${secao.itens} pratos`}{!secao.visivel && <> <Pilula tom="neutro" fina>Oculta no site</Pilula></>}</>}
      aria-busy={ocupado}
      acoes={<>
        {!celular && ordem.map((o) => <BotaoIcone key={o.chave} icone={o.icone} rotulo={o.rotulo} disabled={o.desabilitado} onClick={o.aoEscolher} />)}
        <BotaoIcone icone="lapis" rotulo={`Renomear ${secao.nome}`} disabled={ocupado} aria-haspopup="dialog"
          onClick={() => { setNome(secao.nome); gestao.fecharAviso(); setEditando(true) }} />
        {/* O mesmo interruptor "No site" dos Itens: o ícone de olho riscado se lia como "já está oculta". */}
        <label className={chave.hoje}>
          <input type="checkbox" checked={secao.visivel} disabled={ocupado} aria-label={`No site: ${secao.nome}`}
            onChange={() => fazer(() => gestao.alternarVisivel(secao.id))} />
          <span>No site</span>
        </label>
        <MenuDeAcoes rotulo={`Mais opções de ${secao.nome}`} itens={[...(celular ? ordem : []), {
          chave: 'excluir', rotulo: `Excluir ${secao.nome}`, icone: 'lixeira', tom: 'perigo',
          desabilitado: ocupado || secao.itens > 0,
          motivo: secao.itens > 0 ? 'Mude os pratos de categoria antes de excluir' : undefined,
          aoEscolher: () => { gestao.fecharAviso(); setExcluindo(true) },
        }]} />
      </>}
    >
      {editando && <Modal titulo={`Renomear ${secao.nome}`} aoFechar={ocupado ? undefined : () => setEditando(false)}>
        <form className={css.resumo} onSubmit={salvar}>
          <CampoTexto
            rotulo="Nome da categoria"
            aria-label={`Novo nome de ${secao.nome}`}
            value={nome}
            disabled={ocupado}
            limite={100}
            onChange={(e) => setNome(e.target.value)}
          />
          {gestao.aviso && <p role="alert" className={css.aviso}>{gestao.aviso}</p>}
          <div className={css.acoes}><Botao disabled={ocupado} onClick={() => setEditando(false)}>Cancelar</Botao><Botao tipo="submit" variante="primario" disabled={ocupado || !nome.trim() || algumPassaDoLimite([nome, 100])}>Salvar nome</Botao></div>
        </form>
      </Modal>}
      {/* #3637: um toque no menu apagava a categoria. */}
      {excluindo && <Modal titulo={`Excluir ${secao.nome}?`} aoFechar={ocupado ? undefined : () => setExcluindo(false)} segurarFechamento={ocupado}
        rodape={<><Botao disabled={ocupado} onClick={() => setExcluindo(false)}>Cancelar</Botao><Botao variante="perigo" disabled={ocupado || secao.itens > 0}
          onClick={() => { gestao.fecharAviso(); fazer(() => gestao.excluir(secao.id)).then((ok) => { if (ok !== false) setExcluindo(false) }) }}>{ocupado ? 'Excluindo…' : 'Excluir'}</Botao></>}>
        {gestao.aviso
          ? <p role="alert" className={css.aviso}>{gestao.aviso}</p>
          : <p>{secao.itens > 0 ? 'Mude os pratos de categoria antes de excluir.' : 'A categoria sai do cardápio. Nenhum prato está nela.'}</p>}
      </Modal>}
    </Linha>
  )
}

export function AbaCategoriasApi() {
  const { acoes } = useAcessoModulos()
  const gestao = useSecoesCardapioApi({ comPrevia: acoes.editarCardapio === true })
  const antigas = resumoCategoriasAntigas(gestao.previa)
  const [nova, setNova] = useState('')
  const [criando, setCriando] = useState(false)
  const [cadastroAberto, setCadastroAberto] = useState(false)
  const [convertendo, setConvertendo] = useState(false)

  const converter = () => {
    setConvertendo(true)
    Promise.resolve(gestao.migrar()).finally(() => setConvertendo(false))
  }

  const criar = (evento) => {
    evento.preventDefault()
    if (criando || !nova.trim()) return
    setCriando(true)
    Promise.resolve(gestao.criar(nova)).then((ok) => { if (ok !== false) { setNova(''); setCadastroAberto(false) } }).finally(() => setCriando(false))
  }

  if (gestao.estado === 'carregando') return <EsqueletoDeLista linhas={4} altura="calc(var(--toque) * 2)">Carregando as categorias…</EsqueletoDeLista>
  if (gestao.estado === 'erro' && gestao.secoes.length === 0) {
    if (gestao.semLoja) return <Vazio icone="globo" titulo="A loja online ainda não está ligada">A loja online desta empresa ainda não está ligada. Peça ao suporte do EasyStok para ligar.</Vazio>
    return (
      <Vazio icone="alerta" role="alert" titulo="Não foi possível carregar as categorias"
        acao={<Botao icone="refresh-cw" onClick={gestao.recarregar}>Tentar de novo</Botao>}>
        {gestao.erro}
      </Vazio>
    )
  }

  if (acoes.editarCardapio !== true) return (
    <div className={css.aba}>
      {gestao.estado === 'erro' && <p className={css.aviso} role="alert">
        As categorias não foram atualizadas. A lista abaixo pode estar desatualizada. {gestao.erro}
        {' '}<Botao variante="texto" icone="refresh-cw" onClick={gestao.recarregar}>Recarregar categorias</Botao>
      </p>}
      <p className={css.descricao}>Seu perfil permite apenas consultar as categorias.</p>
      {gestao.secoes.length === 0 ? <p>Nenhuma categoria cadastrada.</p> : (
        <Linhas colunas aria-label="Categorias">{gestao.secoes.map((secao) => (
          <Linha key={secao.id} nivel="h3" titulo={secao.nome} apoio={`${secao.itens} ${secao.itens === 1 ? 'prato' : 'pratos'}`} />
        ))}</Linhas>
      )}
    </div>
  )
  return (
    <div className={css.aba}>
      {gestao.estado === 'erro' && <p className={css.aviso} role="alert">
        As categorias não foram atualizadas. A lista abaixo pode estar desatualizada. {gestao.erro}
        {' '}<Botao variante="texto" icone="refresh-cw" onClick={gestao.recarregar}>Recarregar categorias</Botao>
      </p>}
      <TopoDaTela>
        <Explicacao rotulo="Sobre ocultar e excluir categorias">
          <p>A ordem desta lista é a do site e do pedido. Ocultar tira a categoria inteira do site sem apagar os pratos. Só dá para excluir categoria vazia.</p>
        </Explicacao>
        {!antigas && !gestao.previa && (
          <MenuDeAcoes rotulo="Mais opções das categorias" ocupado={convertendo} disabled={convertendo} itens={[{
            chave: 'converter', rotulo: convertendo ? 'Convertendo…' : 'Converter as categorias antigas', icone: 'refresh-cw',
            desabilitado: convertendo, aoEscolher: converter,
          }]} />
        )}
        <Botao variante={antigas ? undefined : 'primario'} icone="mais" aria-haspopup="dialog" onClick={() => { gestao.fecharAviso(); setCadastroAberto(true) }}>Nova categoria</Botao>
      </TopoDaTela>

      {antigas && (
        <section className={css.antigas} aria-labelledby="categorias-antigas" aria-describedby="resumo-antigas">
          <div className={css.cabecalhoAntigas}>
            <h3 id="categorias-antigas" className={css.tituloSecao}>{antigas.titulo}</h3>
            <Pilula tom="aviso">Conversão pendente</Pilula>
          </div>
          <p id="resumo-antigas" className={css.descricao}>{antigas.subtitulo}<span className="sr"> {antigas.texto}</span></p>
          <ul className={css.nomesAntigos}>{antigas.nomes.map((nome) => <li key={nome}>{nome}</li>)}</ul>
          <div className={css.converter}>
            <p id="efeito-conversao" className={css.descricao}>{antigas.efeito}</p>
            <Botao variante="primario" disabled={convertendo}
              aria-describedby="efeito-conversao" onClick={converter}>
              {convertendo ? 'Convertendo…' : antigas.botao}
            </Botao>
          </div>
        </section>
      )}

      {gestao.aviso && (
        <output className={css.aviso}>
          {gestao.aviso} <Botao variante="texto" onClick={gestao.fecharAviso}>Fechar</Botao>
        </output>
      )}

      {cadastroAberto && <Modal titulo="Nova categoria do cardápio" aoFechar={criando ? undefined : () => setCadastroAberto(false)}><form className={`${css.campos} ${css.formulario} ${css.cadastroCurto}`} onSubmit={criar}>
        <CampoTexto
          rotulo="Nome da nova categoria"
          placeholder="Nova categoria (ex.: Massas)"
          limite={100}
          value={nova}
          disabled={criando}
          onChange={(e) => setNova(e.target.value)}
        />
        {gestao.aviso && <p className={css.aviso} role="alert">{gestao.aviso}</p>}
        <Botao tipo="submit" variante="primario" icone="plus" disabled={criando || !nova.trim() || algumPassaDoLimite([nova, 100])}>{criando ? 'Criando…' : 'Criar categoria'}</Botao>
      </form></Modal>}

      {gestao.secoes.length === 0 ? (!antigas && (
        <p className={css.descricao}>
          {gestao.previa
            ? 'Nenhuma categoria ainda, e nenhum prato com categoria antiga. Crie a primeira em Nova categoria.'
            : 'Nenhuma categoria ainda. Crie uma ou converta as categorias antigas dos pratos.'}
        </p>
      )) : (
        <Linhas colunas className={css.categorias} aria-label="Categorias">
          {gestao.secoes.map((secao, indice) => (
            <LinhaCategoria
              key={secao.id}
              secao={secao}
              primeira={indice === 0}
              ultima={indice === gestao.secoes.length - 1}
              gestao={gestao}
            />
          ))}
        </Linhas>
      )}
    </div>
  )
}
