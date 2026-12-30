// #4133: o cliente no Novo pedido (N2 a N4), da prova-4133-novo-pedido-navegador.mjs, num processo próprio (teto de tempo por arquivo no CI).
// PLAYWRIGHT_MODULE: é por este nome que o rodar-provas.mjs sabe que a prova é de navegador.
process.env.PARTE_4133 = 'cliente'
await import('./prova-4133-novo-pedido-navegador.mjs')
