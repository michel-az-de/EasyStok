// Regras puras de estado de tela, testáveis sem React (#3767).

// Botões em voo por sku: a chamada de A terminar não libera o botão de B (console-gestao-2).
export const entrarEmVoo = (voo, sku) => new Set(voo).add(sku)
export const sairDeVoo = (voo, sku) => { const novo = new Set(voo); novo.delete(sku); return novo }

// Ctrl+K (ou Cmd+K) só abre a busca com os módulos carregados: antes disso o diálogo nem é montado (navegacao-3).
export const deveAbrirBusca = (evento, modulosProntos) =>
  Boolean(modulosProntos && (evento.ctrlKey || evento.metaKey) && evento.key.toLowerCase() === 'k' && !evento.altKey)
