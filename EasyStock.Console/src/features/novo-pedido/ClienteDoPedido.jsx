import { useEffect, useState } from 'react'
import { useBuscaDeClientes, useCadastroComSelo } from '../../aplicacao/clienteDoNovoPedido'
import { useNovoPedidoDoCliente } from '../../aplicacao/novoPedidoDoCliente'
import { Botao } from '../../componentes/Botao'
import { BuscaComSugestoes } from '../../componentes/BuscaComSugestoes'
import { CampoTexto } from '../../componentes/Campo'
import { nomeExibido } from '../../dominio/nomeDoContato'
import { falhaDeLeitura, saidaDaFalha } from '../../dominio/falha'
import { seloDoCadastro, textoDoEnderecoSalvo } from '../../dominio/novoPedido'
import css from './clienteDoPedido.module.css'

const CAMPOS = [
  { campo: 'nome', rotulo: 'Nome do cadastro' },
  { campo: 'telefone', rotulo: 'Telefone do cadastro', type: 'tel', inputMode: 'tel' },
  { campo: 'email', rotulo: 'E-mail', type: 'email' },
  { campo: 'documento', rotulo: 'CPF ou CNPJ' },
]

const FalhaDeLeitura = ({ oQue, erro, repetir }) => (
  <div className={css.falhou} role="alert">
    <p className={css.erro}>{falhaDeLeitura(oQue, erro)}</p>
    {saidaDaFalha(erro) === 'repetir' && <Botao onClick={repetir}>Tentar de novo</Botao>}
  </div>
)

// #3537: topo do Novo pedido. À esquerda o combo que escolhe (ou troca) o cliente, com selo LD ou CL; ao lado, o
// cadastro e os endereços dele. `campoDoCelular` vem de quem compõe a janela: cadastro sem telefone pede o celular.
export function ClienteDoPedido({ clienteId, nome, cadastro, endereco, aoEscolherEndereco, campoDoCelular, ocupado, focarCombo = false, semCliente = false, blocoDoEndereco = null }) {
  const novoPedido = useNovoPedidoDoCliente({ daMontagem: semCliente })
  const [termo, digitar] = useState('')
  const busca = useBuscaDeClientes(termo)
  const [semCelular, pedirCelular] = useState(null)
  const escolher = (cliente) => {
    digitar('')
    pedirCelular(null)
    if (ocupado || cliente.id === clienteId) return
    if (cliente.telefone) novoPedido.iniciar(cliente.id, { nome: nomeExibido(cliente) })
    else pedirCelular(cliente)
  }
  // #3537 F12: com o Registrar no ar, a abertura de outro cliente não pode trocar o formulário.
  useEffect(() => { if (ocupado) novoPedido.cancelar() }, [ocupado])
  const { visto, tela, enderecos } = cadastro
  // O selo segue a busca (#3538) e só aparece com resposta; sem ela, "LD" seria chute.
  const doSelo = useCadastroComSelo(visto)
  const temSelo = doSelo && (doSelo.ehCliente !== undefined || doSelo.orderCount !== undefined)
  return (
    <section className={css.cliente} aria-label="Cliente do pedido" data-sem-cliente={(semCliente && !semCelular) || undefined}>
      <div className={css.busca}>
        <BuscaComSugestoes autoFocus={focarCombo} rotulo="Buscar cliente" placeholder="Nome, telefone ou documento" valor={termo} aoMudar={digitar}
          opcoes={busca.opcoes} carregando={busca.carregando} aoEscolher={escolher} />
        {busca.curta && (!clienteId || termo) && <p className={css.apoio}>Digite ao menos 3 letras do nome ou números do telefone.</p>}
        {busca.vazia && <p className={css.apoio} role="status">Nenhum cliente ativo com esta busca.</p>}
        {busca.erro && <FalhaDeLeitura oQue="Os clientes não carregaram." erro={busca.falha} repetir={busca.repetir} />}
        {!semCliente && <p className={css.atual}><>{temSelo && <span className={css.selo}>{seloDoCadastro(doSelo)}</span>}{nome}</></p>}
        {semCelular && (
          <div className={css.semCelular}>
            <p className={css.apoio} role="status">{nomeExibido(semCelular)} está sem celular no cadastro.</p>
            {campoDoCelular(semCelular, novoPedido)}
          </div>
        )}
        {novoPedido.falha && <div ref={novoPedido.refDoErro} tabIndex={-1} className={css.falhou} role="alert">
          <p className={css.erro}>{novoPedido.falha}</p>
          {novoPedido.repetir && <Botao onClick={novoPedido.repetir}>Tentar de novo</Botao>}
        </div>}
      </div>
      {semCliente && !semCelular && !novoPedido.abrindo && !novoPedido.falha && <p className={css.semEscolha}>Escolha o cliente para preencher o cadastro e o endereço.</p>}
      {/* #3537 F10: sem cliente o cadastro e o endereço aparecem, desabilitados; o motivo é um só, ao lado do combo. */}
      <div className={css.dados}>
        {cadastro.erro && <FalhaDeLeitura oQue="O cadastro do cliente não carregou." erro={cadastro.falha} repetir={cadastro.recarregar} />}
        {clienteId && !tela && !cadastro.erro && <p className={css.soLeitor} role="status">Carregando o cadastro…</p>}
        {CAMPOS.map(({ campo, rotulo, ...entrada }) => (
          <CampoTexto key={campo} {...entrada} rotulo={rotulo} autoComplete="off" value={clienteId && tela ? tela[campo] : ''} disabled={ocupado || !clienteId || !tela}
            onChange={(e) => cadastro.mudar(campo, e.target.value)} />
        ))}
      </div>
      <div className={css.colunaEndereco}>
        {enderecos.length > 0 && clienteId && (
          <fieldset className={css.enderecos} disabled={ocupado}>
            <legend>Endereço da entrega</legend>
            {[...enderecos, { id: null }].map((e) => (
              <label key={e.id ?? 'outro'}>
                <input type="radio" name="endereco-do-pedido" checked={endereco === e.id} onChange={() => aoEscolherEndereco(e.id)} />
                <span>{e.id ? textoDoEnderecoSalvo(e) : 'Outro endereço'}{e.padrao && <small> (padrão)</small>}</span>
              </label>
            ))}
          </fieldset>
        )}
        {blocoDoEndereco}
      </div>
    </section>
  )
}
