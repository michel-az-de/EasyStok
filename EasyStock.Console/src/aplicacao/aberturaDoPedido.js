// #3537 F11: a abertura do "Novo pedido" de um cliente é descartável. Uma abertura nova, a saída da tela ou a troca de
// hash descartam a que está no ar: a resposta atrasada não abre nem substitui formulário e não mostra erro em outra tela.
let atual = null
export function novaAbertura() {
  atual?.cancelar()
  const abertura = { vivo: true, vale: () => abertura.vivo, cancelar: () => { abertura.vivo = false; if (atual === abertura) atual = null } }
  atual = abertura
  return abertura
}
