// #4168: a faixa única e o atalho (C2 e C4) da prova-4168-clientes-navegador.mjs, num processo próprio para cada arquivo caber no teto do CI.
// PLAYWRIGHT_MODULE: é por este nome que o rodar-provas.mjs sabe que a prova é de navegador.
process.env.PARTE_4168 = 'ficha'
await import('./prova-4168-clientes-navegador.mjs')
