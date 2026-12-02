// #3574: massa do Caixa do dia no formato de `api/caixa/dia` e `api/caixa/fechamentos`, com números de loja de verdade.
// Determinística por data: a mesma captura sai igual em qualquer máquina. O relógio da página fica em `hoje` 17:40.
// Cenários do dia de hoje: aberto (padrão), sem-abertura, fechado.

const FUSO = '-03:00'
const iso = (data, hora, minuto) => new Date(`${data}T${String(hora).padStart(2, '0')}:${String(minuto).padStart(2, '0')}:00${FUSO}`).toISOString()
const somarDias = (data, n) => new Date(Date.parse(`${data}T12:00:00Z`) + n * 86400000).toISOString().slice(0, 10)
const r2 = (v) => Math.round(v * 100) / 100
export const HORA_DO_RELOGIO = { hora: 17, minuto: 40 }

// Gerador pequeno e determinístico (mulberry32) a partir da data.
function sorteio(data) {
  let a = [...data].reduce((s, c) => (s * 31 + c.charCodeAt(0)) >>> 0, 7)
  return () => { a |= 0; a = (a + 0x6d2b79f5) | 0; let t = Math.imul(a ^ (a >>> 15), 1 | a); t = (t + Math.imul(t ^ (t >>> 7), 61 | t)) ^ t; return ((t ^ (t >>> 14)) >>> 0) / 4294967296 }
}

const CLIENTES = ['Ana Paula', 'Marcos Vieira', 'Juliana Souza', 'Roberto Lima', 'Carla Mendes', 'Fernanda Rocha', 'Pedro Alves', 'Luiza Martins']
const METODOS = [['pix', 0.5], ['dinheiro', 0.2], ['credito', 0.18], ['debito', 0.12]]
// Peso de cada hora: café da manhã, almoço e fim de tarde.
const PESO_DA_HORA = { 7: 0.4, 8: 1.2, 9: 1.4, 10: 0.9, 11: 1.3, 12: 1.8, 13: 1.4, 14: 0.7, 15: 0.8, 16: 1.1, 17: 1.6, 18: 1.7, 19: 1.0, 20: 0.5 }

function diaGerado(data, { ate = 21, escala = 1, situacao = 'fechado' } = {}) {
  const r = sorteio(data)
  const linhasExtras = []
  let numero = 1
  for (const [hora, peso] of Object.entries(PESO_DA_HORA)) {
    if (Number(hora) >= ate) continue
    const quantos = Math.round(peso * escala * (2 + r() * 2))
    for (let i = 0; i < quantos; i++) {
      const sorte = r()
      let soma = 0
      const metodo = METODOS.find(([, p]) => (soma += p) >= sorte)?.[0] ?? 'pix'
      const venda = r() < 0.25
      const valor = r2(venda ? 8 + r() * 30 : 28 + r() * 140)
      const minuto = Math.floor(r() * 60)
      if (Number(hora) === ate - 1 && minuto > HORA_DO_RELOGIO.minuto - 20) continue
      linhasExtras.push(venda
        ? { hora: iso(data, Number(hora), minuto), tipo: 'venda', valor, descricao: 'Venda no balcão', metodo, origem: 'Venda' }
        : { hora: iso(data, Number(hora), minuto), tipo: 'pagamento', valor, descricao: '', metodo, origem: 'Pedido', pedidoNumeroDoDia: numero++, clienteNome: CLIENTES[Math.floor(r() * CLIENTES.length)] })
    }
  }
  // Uma venda sem forma de pagamento (pedido entregue pelo PWA, #1630).
  if (r() < 0.6) linhasExtras.push({ hora: iso(data, 11, 12), tipo: 'venda', valor: 42, descricao: 'Pedido entregue', metodo: null, origem: 'Venda' })
  const saldoInicial = 150
  const mov = (n, tipo, valor, categoria, metodo, descricao, hora, minuto, extra = {}) => ({
    id: `${data.replaceAll('-', '')}-0000-4000-8000-${String(n).padStart(12, '0')}`, tipo, valor, categoria, metodo, descricao,
    dataMovimento: iso(data, hora, minuto), registradoPorNome: 'Dona de teste', ...extra,
  })
  const movimentos = situacao === 'sem-abertura' ? [] : [
    mov(1, 'abertura', saldoInicial, 'Abertura de caixa', 'dinheiro', '', 7, 2),
    mov(2, 'entrada', 100, 'Suprimento', 'dinheiro', 'Troco do cofre', 9, 40),
    mov(3, 'saida', r2(70 + r() * 60), 'Insumos', 'dinheiro', 'Ovos da granja', 10, 15),
    mov(4, 'saida', 138, 'Gás', 'pix', 'Botijão P13', 14, 5),
    ...(ate > 15 ? [mov(5, 'saida', 300, 'Sangria', 'dinheiro', 'Para o cofre', 15, 30)] : []),
    ...(ate > 16 ? [mov(6, 'saida', 45, 'Entregador', 'dinheiro', 'Corrida extra', 16, 20, { estornadoEm: iso(data, 16, 25), estornadoPorNome: 'Dona de teste', motivoEstorno: 'Lançado em dobro' })] : []),
    mov(7, 'entrada', 60, 'Encomenda', 'pix', 'Sinal do bolo da Carla', 11, 50),
  ]
  const vivos = movimentos.filter((m) => !m.estornadoEm)
  const soma = (lista) => r2(lista.reduce((s, x) => s + x.valor, 0))
  const totalVendas = soma(linhasExtras.filter((l) => l.origem === 'Venda'))
  const totalPagamentosPedidos = soma(linhasExtras.filter((l) => l.origem === 'Pedido'))
  const totalEntradasExtras = soma(vivos.filter((m) => m.tipo === 'entrada'))
  const totalSaidasExtras = soma(vivos.filter((m) => m.tipo === 'saida'))
  const inicial = situacao === 'sem-abertura' ? 0 : saldoInicial
  const saldoEsperado = r2(inicial + totalVendas + totalPagamentosPedidos + totalEntradasExtras - totalSaidasExtras)
  const fechado = situacao === 'fechado'
  const dinheiro = r2(inicial + soma(linhasExtras.filter((l) => l.metodo === 'dinheiro'))
    + soma(vivos.filter((m) => m.tipo === 'entrada' && m.metodo === 'dinheiro')) - soma(vivos.filter((m) => m.tipo === 'saida' && m.metodo === 'dinheiro')))
  const fechamento = fechado ? {
    id: `f${data.replaceAll('-', '')}-0000-4000-8000-000000000000`, data, saldoInicial: inicial, totalVendas, totalPagamentosPedidos, totalEntradasExtras, totalSaidasExtras,
    saldoFinal: saldoEsperado, dinheiroNaGaveta: r2(dinheiro + (r() < 0.3 ? -r2(r() * 8) : 0)), fechadoPorNome: 'Dona de teste', observacoes: null, fechadoEm: iso(data, 21, 10),
  } : null
  return {
    data, saldoInicial: inicial, totalVendas, totalPagamentosPedidos, totalEntradasExtras, totalSaidasExtras, saldoEsperado,
    aberto: situacao !== 'sem-abertura', fechado, fechamento, posFechamento: 0, aberturaPendenteCrossDay: false, abertoDesde: null,
    aberturaAConfirmar: false, dinheiroPosFechamento: 0, movimentos, linhasExtras,
  }
}

export function massaDoCaixa(hoje, cenario = 'aberto') {
  const dias = new Map()
  dias.set(hoje, cenario === 'fechado'
    ? diaGerado(hoje, { situacao: 'fechado' })
    : diaGerado(hoje, { ate: HORA_DO_RELOGIO.hora + 1, situacao: cenario }))
  for (let n = 1; n <= 6; n++) {
    const data = somarDias(hoje, -n)
    // Um dia sem movimento (a loja fechou) e um dia fraco, para a média não ser uma reta.
    dias.set(data, n === 5 ? { ...diaGerado(data, { ate: 0, situacao: 'sem-abertura' }), linhasExtras: [], totalVendas: 0, totalPagamentosPedidos: 0, saldoEsperado: 0, aberto: false } : diaGerado(data, { escala: n === 3 ? 0.6 : 0.85 + (n % 3) * 0.12 }))
  }
  const fechamentos = [...dias.values()].filter((d) => d.fechamento && d.data !== hoje).map((d) => d.fechamento)
  return { dia: (data) => dias.get(data) ?? diaGerado(data, { ate: 0, situacao: 'sem-abertura' }), fechamentos, relogio: iso(hoje, HORA_DO_RELOGIO.hora, HORA_DO_RELOGIO.minuto) }
}
