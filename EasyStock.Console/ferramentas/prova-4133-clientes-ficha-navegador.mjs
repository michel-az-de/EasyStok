// #4133: a ficha (C4 a C8 e R7) da prova-4133-clientes-navegador.mjs, num processo próprio para cada arquivo ficar abaixo de 60 s.
// PLAYWRIGHT_MODULE: é por este nome que o rodar-provas.mjs sabe que a prova é de navegador.
process.env.PARTE_4133 = 'ficha'
await import('./prova-4133-clientes-navegador.mjs')
